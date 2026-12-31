using System.Buffers.Binary;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.Zip64ExtraFieldParser)]
public sealed class Zip64ExtraFieldTests
{
    [Fact(DisplayName = "Parse reads ZIP64 values from zip64-synthetic.zip")]
    public async Task Parse_ReturnsExpectedValues_WhenSyntheticFixtureIsValid()
    {
        // Arrange
        var entry = await ReadEntryAsync("zip64-synthetic.zip");

        // Act
        var actual = Zip64ExtraField.Parse(entry);

        // Assert
        Assert.Equal(4294967419UL, actual.UncompressedSize);
        Assert.Equal(47UL, actual.CompressedSize);
        Assert.Equal(0UL, actual.LocalHeaderOffset);
    }

    [Fact(DisplayName = "Parse reads all four ZIP64 fields when all Central Directory fields are overflow markers")]
    public void Parse_ReturnsAllFields_WhenAllFieldsAreOverflowed()
    {
        // Arrange
        const ulong expectedUncompressedSize = 0x100000001;
        const ulong expectedCompressedSize = 0x200000002;
        const ulong expectedLocalHeaderOffset = 0x300000003;
        const uint expectedDiskStart = 0;

        var extraField = CreateZip64ExtraField(
            expectedUncompressedSize,
            expectedCompressedSize,
            expectedLocalHeaderOffset,
            expectedDiskStart);

        var entry = CreateEntry(
            uint.MaxValue,
            uint.MaxValue,
            uint.MaxValue,
            ushort.MaxValue,
            extraField);

        // Act
        var actual = Zip64ExtraField.Parse(entry);

        // Assert
        Assert.Equal(expectedUncompressedSize, actual.UncompressedSize);
        Assert.Equal(expectedCompressedSize, actual.CompressedSize);
        Assert.Equal(expectedLocalHeaderOffset, actual.LocalHeaderOffset);
        Assert.Equal(expectedDiskStart, actual.DiskStart);
    }

