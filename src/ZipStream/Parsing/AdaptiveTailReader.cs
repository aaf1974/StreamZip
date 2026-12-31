using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Reads a ZIP archive tail and expands it only when a ZIP64 EOCD record is incomplete.
/// </summary>
internal static class AdaptiveTailReader
{
    /// <summary>Intermediate archive tail size (512 KiB) used on the first expansion step.</summary>
    internal const int ExpandedTailSize = 512 * 1024;

    /// <summary>
    /// Maximum archive tail size (4 MiB) allowed when searching for a ZIP64 End of Central Directory record.
    /// </summary>
    /// <remarks>
    /// Currently enforced as an internal hard limit for Iteration 4; exposing this threshold as
    /// a configurable <c>MaxTailSize</c> option on <see cref="RemoteZipOptions"/> is planned for Iteration 6.
    /// </remarks>
    internal const int MaximumTailSize = 4 * 1024 * 1024;


    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint Zip64EocdSignature = 0x06064B50;
    private const int Zip64LocatorSize = 20;
    private const int Zip64EocdFixedSize = 56;

    /// <summary>
    /// Reads the trailing bytes of a remote ZIP archive, expanding the tail window up to
    /// <see cref="MaximumTailSize"/> (4 MiB) if a ZIP64 End of Central Directory record spans
    /// beyond the initial suffix.
    /// </summary>
    /// <remarks>
    /// When the server exposes <c>Content-Range</c> (<c>bufferStart &gt;= 0</c>), tail expansion
    /// fetches only the missing prefix range and prepends it to the existing buffer.
    /// When <c>Content-Range</c> is hidden (e.g., in restricted CORS responses where <c>bufferStart &lt; 0</c>),
    /// the absolute file offset is unknown, so expansion must issue a larger suffix range request
    /// (<c>bytes=-nextTailSize</c>) that re-fetches the tail.
    /// </remarks>
    internal static async Task<byte[]> ReadAsync(
        HttpClient client,
        Uri uri,
        RemoteZipOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var currentOptions = options ?? RemoteZipOptions.Default;

        if (currentOptions.TailSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                currentOptions.TailSize,
                "TailSize must be greater than zero.");
        }

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, uri, currentOptions, cancellationToken).ConfigureAwait(false);

        await using (stream)
        {
            if (file.DownloadedWholeFile)
                return stream.FallbackCache.ToArray();

            var buffer = stream.InitialRangeCache.ToArray();
            var bufferStart = stream.InitialRangeStart;

            if (IsZip64EocdComplete(buffer, bufferStart))
                return buffer;

            while (currentOptions.TailSize < MaximumTailSize)
            {
                var nextTailSize = GetNextTailSize(currentOptions.TailSize);
                currentOptions = currentOptions.WithTailSize(nextTailSize);

                if (bufferStart >= 0)
                {
                    var expanded = await ExpandKnownRangeAsync(
                        stream,
                        buffer,
                        bufferStart,
                        nextTailSize,
                        cancellationToken).ConfigureAwait(false);

                    buffer = expanded.Buffer;
                    bufferStart = expanded.Start;
                }
                else
                {
                    // Without Content-Range (e.g. CORS), the absolute offset is unknown,
                    // so we cannot request only the missing prefix and must re-request a larger suffix.
                    var (nextStream, nextFile) = await HttpRangeStream.CreateAsync(
                        client, uri, currentOptions, cancellationToken).ConfigureAwait(false);

                    await using (nextStream)
                    {
                        if (nextFile.DownloadedWholeFile)
                            return nextStream.FallbackCache.ToArray();

                        buffer = nextStream.InitialRangeCache.ToArray();
                        bufferStart = nextStream.InitialRangeStart;
                    }
                }

                if (IsZip64EocdComplete(buffer, bufferStart))
                    return buffer;
            }
        }

        throw new InvalidDataException(
            $"The ZIP64 End of Central Directory record does not fit within the maximum {MaximumTailSize / (1024 * 1024)} MiB archive tail.");
    }

    private static int GetNextTailSize(int currentTailSize)
    {
        if (currentTailSize < RemoteZipOptions.DefaultTailSize)
            return RemoteZipOptions.DefaultTailSize;

        if (currentTailSize < ExpandedTailSize)
            return ExpandedTailSize;

        return MaximumTailSize;
    }

    private static async Task<(byte[] Buffer, long Start)> ExpandKnownRangeAsync(
        HttpRangeStream stream,
        byte[] currentBuffer,
        long currentStart,
        int targetTailSize,
        CancellationToken cancellationToken)
    {
        if (currentStart == 0)
            return (currentBuffer, currentStart);

        var extension = targetTailSize - currentBuffer.Length;
        if (extension <= 0)
            return (currentBuffer, currentStart);

        // Clamp to offset 0 when the remaining prefix is smaller than the requested extension
        // (i.e., the entire file is shorter than targetTailSize, so the resulting buffer covers [0..end]).
        var newStart = Math.Max(0, currentStart - extension);
        var prefixLength = checked((int)(currentStart - newStart));
        if (prefixLength == 0)
            return (currentBuffer, currentStart);

        var expanded = new byte[checked(prefixLength + currentBuffer.Length)];
        await stream.ReadRangeAsync(
            newStart,
            expanded.AsMemory(0, prefixLength),
            cancellationToken).ConfigureAwait(false);

        currentBuffer.CopyTo(expanded, prefixLength);
        return (expanded, newStart);
    }

    private static bool IsZip64EocdComplete(ReadOnlySpan<byte> buffer, long bufferStart)
    {
        var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(buffer);
        if (eocdOffset < 0)
            throw new InvalidDataException("A valid End of Central Directory record was not found.");

        var eocd = ZipEndOfCentralDirectory.Parse(buffer.Slice(eocdOffset));
        var requiresZip64 =
            eocd.DiskNumber == ushort.MaxValue ||
            eocd.CdStartDisk == ushort.MaxValue ||
            eocd.EntriesOnDisk == ushort.MaxValue ||
            eocd.EntriesTotal == ushort.MaxValue ||
            eocd.SizeOfCD == uint.MaxValue ||
            eocd.OffsetOfCD == uint.MaxValue;

        // If there are fewer than Zip64LocatorSize (20) bytes before the EOCD in the buffer,
        // a ZIP64 End of Central Directory Locator cannot precede it (e.g., a tiny non-ZIP64 archive),
        // so treat the EOCD as a complete standard ZIP32 record.
        var locatorOffset = eocdOffset - Zip64LocatorSize;
        if (locatorOffset < 0)
        {
            if (!requiresZip64)
                return true;

            if (bufferStart == 0)
                throw new InvalidDataException(
                    "The EOCD declares ZIP64 sentinel values, but the ZIP64 End of Central Directory Locator is missing.");

            return false;
        }

        var locatorSignature = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(locatorOffset, sizeof(uint)));

        if (locatorSignature != Zip64LocatorSignature)
        {
            if (requiresZip64)
                throw new InvalidDataException(
                    "The EOCD declares ZIP64 sentinel values, but the ZIP64 End of Central Directory Locator is missing or invalid.");

            return true;
        }

        var locator = Zip64EndOfCentralDirectoryLocator.Parse(buffer.Slice(locatorOffset, Zip64LocatorSize));

        if (locator.DiskWithZip64Eocd != 0 || locator.TotalDisks != 1)
        {
            throw new InvalidDataException(
                "Multi-disk ZIP64 archives are not supported: locator must reference a single disk.");
        }

        var zip64Offset = locator.Zip64EocdOffset;

        if (bufferStart >= 0)
        {
            if (zip64Offset < (ulong)bufferStart)
                return false;

            var relativeOffset = zip64Offset - (ulong)bufferStart;
            if (relativeOffset > int.MaxValue)
                return false;

            var recordOffset = (int)relativeOffset;
            if (recordOffset > buffer.Length - Zip64EocdFixedSize)
                return false;

            return IsCompleteZip64Record(buffer, recordOffset, locatorOffset);
        }

        // Fallback heuristic when Content-Range is unavailable (e.g., CORS responses where bufferStart < 0):
        // because the absolute file offset of buffer[0] is unknown, locator.Zip64EocdOffset cannot be
        // mapped directly to a buffer index. Instead, perform an O(N) backward scan over the loaded tail
        // for the ZIP64 EOCD signature, requiring the declared record length (12 + candidateSize) to end
        // exactly at locatorOffset and passing full structural and single-disk validation.
        for (var candidate = locatorOffset - Zip64EocdFixedSize; candidate >= 0; candidate--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(candidate, sizeof(uint))) != Zip64EocdSignature)
                continue;

            var candidateSize = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(candidate + sizeof(uint), sizeof(ulong)));

            if (candidateSize < 44 || candidateSize > int.MaxValue - 12)
                continue;

            if ((long)candidate + 12 + (long)candidateSize != locatorOffset)
                continue;

            var parsed = Zip64EndOfCentralDirectory.Parse(
                buffer.Slice(candidate, checked((int)(candidateSize + 12))));
            ValidateSingleDiskZip64Eocd(parsed);
            return true;
        }

        return false;
    }

    private static bool IsCompleteZip64Record(
        ReadOnlySpan<byte> buffer,
        int recordOffset,
        int locatorOffset)
    {
        var sizeOfRecord = BinaryPrimitives.ReadUInt64LittleEndian(
            buffer.Slice(recordOffset + sizeof(uint), sizeof(ulong)));

        if (sizeOfRecord < 44)
            throw new InvalidDataException("The ZIP64 EOCD record size is smaller than the fixed-size fields.");

        ulong recordLength;
        try
        {
            recordLength = checked(sizeOfRecord + 12);
        }
        catch (OverflowException exception)
        {
            throw new InvalidDataException("The ZIP64 EOCD record size overflows the supported range.", exception);
        }

        if (recordLength > int.MaxValue)
            return false;

        var relativeEnd = (long)recordOffset + (long)recordLength;
        if (relativeEnd != locatorOffset)
            throw new InvalidDataException("The ZIP64 EOCD record does not end at the ZIP64 Locator.");

        if (relativeEnd > buffer.Length)
            return false;

        var parsed = Zip64EndOfCentralDirectory.Parse(buffer.Slice(recordOffset, (int)recordLength));
        ValidateSingleDiskZip64Eocd(parsed);
        return true;
    }

    private static void ValidateSingleDiskZip64Eocd(Zip64EndOfCentralDirectory zip64Eocd)
    {
        if (zip64Eocd.DiskNumber != 0 || zip64Eocd.CdStartDisk != 0)
        {
            throw new InvalidDataException(
                "Multi-disk ZIP64 archives are not supported: disk numbers must be 0.");
        }

        if (zip64Eocd.EntriesOnDisk != zip64Eocd.EntriesTotal)
        {
            throw new InvalidDataException(
                "Multi-disk ZIP64 archives are not supported: entriesOnDisk must equal entriesTotal.");
        }

        if (zip64Eocd.OffsetOfCD > long.MaxValue
            || zip64Eocd.SizeOfCD > long.MaxValue
            || zip64Eocd.OffsetOfCD + zip64Eocd.SizeOfCD < zip64Eocd.OffsetOfCD
            || zip64Eocd.OffsetOfCD + zip64Eocd.SizeOfCD > long.MaxValue)
        {
            throw new InvalidDataException(
                "The ZIP64 Central Directory range is outside the supported file offset boundaries.");
        }
    }
}
