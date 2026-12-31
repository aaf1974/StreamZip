using System.Buffers;
using System.Buffers.Binary;

namespace ZipStream;

/// <summary>Reads and validates Central Directory File Header records.</summary>
internal static class CentralDirectoryReader
{
    private const uint Signature = 0x02014B50;
    private const int FixedRecordSize = 46;
    private const int MaximumRecordSize = FixedRecordSize + (ushort.MaxValue * 3);

    /// <summary>
    /// Maximum Central Directory size (8 MiB) fetched in a single HTTP range request.
    /// Larger directories are streamed in chunks of <see cref="ChunkSize"/>.
    /// </summary>
    private const int SingleRangeThreshold = 8 * 1024 * 1024;

    /// <summary>
    /// Sequential HTTP range request size (64 KiB) used when reading Central Directories
    /// larger than <see cref="SingleRangeThreshold"/>.
    /// </summary>
    private const int ChunkSize = 64 * 1024;

    private const int MaximumPendingSize = ChunkSize + MaximumRecordSize;


    // Central Directory File Header field offsets (PKWARE APPNOTE.TXT 4.3.12)
    private const int SignatureOffset = 0;
    private const int VersionMadeByOffset = 4;
    private const int VersionNeededOffset = 6;
    private const int FlagsOffset = 8;
    private const int MethodOffset = 10;
    private const int ModTimeOffset = 12;
    private const int ModDateOffset = 14;
    private const int Crc32Offset = 16;
    private const int CompressedSizeOffset = 20;
    private const int UncompressedSizeOffset = 24;
    private const int FileNameLengthOffset = 28;
    private const int ExtraFieldLengthOffset = 30;
    private const int CommentLengthOffset = 32;
    private const int DiskStartOffset = 34;
    private const int InternalAttrsOffset = 36;
    private const int ExternalAttrsOffset = 38;
    private const int LocalHeaderOffsetOffset = 42;

    /// <summary>
    /// Reads the Central Directory from the supplied remote stream using one range up to 8 MiB,
    /// or sequential 64 KiB ranges for larger directories.
    /// </summary>
    internal static async Task<IReadOnlyList<CentralDirectoryEntry>> ReadAsync(
        HttpRangeStream stream,
        ulong offsetOfCD,
        ulong sizeOfCD,
        ulong diskNumber,
        ulong entriesOnDisk,
        ulong entriesTotal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (diskNumber != 0)
            throw new InvalidDataException("Multi-disk ZIP archives are not supported: diskNumber must be 0.");

        if (entriesTotal != entriesOnDisk)
            throw new InvalidDataException("Multi-disk ZIP archives are not supported: entriesTotal must equal entriesOnDisk.");

        if (offsetOfCD > long.MaxValue || sizeOfCD > long.MaxValue
            || offsetOfCD + sizeOfCD < offsetOfCD
            || offsetOfCD + sizeOfCD > long.MaxValue)
        {
            throw new InvalidDataException("The Central Directory range is outside the supported file offset boundaries.");
        }

        if (sizeOfCD == 0)
        {
            if (entriesTotal != 0)
                throw new InvalidDataException(
                    "The Central Directory is empty but the EOCD declares entries.");

            return Array.Empty<CentralDirectoryEntry>();
        }

        if (entriesTotal > int.MaxValue)
        {
            throw new InvalidDataException(
                $"The Central Directory declares {entriesTotal} entries, which exceeds the supported limit of {int.MaxValue}.");
        }

        var entries = new List<CentralDirectoryEntry>();

        if (sizeOfCD <= SingleRangeThreshold)
        {
            var directory = new byte[checked((int)sizeOfCD)];

            await stream.ReadRangeAsync(
                (long)offsetOfCD,
                directory,
                cancellationToken).ConfigureAwait(false);

            ParseBuffer(directory, entries);
        }
        else
        {
            await ReadChunkedAsync(
                stream,
                (long)offsetOfCD,
                (long)sizeOfCD,
                entries,
                cancellationToken).ConfigureAwait(false);
        }

        if ((ulong)entries.Count != entriesTotal)
        {
            throw new InvalidDataException(
                $"The Central Directory contains {entries.Count} entries, but the EOCD declares {entriesTotal}.");
        }

        return entries;
    }

    private static async Task ReadChunkedAsync(
        HttpRangeStream stream,
        long offset,
        long size,
        List<CentralDirectoryEntry> entries,
        CancellationToken cancellationToken)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
        var pending = ArrayPool<byte>.Shared.Rent(MaximumPendingSize);
        try
        {
            var pendingCount = 0;
            long consumed = 0;

            while (consumed < size)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chunkLength = (int)Math.Min(ChunkSize, size - consumed);

                await stream.ReadRangeAsync(
                    checked(offset + consumed),
                    chunk.AsMemory(0, chunkLength),
                    cancellationToken).ConfigureAwait(false);

                // Enforce the logical MaximumPendingSize limit rather than the rented bucket length (pending.Length >= MaximumPendingSize)
                if (pendingCount + chunkLength > MaximumPendingSize)
                    throw new InvalidDataException("The Central Directory record exceeds the maximum supported record size.");

                chunk.AsSpan(0, chunkLength)
                    .CopyTo(pending.AsSpan(pendingCount));

                pendingCount += chunkLength;
                consumed += chunkLength;

                var parsedLength = ParseAvailableRecords(
                    pending.AsSpan(0, pendingCount),
                    entries,
                    allowIncomplete: true);

                if (parsedLength > 0)
                {
                    pending.AsSpan(parsedLength, pendingCount - parsedLength)
                        .CopyTo(pending);

                    pendingCount -= parsedLength;
                }
            }

