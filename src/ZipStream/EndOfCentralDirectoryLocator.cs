using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Locates and minimally validates the End of Central Directory (EOCD)
/// record in a ZIP archive tail buffer.
/// </summary>
/// <remarks>
/// This internal component does not perform HTTP requests or full ZIP parsing.
/// ZIP64 EOCD and ZIP64 Locator parsing are outside the scope of iteration 3.
/// </remarks>
internal sealed class EndOfCentralDirectoryLocator
{
    private const uint EocdSignature = 0x06054B50;
    private const int EocdFixedSize = 22;
    private const int MaxCommentLength = ushort.MaxValue;

    /// <summary>
    /// Finds the EOCD signature in the supplied buffer.
    /// </summary>
    /// <param name="buffer">Buffer containing the end of the ZIP archive.</param>
    /// <returns>
    /// Index of the EOCD signature, or -1 when no structurally plausible
    /// candidate is found.
    /// </returns>
    public static int FindEocdSignature(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < EocdFixedSize)
            return -1;

        var firstCandidate = Math.Max(
            0,
            buffer.Length - EocdFixedSize - MaxCommentLength);

        var lastCandidate = buffer.Length - EocdFixedSize;

        for (var offset = lastCandidate; offset >= firstCandidate; offset--)
        {
            if (IsValidEocd(buffer, offset))
                return offset;
        }

        return -1;
    }

    internal static bool IsValidEocd(ReadOnlySpan<byte> buffer, int eocdOffset)
    {
        // Условие 2: доступны все 22 байта фиксированной части.
        if (eocdOffset < 0 ||
            eocdOffset > buffer.Length - EocdFixedSize)
        {
            return false;
        }

        // Условие 1: присутствует сигнатура EOCD.
        var signature = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset, sizeof(uint)));

        if (signature != EocdSignature)
            return false;

        // Условие 3: CommentLength не выходит за границы буфера.
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(eocdOffset + 20, sizeof(ushort)));

        var eocdEnd = eocdOffset + EocdFixedSize + commentLength;

        if (eocdEnd > buffer.Length)
            return false;

        // Условие 4: EOCD вместе с комментарием заканчивается
        // последним байтом буфера.
        return eocdEnd == buffer.Length;
    }

    internal static bool TryGetEocdResult(ReadOnlySpan<byte> buffer, int eocdOffset, out EocdResult result)
    {
        result = default;

        if (!IsValidEocd(buffer, eocdOffset))
            return false;

        var sizeOfCD = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset + 12, sizeof(uint)));

        var offsetOfCD = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset + 16, sizeof(uint)));

        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(eocdOffset + 20, sizeof(ushort)));

        result = new EocdResult(
            offsetOfCD,
            sizeOfCD,
            commentLength);

        return true;
    }

    internal static EocdResult Locate(ReadOnlySpan<byte> buffer)
    {
        var eocdOffset = FindEocdSignature(buffer);

        if (eocdOffset < 0 ||
            !TryGetEocdResult(buffer, eocdOffset, out var result))
        {
            throw new InvalidDataException(
                "A valid End of Central Directory record was not found.");
        }

        return result;
    }

    internal static async Task<EocdResult> LocateAsync(
        HttpClient client,
        Uri uri,
        CancellationToken cancellationToken = default)
    {
        var options = new RemoteZipOptions
        {
            TailSize = 128 * 1024
        };

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            uri,
            options,
            cancellationToken).ConfigureAwait(false);

        await using (stream)
        {
            var buffer = file.DownloadedWholeFile
                ? stream.FallbackCache
                : stream.InitialRangeCache;

            return Locate(buffer.Span);
        }
    }
}

/// <summary>
/// Contains information extracted from a minimally validated EOCD record.
/// </summary>
internal readonly record struct EocdResult(
    uint OffsetOfCD,
    uint SizeOfCD,
    ushort CommentLength);

