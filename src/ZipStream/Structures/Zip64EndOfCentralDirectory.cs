
using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Represents the ZIP64 End of Central Directory record.
/// </summary>
/// <remarks>
/// The record contains a 56-byte fixed portion followed by
/// an optional extensible data sector.
/// </remarks>
internal readonly struct Zip64EndOfCentralDirectory
{
    private const uint Signature = 0x06064B50;
    private const int FixedSize = 56;
    private const ulong MinimumSizeAfterSizeField = 44;

    private readonly byte[]? _extensibleDataSector;

    // ZIP64 End of Central Directory Record field offsets (PKWARE APPNOTE.TXT 4.3.14)
    private const int SignatureOffset = 0;
    private const int SizeOfZip64EocdOffset = 4;
    private const int SizeFieldEndOffset = 12;
    private const int VersionMadeByOffset = 12;
    private const int VersionNeededOffset = 14;
    private const int DiskNumberOffset = 16;
    private const int CdStartDiskOffset = 20;
    private const int EntriesOnDiskOffset = 24;
    private const int EntriesTotalOffset = 32;
    private const int SizeOfCdOffset = 40;
    private const int OffsetOfCdOffset = 48;

    private Zip64EndOfCentralDirectory(
        ulong sizeOfZip64Eocd,
        ushort versionMadeBy,
        ushort versionNeeded,
        uint diskNumber,
        uint cdStartDisk,
        ulong entriesOnDisk,
        ulong entriesTotal,
        ulong sizeOfCD,
        ulong offsetOfCD,
        byte[] extensibleDataSector)
    {
        SizeOfZip64Eocd = sizeOfZip64Eocd;
        VersionMadeBy = versionMadeBy;
        VersionNeeded = versionNeeded;
        DiskNumber = diskNumber;
        CdStartDisk = cdStartDisk;
        EntriesOnDisk = entriesOnDisk;
        EntriesTotal = entriesTotal;
        SizeOfCD = sizeOfCD;
        OffsetOfCD = offsetOfCD;
        _extensibleDataSector = extensibleDataSector;
    }

    /// <summary>Gets the ZIP64 EOCD record size.</summary>
    internal ulong SizeOfZip64Eocd { get; }

    /// <summary>Gets the ZIP version made by.</summary>
    internal ushort VersionMadeBy { get; }

    /// <summary>Gets the minimum ZIP version needed.</summary>
    internal ushort VersionNeeded { get; }

    /// <summary>Gets the disk number.</summary>
    internal uint DiskNumber { get; }

    /// <summary>Gets the Central Directory start disk.</summary>
    internal uint CdStartDisk { get; }

    /// <summary>Gets the number of entries on this disk.</summary>
    internal ulong EntriesOnDisk { get; }

    /// <summary>Gets the total number of entries.</summary>
    internal ulong EntriesTotal { get; }

    /// <summary>Gets the Central Directory size in bytes.</summary>
    internal ulong SizeOfCD { get; }

    /// <summary>Gets the Central Directory offset.</summary>
    internal ulong OffsetOfCD { get; }

    /// <summary>
    /// Gets the extensible data sector as read-only bytes.
    /// </summary>
    internal ReadOnlySpan<byte> ExtensibleDataSector => _extensibleDataSector ?? Array.Empty<byte>();

    /// <summary>
    /// Parses a ZIP64 EOCD record.
    /// </summary>
    /// <param name="buffer">Buffer containing the complete record.</param>
    /// <returns>The parsed ZIP64 EOCD record.</returns>
    /// <exception cref="InvalidDataException">
    /// The signature, record size or buffer boundaries are invalid.
    /// </exception>
    internal static Zip64EndOfCentralDirectory Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < FixedSize)
            throw new InvalidDataException("The ZIP64 EOCD fixed-size record is truncated.");

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(SignatureOffset));

        if (signature != Signature)
            throw new InvalidDataException("The ZIP64 EOCD signature is invalid.");

        var sizeOfZip64Eocd = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(SizeOfZip64EocdOffset));

        if (sizeOfZip64Eocd < MinimumSizeAfterSizeField)
            throw new InvalidDataException("The ZIP64 EOCD record size is smaller than the fixed-size fields.");

        // Size excludes the signature and the size field (12 bytes).
        if (sizeOfZip64Eocd > (ulong)(buffer.Length - SizeFieldEndOffset))
            throw new InvalidDataException("The ZIP64 EOCD record extends beyond the supplied buffer.");

        if (sizeOfZip64Eocd - MinimumSizeAfterSizeField > int.MaxValue)
        {
            throw new InvalidDataException(
                $"The ZIP64 EOCD extensible data sector size ({sizeOfZip64Eocd - MinimumSizeAfterSizeField} bytes) exceeds the supported limit of {int.MaxValue} bytes.");
        }

        var extensibleDataLength = checked((int)(sizeOfZip64Eocd - MinimumSizeAfterSizeField));

        var extensibleDataSector = extensibleDataLength == 0
            ? Array.Empty<byte>()
            : buffer.Slice(FixedSize, extensibleDataLength).ToArray();

        return new Zip64EndOfCentralDirectory(
            sizeOfZip64Eocd,
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(VersionMadeByOffset)),
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(VersionNeededOffset)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(DiskNumberOffset)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(CdStartDiskOffset)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(EntriesOnDiskOffset)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(EntriesTotalOffset)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(SizeOfCdOffset)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(OffsetOfCdOffset)),
            extensibleDataSector);
    }
}
