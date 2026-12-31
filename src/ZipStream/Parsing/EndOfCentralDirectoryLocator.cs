using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Locates and minimally validates the End of Central Directory (EOCD)
/// record in a ZIP archive tail buffer.
/// </summary>
/// <remarks>
/// The synchronous locator performs in-memory EOCD parsing. The asynchronous entry point
/// delegates transport-tail expansion to <see cref="AdaptiveTailReader"/>.
/// </remarks>
internal sealed class EndOfCentralDirectoryLocator
{
    private const uint EocdSignature = 0x06054B50;
    private const int EocdFixedSize = 22;
    private const int MaxCommentLength = ushort.MaxValue;
    private const int SizeOfCdOffset = 12;
    private const int OffsetOfCdOffset = 16;
    private const int CommentLengthOffset = 20;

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
        // Condition 2: All 22 bytes of the fixed-size EOCD record are available.
        if (eocdOffset < 0 ||
            eocdOffset > buffer.Length - EocdFixedSize)
        {
            return false;
        }

        // Condition 1: The EOCD signature is present.
        var signature = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset, sizeof(uint)));

        if (signature != EocdSignature)
            return false;

        // Condition 3: CommentLength does not exceed the buffer bounds.
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(eocdOffset + CommentLengthOffset, sizeof(ushort)));

        var eocdEnd = eocdOffset + EocdFixedSize + commentLength;

        if (eocdEnd > buffer.Length)
            return false;

        // Condition 4: The EOCD record, including its comment, ends at the
        // very last byte of the buffer.
        return eocdEnd == buffer.Length;
    }

    internal static bool TryGetEocdResult(ReadOnlySpan<byte> buffer, int eocdOffset, out EocdResult result)
    {
        result = default;

        if (!IsValidEocd(buffer, eocdOffset))
            return false;

        var sizeOfCD = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset + SizeOfCdOffset, sizeof(uint)));

        var offsetOfCD = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(eocdOffset + OffsetOfCdOffset, sizeof(uint)));

        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(eocdOffset + CommentLengthOffset, sizeof(ushort)));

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

    /// <summary>
    /// Locates and parses the End of Central Directory record from a remote ZIP archive
    /// using default <see cref="RemoteZipOptions"/>.
    /// </summary>
    internal static Task<EocdResult> LocateAsync(
        HttpClient client,
        Uri uri,
        CancellationToken cancellationToken = default) =>
        LocateAsync(client, uri, options: null, cancellationToken);

    /// <summary>
    /// Locates and parses the End of Central Directory record from a remote ZIP archive
    /// using the specified <paramref name="options"/>.
    /// </summary>
    internal static async Task<EocdResult> LocateAsync(
        HttpClient client,
        Uri uri,
        RemoteZipOptions? options,
        CancellationToken cancellationToken = default)
    {
        var buffer = await AdaptiveTailReader.ReadAsync(
            client,
            uri,
            options,
            cancellationToken).ConfigureAwait(false);

        return Locate(buffer);
    }
}

/// <summary>
/// Contains information extracted from a minimally validated EOCD record.
/// </summary>
internal readonly record struct EocdResult(
    uint OffsetOfCD,
    uint SizeOfCD,
    ushort CommentLength);

