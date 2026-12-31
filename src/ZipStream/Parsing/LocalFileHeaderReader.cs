using System.Buffers.Binary;

namespace ZipStream;

/// <summary>Reads and validates Local File Header records.</summary>
internal static class LocalFileHeaderReader
{
    private const uint Signature = 0x04034B50;
    private const int FixedHeaderSize = 30;
    private const ushort DataDescriptorFlag = 1 << 3;

    // Local File Header field offsets (PKWARE APPNOTE.TXT 4.3.7).
    private const int VersionNeededOffset = 4;
    private const int FlagsOffset = 6;
    private const int MethodOffset = 8;
    private const int ModTimeOffset = 10;
    private const int ModDateOffset = 12;
    private const int Crc32Offset = 14;
    private const int CompressedSizeOffset = 18;
    private const int UncompressedSizeOffset = 22;
    private const int FileNameLengthOffset = 26;
    private const int ExtraFieldLengthOffset = 28;

    /// <summary>
    /// Reads the fixed 30-byte Local File Header and calculates the data offset
    /// from the lengths stored in that header.
    /// </summary>
    internal static async Task<LocalFileHeader> ReadAsync(
        HttpRangeStream stream,
        CentralDirectoryEntry centralDirectoryEntry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream.KnownLength is { } knownLength
            && (long)centralDirectoryEntry.LocalHeaderOffset + FixedHeaderSize > knownLength)
        {
            throw new InvalidDataException("The Local File Header offset points outside the archive.");
        }

        var localHeader = new byte[FixedHeaderSize];

        await stream.ReadRangeAsync(
            centralDirectoryEntry.LocalHeaderOffset,
            localHeader,
            cancellationToken).ConfigureAwait(false);

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(localHeader);

        if (signature != Signature)
        {
            throw new InvalidDataException("The Local File Header signature is invalid; prepended data is not supported.");
        }

        var versionNeeded = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(VersionNeededOffset, 2));
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(FlagsOffset, 2));
        var method = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(MethodOffset, 2));
        var modTime = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(ModTimeOffset, 2));
        var modDate = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(ModDateOffset, 2));
        var headerCrc32 = BinaryPrimitives.ReadUInt32LittleEndian(localHeader.AsSpan(Crc32Offset, 4));
        var headerCompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(localHeader.AsSpan(CompressedSizeOffset, 4));
        var headerUncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(localHeader.AsSpan(UncompressedSizeOffset, 4));
        var fileNameLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(FileNameLengthOffset, 2));
        var extraFieldLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(ExtraFieldLengthOffset, 2));

        long dataOffset;

        try
        {
            dataOffset = checked(
                (long)centralDirectoryEntry.LocalHeaderOffset +
                FixedHeaderSize +
                fileNameLength +
                extraFieldLength);
        }
        catch (OverflowException exception)
        {
            throw new InvalidDataException(
                "The Local File Header data offset exceeds the supported file boundaries.",
                exception);
        }

        var hasDataDescriptor = (flags & DataDescriptorFlag) != 0;

        return new LocalFileHeader(
            versionNeeded,
            flags,
            method,
            modTime,
            modDate,
            headerCrc32,
            headerCompressedSize,
            headerUncompressedSize,
            fileNameLength,
            extraFieldLength,
            hasDataDescriptor ? centralDirectoryEntry.Crc32 : headerCrc32,
            hasDataDescriptor ? centralDirectoryEntry.CompressedSize : headerCompressedSize,
            hasDataDescriptor ? centralDirectoryEntry.UncompressedSize : headerUncompressedSize,
            dataOffset);
    }
}
