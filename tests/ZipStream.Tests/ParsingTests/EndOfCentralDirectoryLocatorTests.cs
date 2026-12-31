using System.Buffers.Binary;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.EocdLocator)]
public sealed class EndOfCentralDirectoryLocatorTests
{
    [Theory(DisplayName = "FindEocdSignature finds EOCD with supported comment lengths")]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(ushort.MaxValue)]
    public void FindEocdSignature_FindsEocdWithComment(int commentLength)
    {
        // Arrange
        var buffer = CreateEocdBuffer(commentLength);
        const int expectedOffset = 0;

        // Act
        var actualOffset = EndOfCentralDirectoryLocator.FindEocdSignature(buffer);

        // Assert
        Assert.Equal(expectedOffset, actualOffset);
    }

    [Fact(DisplayName = "FindEocdSignature returns -1 when signature is absent")]
    public void FindEocdSignature_ReturnsMinusOne_WhenSignatureIsAbsent()
    {
        // Arrange
        var buffer = new byte[64];

        // Act
        var actualOffset = EndOfCentralDirectoryLocator.FindEocdSignature(buffer);

        // Assert
        Assert.Equal(-1, actualOffset);
    }

    [Fact(DisplayName = "FindEocdSignature skips a false signature inside the ZIP comment")]
    public void FindEocdSignature_SkipsFalseSignatureInsideComment()
    {
        // Arrange
        const int commentLength = 32;
        var buffer = CreateEocdBuffer(commentLength);
        const int expectedOffset = 0;

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(22, sizeof(uint)),
            0x06054B50);

        // Ложный кандидат не должен заканчиваться на конце буфера.
        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(42, sizeof(ushort)),
            1);

        // Act
        var actualOffset = EndOfCentralDirectoryLocator.FindEocdSignature(buffer);

        // Assert
        Assert.Equal(expectedOffset, actualOffset);
    }

    [Theory(DisplayName = "IsValidEocd returns true for valid EOCD records")]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(128)]
    public void IsValidEocd_ReturnsTrueForValidEocd(int commentLength)
    {
        // Arrange
        var buffer = CreateEocdBuffer(commentLength);

        // Act
        var actual = EndOfCentralDirectoryLocator.IsValidEocd(buffer, 0);

        // Assert
        Assert.True(actual);
    }

    [Fact(DisplayName = "IsValidEocd returns false when EOCD fixed part is truncated")]
    public void IsValidEocd_ReturnsFalseWhenFixedPartIsTruncated()
    {
        // Arrange
        var buffer = new byte[21];

        // Act
        var actual = EndOfCentralDirectoryLocator.IsValidEocd(buffer, 0);

        // Assert
        Assert.False(actual);
    }

    [Fact(DisplayName = "IsValidEocd returns false when comment length exceeds buffer")]
    public void IsValidEocd_ReturnsFalseWhenCommentLengthExceedsBuffer()
    {
        // Arrange
        var buffer = CreateEocdBuffer(0);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(20, sizeof(ushort)),
            1);

        // Act
        var actual = EndOfCentralDirectoryLocator.IsValidEocd(buffer, 0);

        // Assert
        Assert.False(actual);
    }

    [Fact(DisplayName = "IsValidEocd returns false when EOCD does not end at buffer boundary")]
    public void IsValidEocd_ReturnsFalseWhenEocdDoesNotEndAtBufferBoundary()
    {
        // Arrange
        var buffer = new byte[23];

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(0, sizeof(uint)),
            0x06054B50);

        // Act
        var actual = EndOfCentralDirectoryLocator.IsValidEocd(buffer, 0);

        // Assert
        Assert.False(actual);
    }

    [Fact(DisplayName = "IsValidEocd returns false for a false signature inside ZIP comment")]
    public void IsValidEocd_ReturnsFalseForFalseSignatureInsideComment()
    {
        // Arrange
        const int commentLength = 32;
        const int falseSignatureOffset = 22;

        var buffer = CreateEocdBuffer(commentLength);

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(falseSignatureOffset, sizeof(uint)),
            0x06054B50);

        // CommentLength ложного кандидата равен 1:
        // кандидат не заканчивается на последнем байте буфера.
        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(falseSignatureOffset + 20, sizeof(ushort)),
            1);

        // Act
        var actual = EndOfCentralDirectoryLocator.IsValidEocd(
            buffer,
            falseSignatureOffset);

        // Assert
        Assert.False(actual);
    }

    [Theory(DisplayName = "TryGetEocdResult returns correct values for valid EOCD")]
    [InlineData(0)]
    [InlineData(65535)]
    public void TryGetEocdResult_ReturnsCorrectValuesForValidEocd(int commentLength)
    {
        // Arrange
        const uint expectedOffsetOfCD = 0x12345678;
        const uint expectedSizeOfCD = 0x000ABCDE;

        var buffer = CreateEocdBuffer(commentLength);

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, sizeof(uint)), expectedSizeOfCD);

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, sizeof(uint)), expectedOffsetOfCD);

        // Act
        var success = EndOfCentralDirectoryLocator.TryGetEocdResult(
            buffer,
            0,
            out var result);

        // Assert
        Assert.True(success);
        Assert.Equal(expectedOffsetOfCD, result.OffsetOfCD);
        Assert.Equal(expectedSizeOfCD, result.SizeOfCD);
        Assert.Equal((ushort)commentLength, result.CommentLength);
    }

    [Fact(DisplayName = "FindEocdSignature returns -1 when buffer is empty")]
    public void FindEocdSignature_ReturnsMinusOne_WhenBufferIsEmpty()
    {
        // Arrange
        var buffer = Array.Empty<byte>();

        // Act
        var actualOffset = EndOfCentralDirectoryLocator.FindEocdSignature(buffer);

        // Assert
        Assert.Equal(-1, actualOffset);
    }

    [Fact(DisplayName = "Locate throws InvalidDataException when buffer is empty")]
    public void Locate_ThrowsInvalidDataException_WhenBufferIsEmpty()
    {
        // Arrange
        var buffer = Array.Empty<byte>();

        // Act
        Action action = () => EndOfCentralDirectoryLocator.Locate(buffer);

        // Assert
        Assert.Throws<InvalidDataException>(action);
    }

    private static byte[] CreateEocdBuffer(int commentLength)
    {
        var buffer = new byte[22 + commentLength];

        BinaryPrimitives.WriteUInt32LittleEndian(
            buffer.AsSpan(0, sizeof(uint)),
            0x06054B50);

        BinaryPrimitives.WriteUInt16LittleEndian(
            buffer.AsSpan(20, sizeof(ushort)),
            (ushort)commentLength);

        return buffer;
    }
}
