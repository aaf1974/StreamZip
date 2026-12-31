
using System.Buffers.Binary;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.EocdParser)]
public sealed class ZipEndOfCentralDirectoryTests
{
    [Fact(DisplayName = "Parse returns all EOCD fields when comment is absent")]
    public void Parse_ReturnsFields_WhenCommentIsAbsent()
    {
        // Arrange
        const ushort expectedDiskNumber = 1;
        const ushort expectedCdStartDisk = 2;
        const ushort expectedEntriesOnDisk = 3;
        const ushort expectedEntriesTotal = 4;
        const uint expectedSizeOfCd = 0x12345678;
        const uint expectedOffsetOfCd = 0x23456789;

        var buffer = CreateEocdBuffer(
            expectedDiskNumber,
            expectedCdStartDisk,
            expectedEntriesOnDisk,
            expectedEntriesTotal,
            expectedSizeOfCd,
            expectedOffsetOfCd,
            Array.Empty<byte>());

        // Act
        var actual = ZipEndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Equal(expectedDiskNumber, actual.DiskNumber);
        Assert.Equal(expectedCdStartDisk, actual.CdStartDisk);
        Assert.Equal(expectedEntriesOnDisk, actual.EntriesOnDisk);
        Assert.Equal(expectedEntriesTotal, actual.EntriesTotal);
        Assert.Equal(expectedSizeOfCd, actual.SizeOfCD);
        Assert.Equal(expectedOffsetOfCd, actual.OffsetOfCD);
        Assert.Equal((ushort)0, actual.CommentLength);
        Assert.Empty(actual.Comment.ToArray());
    }

    [Fact(DisplayName = "Parse returns all EOCD fields and maximum-length comment")]
    public void Parse_ReturnsFields_WhenCommentHasMaximumLength()
    {
        // Arrange
        const ushort expectedDiskNumber = 5;
        const ushort expectedCdStartDisk = 6;
        const ushort expectedEntriesOnDisk = 7;
        const ushort expectedEntriesTotal = 8;
        const uint expectedSizeOfCd = 0x34567890;
        const uint expectedOffsetOfCd = 0x45678901;

        var expectedComment = Enumerable.Range(0, ushort.MaxValue)
            .Select(value => (byte)(value % 256))
            .ToArray();

        var buffer = CreateEocdBuffer(
            expectedDiskNumber,
            expectedCdStartDisk,
            expectedEntriesOnDisk,
            expectedEntriesTotal,
            expectedSizeOfCd,
            expectedOffsetOfCd,
            expectedComment);

        // Act
        var actual = ZipEndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Equal(expectedDiskNumber, actual.DiskNumber);
        Assert.Equal(expectedCdStartDisk, actual.CdStartDisk);
        Assert.Equal(expectedEntriesOnDisk, actual.EntriesOnDisk);
        Assert.Equal(expectedEntriesTotal, actual.EntriesTotal);
        Assert.Equal(expectedSizeOfCd, actual.SizeOfCD);
        Assert.Equal(expectedOffsetOfCd, actual.OffsetOfCD);
        Assert.Equal(ushort.MaxValue, actual.CommentLength);
        Assert.Equal(expectedComment, actual.Comment.ToArray());
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when EOCD signature is invalid")]
    public void Parse_ThrowsInvalidDataException_WhenSignatureIsInvalid()
    {
        // Arrange
        var buffer = CreateEocdBuffer(
            0, 0, 0, 0, 0, 0, Array.Empty<byte>());

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer, 0xDEADBEEF);

        // Act
        Action action = () => ZipEndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Theory(DisplayName = "Parse throws InvalidDataException when EOCD fixed part is truncated")]
    [InlineData(0)]
    [InlineData(21)]
    public void Parse_ThrowsInvalidDataException_WhenFixedPartIsTruncated(
        int bufferLength)
    {
        // Arrange
        var buffer = new byte[bufferLength];

        // Act
        Action action = () => ZipEndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    [Fact(DisplayName = "Parse throws InvalidDataException when comment length exceeds buffer")]
    public void Parse_ThrowsInvalidDataException_WhenCommentIsTruncated()
    {
        // Arrange
        var buffer = CreateEocdBuffer(
            0, 0, 0, 0, 0, 0, Array.Empty<byte>());

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(20), 1);

        // Act
        Action action = () => ZipEndOfCentralDirectory.Parse(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    private static byte[] CreateEocdBuffer(
        ushort diskNumber,
        ushort cdStartDisk,
        ushort entriesOnDisk,
        ushort entriesTotal,
        uint sizeOfCd,
        uint offsetOfCd,
        byte[] comment)
    {
        var buffer = new byte[22 + comment.Length];

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer, 0x06054B50);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(4), diskNumber);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(6), cdStartDisk);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(8), entriesOnDisk);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(10), entriesTotal);

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(12), sizeOfCd);

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(16), offsetOfCd);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(20), (ushort)comment.Length);

        comment.CopyTo(buffer, 22);

        return buffer;
    }
}