    [Theory(DisplayName = "Parse reads only ZIP64 fields required by Central Directory overflow markers")]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, true)]
    public void Parse_ReturnsOnlyRequiredFields_WhenPartiallyOverflowed(
        bool requiresUncompressedSize,
        bool requiresCompressedSize,
        bool requiresLocalHeaderOffset,
        bool requiresDiskStart)
    {
        // Arrange
        const ulong expectedUncompressedSize = 0x100000001;
        const ulong expectedCompressedSize = 0x200000002;
        const ulong expectedLocalHeaderOffset = 0x300000003;
        const uint expectedDiskStart = 0;

        const uint originalUncompressedSize = 100;
        const uint originalCompressedSize = 200;
        const uint originalLocalHeaderOffset = 300;
        const ushort originalDiskStart = 0;

        var zip64Values = new List<byte>();

        if (requiresUncompressedSize)
            WriteUInt64(zip64Values, expectedUncompressedSize);

        if (requiresCompressedSize)
            WriteUInt64(zip64Values, expectedCompressedSize);

        if (requiresLocalHeaderOffset)
            WriteUInt64(zip64Values, expectedLocalHeaderOffset);

        if (requiresDiskStart)
            WriteUInt32(zip64Values, expectedDiskStart);

        var extraField = CreateZip64ExtraField(zip64Values.ToArray());

        var entry = CreateEntry(
            requiresUncompressedSize ? uint.MaxValue : originalUncompressedSize,
            requiresCompressedSize ? uint.MaxValue : originalCompressedSize,
            requiresLocalHeaderOffset ? uint.MaxValue : originalLocalHeaderOffset,
            requiresDiskStart ? ushort.MaxValue : originalDiskStart,
            extraField);

        // Act
        var actual = Zip64ExtraField.Parse(entry);

        // Assert
        Assert.Equal(
            requiresUncompressedSize ? expectedUncompressedSize : originalUncompressedSize,
            actual.UncompressedSize);

        Assert.Equal(
            requiresCompressedSize ? expectedCompressedSize : originalCompressedSize,
            actual.CompressedSize);

        Assert.Equal(
            requiresLocalHeaderOffset ? expectedLocalHeaderOffset : originalLocalHeaderOffset,
            actual.LocalHeaderOffset);

        Assert.Equal(
            requiresDiskStart ? expectedDiskStart : originalDiskStart,
            actual.DiskStart);
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when required ZIP64 value is missing")]
    public void Parse_ThrowsInvalidDataException_WhenRequiredValueIsMissing()
    {
        // Arrange
        var entry = CreateEntry(
            uint.MaxValue,
            uint.MaxValue,
            0,
            0,
            CreateZip64ExtraField(new byte[]
                {
                    0x01, 0x00, 0x00, 0x00,
                    0x01, 0x00, 0x00, 0x00
                }));

        // Act
        Action action = () => Zip64ExtraField.Parse(entry);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Theory(DisplayName = "Parse throws InvalidDataException when resolved diskStart is non-zero")]
    [InlineData((ushort)1, 0u)]
    [InlineData(ushort.MaxValue, 4u)]
    public void Parse_ThrowsInvalidDataException_WhenDiskStartIsNonZero(ushort entryDiskStart, uint zip64DiskStart)
    {
        // Arrange
        var zip64Values = new List<byte>();
        if (entryDiskStart == ushort.MaxValue)
            WriteUInt32(zip64Values, zip64DiskStart);

        var extraField = CreateZip64ExtraField(zip64Values.ToArray());

        var entry = CreateEntry(
            uncompressedSize: 100,
            compressedSize: 200,
            localHeaderOffset: 300,
            diskStart: entryDiskStart,
            extraField);

        // Act / Assert
        var exception = Assert.Throws<InvalidDataException>(() => Zip64ExtraField.Parse(entry));
        Assert.Contains("Multi-disk", exception.Message);
    }

    [Fact(DisplayName = "Parse resolves DiskStart to 0 when CD diskStart is 0xFFFF and ZIP64 extra field specifies 0")]
    public void Parse_ReturnsDiskStartZero_WhenZip64DiskStartIsZero()
    {
        // Arrange
        var zip64Values = new List<byte>();
        WriteUInt32(zip64Values, 0u);

        var extraField = CreateZip64ExtraField(zip64Values.ToArray());

        var entry = CreateEntry(
            uncompressedSize: 100,
            compressedSize: 200,
            localHeaderOffset: 300,
            diskStart: ushort.MaxValue,
            extraField);

        // Act
        var actual = Zip64ExtraField.Parse(entry);

        // Assert
        Assert.Equal(100ul, actual.UncompressedSize);
        Assert.Equal(200ul, actual.CompressedSize);
        Assert.Equal(300ul, actual.LocalHeaderOffset);
        Assert.Equal(0u, actual.DiskStart);
    }


    private static CentralDirectoryEntry CreateEntry(
        uint uncompressedSize,
        uint compressedSize,
        uint localHeaderOffset,
        ushort diskStart,
        byte[] extraField)
    {
        return new CentralDirectoryEntry(
            versionMadeBy: 45,
            versionNeeded: 45,
            flags: 0,
            method: 0,
            modTime: 0,
            modDate: 0,
            crc32: 0,
            compressedSize: compressedSize,
            uncompressedSize: uncompressedSize,
            fileNameLength: 0,
            extraFieldLength: checked((ushort)extraField.Length),
            commentLength: 0,
            diskStart: diskStart,
            internalAttrs: 0,
            externalAttrs: 0,
            localHeaderOffset: localHeaderOffset,
            fileNameBytes: Array.Empty<byte>(),
            extraField: extraField,
            comment: Array.Empty<byte>());
    }

    private static byte[] CreateZip64ExtraField(params byte[] data)
    {
        var result = new byte[4 + data.Length];

        BinaryPrimitives.WriteUInt16LittleEndian(
            result.AsSpan(0, 2),
            0x0001);

        BinaryPrimitives.WriteUInt16LittleEndian(
            result.AsSpan(2, 2),
            checked((ushort)data.Length));

        data.CopyTo(result, 4);

        return result;
    }

    private static byte[] CreateZip64ExtraField(
        ulong uncompressedSize,
        ulong compressedSize,
        ulong localHeaderOffset,
        uint diskStart)
    {
        var data = new List<byte>();

        WriteUInt64(data, uncompressedSize);
        WriteUInt64(data, compressedSize);
        WriteUInt64(data, localHeaderOffset);
        WriteUInt32(data, diskStart);

        return CreateZip64ExtraField(data.ToArray());
    }

    private static void WriteUInt64(List<byte> destination, ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];

        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);

        destination.AddRange(bytes.ToArray());
    }

    private static void WriteUInt32(List<byte> destination, uint value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];

        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

        destination.AddRange(bytes.ToArray());
    }

    private static async Task<CentralDirectoryEntry> ReadEntryAsync(string fixtureName)
    {
        // Arrange
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            fixtureName);

        var archive = await File.ReadAllBytesAsync(path);

        var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(archive);

        if (eocdOffset < 0)
            throw new InvalidDataException("The fixture does not contain an EOCD record.");

        var eocd = ZipEndOfCentralDirectory.Parse(archive.AsSpan(eocdOffset));

        ulong centralDirectoryOffset = eocd.OffsetOfCD;
        ulong centralDirectorySize = eocd.SizeOfCD;

        // Act
        if (eocd.OffsetOfCD == uint.MaxValue ||
            eocd.SizeOfCD == uint.MaxValue)
        {
            var locatorOffset = eocdOffset - 20;

            if (locatorOffset < 0)
                throw new InvalidDataException("ZIP64 Locator is missing.");

            var locator = Zip64EndOfCentralDirectoryLocator.Parse(
                archive.AsSpan(locatorOffset, 20));

            var zip64EocdOffset = checked((int)locator.Zip64EocdOffset);

            var zip64Eocd = Zip64EndOfCentralDirectory.Parse(
                archive.AsSpan(zip64EocdOffset));

            centralDirectoryOffset = zip64Eocd.OffsetOfCD;
            centralDirectorySize = zip64Eocd.SizeOfCD;
        }

        var offset = checked((int)centralDirectoryOffset);
        var size = checked((int)centralDirectorySize);

        if (offset < 0 || size < 0 || offset > archive.Length - size)
            throw new InvalidDataException("Central Directory is outside the fixture.");

        var entries = CentralDirectoryReader.ParseBuffer(archive.AsSpan(offset, size));

        // Assert
        return Assert.Single(entries);
    }
}
