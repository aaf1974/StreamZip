using System.Buffers.Binary;

namespace ZipStream;

/// <summary>
/// Represents the effective ZIP64 values resolved from a Central Directory entry.
/// </summary>
internal readonly struct Zip64ExtraField
{
    private const ushort HeaderId = 0x0001;
    private const int ExtraFieldHeaderSize = 4;

    private const uint UInt32MaxValue = uint.MaxValue;
    private const ushort UInt16MaxValue = ushort.MaxValue;

    private Zip64ExtraField(
        ulong uncompressedSize,
        ulong compressedSize,
        ulong localHeaderOffset,
        uint diskStart)
    {
        UncompressedSize = uncompressedSize;
        CompressedSize = compressedSize;
        LocalHeaderOffset = localHeaderOffset;
        DiskStart = diskStart;
    }

    internal ulong UncompressedSize { get; }

    internal ulong CompressedSize { get; }

    internal ulong LocalHeaderOffset { get; }

    internal uint DiskStart { get; }

    /// <summary>
    /// Resolves ZIP64 values using the overflow markers in the Central Directory entry.
    /// </summary>
    internal static Zip64ExtraField Parse(CentralDirectoryEntry entry)
    {
        var requiresUncompressedSize =
            entry.UncompressedSize == UInt32MaxValue;

        var requiresCompressedSize =
            entry.CompressedSize == UInt32MaxValue;

        var requiresLocalHeaderOffset =
            entry.LocalHeaderOffset == UInt32MaxValue;

        var requiresDiskStart =
            entry.DiskStart == UInt16MaxValue;

        var uncompressedSize = (ulong)entry.UncompressedSize;
        var compressedSize = (ulong)entry.CompressedSize;
        var localHeaderOffset = (ulong)entry.LocalHeaderOffset;
        var diskStart = (uint)entry.DiskStart;

        if (requiresUncompressedSize ||
            requiresCompressedSize ||
            requiresLocalHeaderOffset ||
            requiresDiskStart)
        {
            var extraField = entry.ExtraField.Span;
            var zip64Data = FindZip64Data(extraField);

            var offset = 0;

            if (requiresUncompressedSize)
                uncompressedSize = ReadUInt64(zip64Data, ref offset);

            if (requiresCompressedSize)
                compressedSize = ReadUInt64(zip64Data, ref offset);

            if (requiresLocalHeaderOffset)
                localHeaderOffset = ReadUInt64(zip64Data, ref offset);

            if (requiresDiskStart)
                diskStart = ReadUInt32(zip64Data, ref offset);
        }

        if (diskStart != 0)
        {
            throw new InvalidDataException(
                "Multi-disk ZIP archives are not supported: diskStart must be 0.");
        }

        return new Zip64ExtraField(
            uncompressedSize,
            compressedSize,
            localHeaderOffset,
            diskStart);
    }

    private static ReadOnlySpan<byte> FindZip64Data(
        ReadOnlySpan<byte> extraField)
    {
        var offset = 0;

        while (offset < extraField.Length)
        {
            if (extraField.Length - offset < ExtraFieldHeaderSize)
            {
                throw new InvalidDataException(
                    "The ZIP Extra Field header is truncated.");
            }

            var headerId =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    extraField.Slice(offset, 2));

            var dataSize =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    extraField.Slice(offset + 2, 2));

            offset += ExtraFieldHeaderSize;

            if (dataSize > extraField.Length - offset)
            {
                throw new InvalidDataException(
                    "The ZIP Extra Field data is truncated.");
            }

            var data = extraField.Slice(offset, dataSize);

            if (headerId == HeaderId)
                return data;

            offset += dataSize;
        }

        throw new InvalidDataException(
            "The ZIP64 Extended Information Extra Field (0x0001) was not found.");
    }

    private static ulong ReadUInt64(
        ReadOnlySpan<byte> data,
        ref int offset)
    {
        if (data.Length - offset < sizeof(ulong))
        {
            throw new InvalidDataException(
                "The ZIP64 Extra Field does not contain all required 64-bit values.");
        }

        var value =
            BinaryPrimitives.ReadUInt64LittleEndian(
                data.Slice(offset, sizeof(ulong)));

        offset += sizeof(ulong);

        return value;
    }

    private static uint ReadUInt32(
        ReadOnlySpan<byte> data,
        ref int offset)
    {
        if (data.Length - offset < sizeof(uint))
        {
            throw new InvalidDataException(
                "The ZIP64 Extra Field does not contain the required disk start value.");
        }

        var value =
            BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset, sizeof(uint)));

        offset += sizeof(uint);

        return value;
    }
}
