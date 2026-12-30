
using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Represents the ZIP64 End of Central Directory Locator record.
/// </summary>
internal readonly struct Zip64EndOfCentralDirectoryLocator
{
    private const uint Signature = 0x07064B50;
    private const int RecordSize = 20;

    private Zip64EndOfCentralDirectoryLocator(
        uint diskWithZip64Eocd,
        ulong zip64EocdOffset,
        uint totalDisks)
    {
        DiskWithZip64Eocd = diskWithZip64Eocd;
        Zip64EocdOffset = zip64EocdOffset;
        TotalDisks = totalDisks;
    }

    /// <summary>
    /// Gets the disk containing the ZIP64 EOCD record.
    /// </summary>
    internal uint DiskWithZip64Eocd { get; }

    /// <summary>
    /// Gets the relative offset of the ZIP64 EOCD record.
    /// </summary>
    internal ulong Zip64EocdOffset { get; }

    /// <summary>
    /// Gets the total number of disks in the archive.
    /// </summary>
    internal uint TotalDisks { get; }

    /// <summary>
    /// Parses a ZIP64 EOCD Locator.
    /// </summary>
    /// <param name="buffer">Buffer containing the locator.</param>
    /// <returns>The parsed locator.</returns>
    /// <exception cref="InvalidDataException">
    /// The signature is invalid or the locator is truncated.
    /// </exception>
    internal static Zip64EndOfCentralDirectoryLocator Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < RecordSize)
            throw new InvalidDataException("The ZIP64 EOCD Locator is truncated.");

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(buffer);

        if (signature != Signature)
            throw new InvalidDataException("The ZIP64 EOCD Locator signature is invalid.");

        return new Zip64EndOfCentralDirectoryLocator(
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(4, 4)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(8, 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(16, 4)));
    }
}
