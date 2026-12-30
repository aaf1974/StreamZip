using System.Buffers.Binary;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.Zip64EocdParser)]
public sealed class Zip64EndOfCentralDirectoryTests
{
    [Fact(DisplayName = "Parse returns all ZIP64 EOCD fields and extensible data")]
    public void Parse_ReturnsFields_WhenRecordIsValid()
    {
        // Arrange
        const ulong expectedSizeOfZip64Eocd = 49;
        const ushort expectedVersionMadeBy = 0x032D;
        const ushort expectedVersionNeeded = 45;
        const uint expectedDiskNumber = 1;
        const uint expectedCdStartDisk = 2;
        const ulong expectedEntriesOnDisk = 0x100000001;
        const ulong expectedEntriesTotal = 0x100000002;
        const ulong expectedSizeOfCd = 0x123456789;
        const ulong expectedOffsetOfCd = 0x23456789A;
        var expectedExtensibleData = new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50 };
        var buffer = CreateZip64EocdBuffer(
            expectedVersionMadeBy,
            expectedVersionNeeded,
            expectedDiskNumber,
            expectedCdStartDisk,
            expectedEntriesOnDisk,
            expectedEntriesTotal,
            expectedSizeOfCd,
            expectedOffsetOfCd,
            expectedExtensibleData);

        // Act
        var actual = Zip64EndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Equal(expectedSizeOfZip64Eocd, actual.SizeOfZip64Eocd);
        Assert.Equal(expectedVersionMadeBy, actual.VersionMadeBy);
        Assert.Equal(expectedVersionNeeded, actual.VersionNeeded);
        Assert.Equal(expectedDiskNumber, actual.DiskNumber);
        Assert.Equal(expectedCdStartDisk, actual.CdStartDisk);
        Assert.Equal(expectedEntriesOnDisk, actual.EntriesOnDisk);
        Assert.Equal(expectedEntriesTotal, actual.EntriesTotal);
        Assert.Equal(expectedSizeOfCd, actual.SizeOfCD);
        Assert.Equal(expectedOffsetOfCd, actual.OffsetOfCD);
        Assert.Equal(expectedExtensibleData, actual.ExtensibleDataSector.ToArray());
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD signature is invalid")]
    public void Parse_ThrowsInvalidDataException_WhenSignatureIsInvalid()
    {
        // Arrange
        var buffer = CreateZip64EocdBuffer(45, 45, 0, 0, 1, 1, 0, 0, Array.Empty<byte>());
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0xDEADBEEF);

        // Act
        Action action = () => Zip64EndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Theory(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD fixed part is truncated")]
    [InlineData(0)]
    [InlineData(55)]
    public void Parse_ThrowsInvalidDataException_WhenFixedPartIsTruncated(int bufferLength)
    {
        // Arrange
        var buffer = new byte[bufferLength];

        // Act
        Action action = () => Zip64EndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD extensible data is truncated")]
    public void Parse_ThrowsInvalidDataException_WhenExtensibleDataIsTruncated()
    {
        // Arrange
        var buffer = CreateZip64EocdBuffer(45, 45, 0, 0, 1, 1, 0, 0, Array.Empty<byte>());
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(4), 49);

        // Act
        Action action = () => Zip64EndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD size is smaller than fixed fields")]
    public void Parse_ThrowsInvalidDataException_WhenRecordSizeIsTooSmall()
    {
        // Arrange
        var buffer = CreateZip64EocdBuffer(45, 45, 0, 0, 1, 1, 0, 0, Array.Empty<byte>());
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(4), 43);

        // Act
        Action action = () => Zip64EndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    private static byte[] CreateZip64EocdBuffer(
        ushort versionMadeBy,
        ushort versionNeeded,
        uint diskNumber,
        uint cdStartDisk,
        ulong entriesOnDisk,
        ulong entriesTotal,
        ulong sizeOfCd,
        ulong offsetOfCd,
        byte[] extensibleDataSector)
    {
        var buffer = new byte[56 + extensibleDataSector.Length];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0x06064B50);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(4), (ulong)(44 + extensibleDataSector.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), versionMadeBy);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), versionNeeded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), diskNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20), cdStartDisk);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(24), entriesOnDisk);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(32), entriesTotal);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(40), sizeOfCd);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(48), offsetOfCd);
        extensibleDataSector.CopyTo(buffer, 56);

        return buffer;
    }
}
