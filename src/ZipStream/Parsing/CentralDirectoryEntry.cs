using System.Text;

namespace ZipStream;

/// <summary>
/// Represents the metadata stored in one Central Directory File Header.
/// Variable-length fields are retained as owned byte arrays.
/// </summary>
/// <remarks>
/// A <see langword="default"/>-constructed instance does not represent a valid entry;
/// always construct instances via the parameterized constructor.
/// </remarks>
internal readonly struct CentralDirectoryEntry
{
    private readonly byte[]? _fileNameBytes;
    private readonly byte[]? _extraField;
    private readonly byte[]? _comment;

    internal CentralDirectoryEntry(
        ushort versionMadeBy,
        ushort versionNeeded,
        ushort flags,
        ushort method,
        ushort modTime,
        ushort modDate,
        uint crc32,
        uint compressedSize,
        uint uncompressedSize,
        ushort fileNameLength,
        ushort extraFieldLength,
        ushort commentLength,
        ushort diskStart,
        ushort internalAttrs,
        uint externalAttrs,
        uint localHeaderOffset,
        byte[] fileNameBytes,
        byte[] extraField,
        byte[] comment)
    {
        ArgumentNullException.ThrowIfNull(fileNameBytes);
        ArgumentNullException.ThrowIfNull(extraField);
        ArgumentNullException.ThrowIfNull(comment);

        VersionMadeBy = versionMadeBy;
        VersionNeeded = versionNeeded;
        Flags = flags;
        Method = method;
        ModTime = modTime;
        ModDate = modDate;
        Crc32 = crc32;
        CompressedSize = compressedSize;
        UncompressedSize = uncompressedSize;
        FileNameLength = fileNameLength;
        ExtraFieldLength = extraFieldLength;
        CommentLength = commentLength;
        DiskStart = diskStart;
        InternalAttrs = internalAttrs;
        ExternalAttrs = externalAttrs;
        LocalHeaderOffset = localHeaderOffset;
        _fileNameBytes = fileNameBytes;
        _extraField = extraField;
        _comment = comment;
    }

    internal ushort VersionMadeBy { get; }
    internal ushort VersionNeeded { get; }
    internal ushort Flags { get; }
    internal ushort Method { get; }
    internal ushort ModTime { get; }
    internal ushort ModDate { get; }
    internal uint Crc32 { get; }
    internal uint CompressedSize { get; }
    internal uint UncompressedSize { get; }
    internal ushort FileNameLength { get; }
    internal ushort ExtraFieldLength { get; }
    internal ushort CommentLength { get; }
    internal ushort DiskStart { get; }
    internal ushort InternalAttrs { get; }
    internal uint ExternalAttrs { get; }
    internal uint LocalHeaderOffset { get; }

    /// <summary>
    /// Decodes the raw file name bytes as UTF-8.
    /// </summary>
    /// <remarks>
    /// This property is not cached and allocates a new <see cref="string"/> on each access.
    /// Store the returned value in a local variable if you need to read it multiple times.
    /// </remarks>
    internal string DecodeFileName() => _fileNameBytes is { Length: > 0 }
            ? Encoding.UTF8.GetString(_fileNameBytes)
            : string.Empty;

    internal ReadOnlyMemory<byte> FileNameBytes => _fileNameBytes;
    internal ReadOnlyMemory<byte> ExtraField => _extraField;
    internal ReadOnlyMemory<byte> Comment => _comment;
}
