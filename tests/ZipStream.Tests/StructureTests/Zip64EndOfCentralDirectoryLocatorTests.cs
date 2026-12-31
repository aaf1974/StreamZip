using System.Buffers.Binary;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.Zip64EocdLocatorParser)]
public sealed class Zip64EndOfCentralDirectoryLocatorTests
{
    [Fact(DisplayName = "Parse returns all ZIP64 EOCD Locator fields")]
    public void Parse_ReturnsFields_WhenLocatorIsValid()
    {
        // Arrange
        const uint expectedDiskWithZip64Eocd = 2;
        const ulong expectedZip64EocdOffset = 0x123456789ABCDEF0;
        const uint expectedTotalDisks = 3;
        var buffer = CreateLocatorBuffer(
            expectedDiskWithZip64Eocd,
            expectedZip64EocdOffset,
            expectedTotalDisks);

        // Act
        var actual = Zip64EndOfCentralDirectoryLocator.Parse(buffer);

        // Assert
        Assert.Equal(expectedDiskWithZip64Eocd, actual.DiskWithZip64Eocd);
        Assert.Equal(expectedZip64EocdOffset, actual.Zip64EocdOffset);
        Assert.Equal(expectedTotalDisks, actual.TotalDisks);
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD Locator signature is invalid")]
    public void Parse_ThrowsInvalidDataException_WhenSignatureIsInvalid()
    {
        // Arrange
        var buffer = CreateLocatorBuffer(0, 0, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0xDEADBEEF);

        // Act
        Action action = () => Zip64EndOfCentralDirectoryLocator.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Theory(DisplayName = "Parse throws InvalidDataException when ZIP64 EOCD Locator is truncated")]
    [InlineData(0)]
    [InlineData(19)]
    public void Parse_ThrowsInvalidDataException_WhenLocatorIsTruncated(int bufferLength)
    {
        // Arrange
        var buffer = new byte[bufferLength];

        // Act
        Action action = () => Zip64EndOfCentralDirectoryLocator.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    private static byte[] CreateLocatorBuffer(
        uint diskWithZip64Eocd,
        ulong zip64EocdOffset,
        uint totalDisks)
    {
        var buffer = new byte[20];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0x07064B50);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), diskWithZip64Eocd);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), zip64EocdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), totalDisks);

        return buffer;
    }
}
