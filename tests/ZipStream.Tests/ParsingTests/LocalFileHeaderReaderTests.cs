using System.Buffers.Binary;
using ZipStream.Testing;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.LocalFileHeaderReader)]
public sealed class LocalFileHeaderReaderTests
{
    [Theory(DisplayName = "ReadAsync calculates DataOffset from the Local File Header")]
    [InlineData("ordinary-stored.zip", 46)]
    [InlineData("ordinary-deflate.zip", 47)]
    [InlineData("comment-64k.zip", 47)]
    public async Task ReadAsync_ReturnsExpectedDataOffset_WhenFixtureIsValid(
        string fixtureName,
        long expectedDataOffset)
    {
        // Arrange
        var archive = await ReadFixtureAsync(fixtureName);

        // Act
        var (entry, header) = await ReadEntryAndHeaderAsync(archive);

        // Assert
        Assert.Equal(expectedDataOffset, header.DataOffset);
        Assert.Equal((ushort)20, header.VersionNeeded);
        Assert.Equal(entry.FileNameLength, header.FileNameLength);
        Assert.Equal(entry.Flags, header.Flags);
        Assert.Equal(entry.Method, header.Method);
        Assert.Equal((ushort)0, header.ModTime);
        Assert.Equal((ushort)0x21, header.ModDate);
        Assert.Equal(entry.Crc32, header.Crc32);
        Assert.Equal(entry.CompressedSize, header.CompressedSize);
        Assert.Equal(entry.UncompressedSize, header.UncompressedSize);
    }

    [Fact(DisplayName = "ReadAsync calculates DataOffset using Local File Header ExtraFieldLength when it differs from Central Directory")]
    public async Task ReadAsync_UsesLocalExtraFieldLength_WhenLengthsDiffer()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        const ushort localExtraFieldLength = 2;

        BinaryPrimitives.WriteUInt16LittleEndian(
            archive.AsSpan(28, 2),
            localExtraFieldLength);

        // Act
        var (entry, header) = await ReadEntryAndHeaderAsync(archive);

        // Assert
        Assert.Equal((ushort)0, entry.ExtraFieldLength);
        Assert.Equal(localExtraFieldLength, header.ExtraFieldLength);
        Assert.Equal(48L, header.DataOffset);
    }

    [Fact(DisplayName = "ReadAsync uses Central Directory CRC and sizes when Data Descriptor flag is set")]
    public async Task ReadAsync_UsesCentralDirectoryMetadata_WhenDataDescriptorFlagIsSet()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);
        var centralDirectoryOffset = checked((int)eocd.OffsetOfCD);
        const ushort dataDescriptorFlag = 1 << 3;

        BinaryPrimitives.WriteUInt16LittleEndian(
            archive.AsSpan(6, 2),
            dataDescriptorFlag);

        BinaryPrimitives.WriteUInt32LittleEndian(
            archive.AsSpan(14, 4),
            0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            archive.AsSpan(18, 4),
            0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            archive.AsSpan(22, 4),
            0);

        BinaryPrimitives.WriteUInt16LittleEndian(
            archive.AsSpan(centralDirectoryOffset + 8, 2),
            dataDescriptorFlag);

        // Act
        var (entry, header) = await ReadEntryAndHeaderAsync(archive);

        // Assert
        Assert.Equal(dataDescriptorFlag, header.Flags & dataDescriptorFlag);
        Assert.Equal(0u, header.HeaderCrc32);
        Assert.Equal(0u, header.HeaderCompressedSize);
        Assert.Equal(0u, header.HeaderUncompressedSize);
        Assert.Equal(entry.Crc32, header.Crc32);
        Assert.Equal(entry.CompressedSize, header.CompressedSize);
        Assert.Equal(entry.UncompressedSize, header.UncompressedSize);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException with prepended data message when Local File Header signature is invalid")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenSignatureIsInvalid()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        archive[0] = 0;

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntryAndHeaderAsync(archive));

        // Assert
        Assert.Contains("prepended data is not supported", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when the fixed Local File Header is outside the archive")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenFixedHeaderIsTruncated()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);
        var centralDirectoryOffset = checked((int)eocd.OffsetOfCD);
        var invalidLocalHeaderOffset = checked((uint)(archive.Length - 10));

        BinaryPrimitives.WriteUInt32LittleEndian(
            archive.AsSpan(centralDirectoryOffset + 42, 4),
            invalidLocalHeaderOffset);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntryAndHeaderAsync(archive));

        // Assert
        Assert.Contains("The HTTP Range response for bytes", exception.Message);
    }

    private static async Task<(CentralDirectoryEntry Entry, LocalFileHeader Header)> ReadEntryAndHeaderAsync(
        byte[] archive)
    {
        var handler = new StubZipServer(archive);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/archive.zip"),
            new RemoteZipOptions { TailSize = 128 * 1024 });

        await using (stream)
        {
            var eocd = ReadEocd(archive);

            var entries = await CentralDirectoryReader.ReadAsync(
                stream,
                eocd.OffsetOfCD,
                eocd.SizeOfCD,
                eocd.DiskNumber,
                eocd.EntriesOnDisk,
                eocd.EntriesTotal);

            var entry = Assert.Single(entries);

            var header = await LocalFileHeaderReader.ReadAsync(
                stream,
                entry);

            return (entry, header);
        }
    }

    private static async Task<byte[]> ReadFixtureAsync(string fixtureName)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            fixtureName);

        return await File.ReadAllBytesAsync(path);
    }

    private static ZipEndOfCentralDirectory ReadEocd(byte[] archive)
    {
        var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(archive);

        if (eocdOffset < 0)
            throw new InvalidDataException("The fixture does not contain an EOCD record.");

        return ZipEndOfCentralDirectory.Parse(archive.AsSpan(eocdOffset));
    }
}