            if (pendingCount != 0)
                throw new InvalidDataException(
                    "The Central Directory ends with a truncated record.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pending);
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// Parses a complete Central Directory buffer into a list of entries.
    /// </summary>
    /// <param name="buffer">The contiguous buffer containing the entire Central Directory.</param>
    /// <returns>The parsed Central Directory entries.</returns>
    /// <exception cref="InvalidDataException">
    /// The buffer contains malformed, unsupported, or truncated Central Directory records.
    /// </exception>
    /// <remarks>
    /// Intended primarily for unit and fuzz testing; the production remote-reading path uses
    /// <see cref="ReadAsync"/>.
    /// </remarks>
    internal static IReadOnlyList<CentralDirectoryEntry> ParseBuffer(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length == 0)
            return Array.Empty<CentralDirectoryEntry>();

        var entries = new List<CentralDirectoryEntry>();
        ParseBuffer(buffer, entries);
        return entries;
    }

    private static void ParseBuffer(
        ReadOnlySpan<byte> buffer,
        List<CentralDirectoryEntry> entries)
    {
        var parsedLength = ParseAvailableRecords(
            buffer,
            entries,
            allowIncomplete: false);

        if (parsedLength != buffer.Length)
            throw new InvalidDataException("The Central Directory contains trailing or truncated data.");
    }

    private static int ParseAvailableRecords(ReadOnlySpan<byte> buffer, List<CentralDirectoryEntry> entries, bool allowIncomplete)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            if (buffer.Length - offset < FixedRecordSize)
            {
                if (allowIncomplete)
                    break;

                throw new InvalidDataException("The Central Directory File Header fixed portion is truncated.");
            }

            var record = buffer.Slice(offset);

            var signature = BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(SignatureOffset));

            if (signature != Signature)
            {
                if (entries.Count == 0 && offset == 0)
                {
                    throw new InvalidDataException("The Central Directory signature is invalid; prepended data is not supported.");
                }

                throw new InvalidDataException("The Central Directory File Header signature is invalid.");
            }

            var fileNameLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(FileNameLengthOffset));
            var extraFieldLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(ExtraFieldLengthOffset));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(CommentLengthOffset));

            var recordLength =
                FixedRecordSize +
                fileNameLength +
                extraFieldLength +
                commentLength;

            if (record.Length < recordLength)
            {
                if (allowIncomplete)
                    break;

                throw new InvalidDataException("The Central Directory File Header variable fields are truncated.");
            }

            var diskStart =
                BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(DiskStartOffset));

            if (diskStart != 0 && diskStart != ushort.MaxValue)
            {
                throw new InvalidDataException(
                    "Multi-disk ZIP archives are not supported: diskStart must be 0 or 0xFFFF.");
            }

            var fileNameOffset = FixedRecordSize;
            var extraFieldOffset = fileNameOffset + fileNameLength;
            var commentOffset = extraFieldOffset + extraFieldLength;

            var entry = new CentralDirectoryEntry(
                versionMadeBy: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(VersionMadeByOffset)),
                versionNeeded: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(VersionNeededOffset)),
                flags: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(FlagsOffset)),
                method: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(MethodOffset)),
                modTime: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(ModTimeOffset)),
                modDate: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(ModDateOffset)),
                crc32: BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(Crc32Offset)),
                compressedSize: BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(CompressedSizeOffset)),
                uncompressedSize: BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(UncompressedSizeOffset)),
                fileNameLength: fileNameLength,
                extraFieldLength: extraFieldLength,
                commentLength: commentLength,
                diskStart: diskStart,
                internalAttrs: BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(InternalAttrsOffset)),
                externalAttrs: BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(ExternalAttrsOffset)),
                localHeaderOffset: BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(LocalHeaderOffsetOffset)),
                fileNameBytes: fileNameLength == 0 ? Array.Empty<byte>() : record.Slice(fileNameOffset, fileNameLength).ToArray(),
                extraField: extraFieldLength == 0 ? Array.Empty<byte>() : record.Slice(extraFieldOffset, extraFieldLength).ToArray(),
                comment: commentLength == 0 ? Array.Empty<byte>() : record.Slice(commentOffset, commentLength).ToArray());

            if (diskStart == ushort.MaxValue)
            {
                _ = Zip64ExtraField.Parse(entry);
            }

            entries.Add(entry);

            offset += recordLength;
        }

        return offset;
    }
}
