namespace ZipStream;

/// <summary>
/// Represents the parsed metadata from a Local File Header and the effective
/// CRC and size values used for the entry.
/// </summary>
internal readonly struct LocalFileHeader
{
    internal LocalFileHeader(
        ushort versionNeeded,
        ushort flags,
        ushort method,
        ushort modTime,
        ushort modDate,
        uint headerCrc32,
        uint headerCompressedSize,
        uint headerUncompressedSize,
        ushort fileNameLength,
        ushort extraFieldLength,
        uint crc32,
        uint compressedSize,
        uint uncompressedSize,
        long dataOffset)
    {
        VersionNeeded = versionNeeded;
        Flags = flags;
        Method = method;
        ModTime = modTime;
        ModDate = modDate;
        HeaderCrc32 = headerCrc32;
        HeaderCompressedSize = headerCompressedSize;
        HeaderUncompressedSize = headerUncompressedSize;
        FileNameLength = fileNameLength;
        ExtraFieldLength = extraFieldLength;
        Crc32 = crc32;
        CompressedSize = compressedSize;
        UncompressedSize = uncompressedSize;
        DataOffset = dataOffset;
    }

    internal ushort VersionNeeded { get; }
    internal ushort Flags { get; }
    internal ushort Method { get; }
    internal ushort ModTime { get; }
    internal ushort ModDate { get; }

    /// <summary>Gets the raw CRC-32 value stored in the Local File Header.</summary>
    internal uint HeaderCrc32 { get; }

    /// <summary>Gets the raw compressed size stored in the Local File Header.</summary>
    internal uint HeaderCompressedSize { get; }

    /// <summary>Gets the raw uncompressed size stored in the Local File Header.</summary>
    internal uint HeaderUncompressedSize { get; }

    internal ushort FileNameLength { get; }
    internal ushort ExtraFieldLength { get; }

    /// <summary>
    /// Gets the effective CRC-32 value. When bit 3 is set, this value comes from the Central Directory.
    /// </summary>
    internal uint Crc32 { get; }

    /// <summary>
    /// Gets the effective compressed size. When bit 3 is set, this value comes from the Central Directory.
    /// </summary>
    internal uint CompressedSize { get; }

    /// <summary>
    /// Gets the effective uncompressed size. When bit 3 is set, this value comes from the Central Directory.
    /// </summary>
    internal uint UncompressedSize { get; }

    /// <summary>Gets the absolute offset of the entry data, calculated from the Local File Header.</summary>
    internal long DataOffset { get; }
}
