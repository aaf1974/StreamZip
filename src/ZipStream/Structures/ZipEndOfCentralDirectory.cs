
using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Represents the End of Central Directory (EOCD) record of a ZIP archive.
/// </summary>
/// <remarks>
/// The EOCD record consists of a 22-byte fixed portion followed by an
/// optional archive comment whose length is specified by <see cref="CommentLength"/>.
/// Multi-byte fields are stored in little-endian byte order.
/// </remarks>
internal readonly struct ZipEndOfCentralDirectory
{
    private const uint Signature = 0x06054B50;
    private const int FixedSize = 22;

    private readonly byte[]? _comment;
    // End of Central Directory Record field offsets (PKWARE APPNOTE.TXT 4.3.16)
    private const int SignatureOffset = 0;
    private const int DiskNumberOffset = 4;
    private const int CdStartDiskOffset = 6;
    private const int EntriesOnDiskOffset = 8;
    private const int EntriesTotalOffset = 10;
    private const int SizeOfCdOffset = 12;
    private const int OffsetOfCdOffset = 16;
    private const int CommentLengthOffset = 20;

    private ZipEndOfCentralDirectory(
        ushort diskNumber,
        ushort cdStartDisk,
        ushort entriesOnDisk,
        ushort entriesTotal,
        uint sizeOfCD,
        uint offsetOfCD,
        ushort commentLength,
        byte[] comment)
    {
        DiskNumber = diskNumber;
        CdStartDisk = cdStartDisk;
        EntriesOnDisk = entriesOnDisk;
        EntriesTotal = entriesTotal;
        SizeOfCD = sizeOfCD;
        OffsetOfCD = offsetOfCD;
        CommentLength = commentLength;
        _comment = comment;
    }

    /// <summary>Gets the number of the disk containing this EOCD record.</summary>
    internal ushort DiskNumber { get; }

    /// <summary>Gets the disk on which the Central Directory starts.</summary>
    internal ushort CdStartDisk { get; }

    /// <summary>Gets the number of Central Directory entries on this disk.</summary>
    internal ushort EntriesOnDisk { get; }

    /// <summary>Gets the total number of Central Directory entries.</summary>
    internal ushort EntriesTotal { get; }

    /// <summary>Gets the Central Directory size in bytes.</summary>
    internal uint SizeOfCD { get; }

    /// <summary>Gets the Central Directory offset relative to the archive start.</summary>
    internal uint OffsetOfCD { get; }

    /// <summary>Gets the archive comment length in bytes.</summary>
    internal ushort CommentLength { get; }

    /// <summary>Gets the archive comment as read-only raw bytes.</summary>
    internal ReadOnlySpan<byte> Comment =>
        _comment ?? Array.Empty<byte>();

    /// <summary>
    /// Parses an EOCD record from the beginning of the supplied buffer.
    /// </summary>
    /// <param name="buffer">
    /// Buffer containing the complete fixed portion and declared comment.
    /// </param>
    /// <returns>The parsed EOCD record.</returns>
    /// <exception cref="InvalidDataException">
    /// The signature is invalid, the fixed portion is truncated,
    /// or the declared comment extends beyond the buffer.
    /// </exception>
    internal static ZipEndOfCentralDirectory Parse(
        ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < FixedSize)
            throw new InvalidDataException("The EOCD fixed-size record is truncated.");

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.Slice(SignatureOffset));

        if (signature != Signature)
            throw new InvalidDataException("The EOCD signature is invalid.");

        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(CommentLengthOffset));

        if (commentLength > buffer.Length - FixedSize)
            throw new InvalidDataException("The EOCD comment extends beyond the supplied buffer.");

        var comment = commentLength == 0
            ? Array.Empty<byte>()
            : buffer.Slice(FixedSize, commentLength).ToArray();

        return new ZipEndOfCentralDirectory(
            diskNumber: BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(DiskNumberOffset)),
            cdStartDisk: BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(CdStartDiskOffset)),
            entriesOnDisk: BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(EntriesOnDiskOffset)),
            entriesTotal: BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(EntriesTotalOffset)),
            sizeOfCD: BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(SizeOfCdOffset)),
            offsetOfCD: BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(OffsetOfCdOffset)),
            commentLength: commentLength,
            comment: comment);
    }
}
