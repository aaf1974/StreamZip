using System.Buffers.Binary;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.CentralDirectoryReader)]
public sealed class CentralDirectoryReaderTests
{
    // ZIP specification version 2.0 (major * 10 + minor = 20), standard for Deflate/Store fixtures.
    private const ushort ZipVersion20 = 20;

    [Theory(DisplayName = "ReadAsync parses the MVP Central Directory fixture entry correctly")]
    [InlineData("ordinary-stored.zip", "stored-entry.txt", 0, 69, 69, 0x72FCFDCAu, 46)]
    [InlineData("ordinary-deflate.zip", "deflate-entry.txt", 8, 53, 1248, 0x04F04FCBu, 47)]
    [InlineData("comment-64k.zip", "comment-entry.txt", 0, 48, 48, 0xA5E86C35u, 47)]
    public async Task ReadAsync_ReturnsExpectedEntry_WhenFixtureIsValid(
        string fixtureName,
        string expectedName,
        ushort expectedMethod,
        uint expectedCompressedSize,
        uint expectedUncompressedSize,
        uint expectedCrc32,
        int expectedDataOffset)
    {
        // Arrange
        var archive = await ReadFixtureAsync(fixtureName);
        var eocd = ReadEocd(archive);
        var entries = await ReadEntriesAsync(archive, eocd);

        // Act
        var actual = Assert.Single(entries);
        var actualDataOffset = CalculateDataOffset(archive, actual.LocalHeaderOffset);

        // Assert
        Assert.Equal(expectedName, actual.DecodeFileName());
        Assert.Equal(ZipVersion20, actual.VersionMadeBy);
        Assert.Equal(ZipVersion20, actual.VersionNeeded);
        Assert.Equal((ushort)0, actual.Flags);
        Assert.Equal(expectedMethod, actual.Method);
        Assert.Equal((ushort)0, actual.ModTime);
        Assert.Equal((ushort)0x21, actual.ModDate);
        Assert.Equal(expectedCrc32, actual.Crc32);
        Assert.Equal(expectedCompressedSize, actual.CompressedSize);
        Assert.Equal(expectedUncompressedSize, actual.UncompressedSize);
        Assert.Equal((ushort)expectedName.Length, actual.FileNameLength);
        Assert.Equal((ushort)0, actual.ExtraFieldLength);
        Assert.Equal((ushort)0, actual.CommentLength);
        Assert.Equal((ushort)0, actual.DiskStart);
        Assert.Equal((ushort)0, actual.InternalAttrs);
        Assert.Equal(0u, actual.ExternalAttrs);
        Assert.Equal(0u, actual.LocalHeaderOffset);
        Assert.Empty(actual.ExtraField.ToArray());
        Assert.Empty(actual.Comment.ToArray());
        Assert.Equal(expectedDataOffset, actualDataOffset);
    }

    [Fact(DisplayName = "ReadAsync reads Central Directories larger than 8 MiB in 64 KiB ranges")]
    public async Task ReadAsync_Uses64KiBChunks_WhenCentralDirectoryExceeds8MiB()
    {
        // Arrange
        const int recordSize = 46;
        const int entryCount = 182_362;
        const int centralDirectorySize = recordSize * entryCount;

        var archive = new byte[centralDirectorySize];

        for (var offset = 0; offset < archive.Length; offset += recordSize)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                archive.AsSpan(offset, 4),
                0x02014B50);
        }

        var handler = new StubZipServer(archive);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/large-archive.zip"),
            new RemoteZipOptions { TailSize = 128 * 1024 });

        // Act
        IReadOnlyList<CentralDirectoryEntry> entries;

        await using (stream)
        {
            entries = await CentralDirectoryReader.ReadAsync(
                stream,
                offsetOfCD: 0,
                sizeOfCD: centralDirectorySize,
                diskNumber: 0,
                entriesOnDisk: entryCount,
                entriesTotal: entryCount);
        }

        // Assert
        const long expectedChunkSize = 64L * 1024;
        Assert.Equal(entryCount, entries.Count);

        var centralDirectoryRequests = handler.HeaderLog.Skip(1).ToArray();
        Assert.True(centralDirectoryRequests.Length > 1);

        var parsedRanges = centralDirectoryRequests
            .Select(request =>
            {
                Assert.True(RangeHeaderValue.TryParse(request.Range, out var range));
                Assert.NotNull(range);

                var rangeItem = Assert.Single(range!.Ranges);

                Assert.NotNull(rangeItem.From);
                Assert.NotNull(rangeItem.To);

                return (From: rangeItem.From!.Value, To: rangeItem.To!.Value);
            })
            .ToArray();

        Assert.Equal(0L, parsedRanges[0].From);
        Assert.Equal(centralDirectorySize - 1L, parsedRanges[^1].To);

        for (var i = 1; i < parsedRanges.Length; i++)
        {
            Assert.Equal(parsedRanges[i - 1].To + 1, parsedRanges[i].From);
        }

        Assert.All(parsedRanges.SkipLast(1), range =>
            Assert.Equal(expectedChunkSize, range.To - range.From + 1));

        var lastRange = parsedRanges[^1];
        Assert.InRange(lastRange.To - lastRange.From + 1, 1L, expectedChunkSize);

        var totalBytesRequested = parsedRanges.Sum(range => range.To - range.From + 1);
        Assert.Equal(centralDirectorySize, totalBytesRequested);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when Central Directory signature is invalid")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenSignatureIsInvalid()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);

        archive[checked((int)eocd.OffsetOfCD)] = 0;

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntriesAsync(archive, eocd));

        // Assert
        Assert.Contains("signature is invalid", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when archive diskNumber is not zero")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenDiskNumberIsNotZero()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntriesAsync(archive, eocd, diskNumber: 1));

        // Assert
        Assert.Contains("diskNumber must be 0", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when entriesTotal differs from entriesOnDisk")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenEntryCountsDiffer()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntriesAsync(archive, eocd, entriesOnDisk: 0));

        // Assert
        Assert.Contains("entriesTotal must equal entriesOnDisk", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync reports unsupported prepended data when OffsetOfCD does not point to a Central Directory signature")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenOffsetPointsToPrependedData()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);

        archive[checked((int)eocd.OffsetOfCD)] = 0x7F;

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntriesAsync(archive, eocd));

        // Assert
        Assert.Contains("prepended data is not supported", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when a Central Directory record is truncated")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenRecordIsTruncated()
    {
        // Arrange
        var archive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(archive);
        var truncatedSize = eocd.SizeOfCD - 1;

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadEntriesAsync(archive, eocd, sizeOfCD: truncatedSize));

        // Assert
        Assert.Contains("truncated", exception.Message);
    }

    [Fact(DisplayName = "ReadAsync rejects an archive with 100 bytes of prepended data")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenArchiveHasPrependedData()
    {
        // Arrange
        var originalArchive = await ReadFixtureAsync("ordinary-stored.zip");
        var eocd = ReadEocd(originalArchive);

        const int prependedDataLength = 100;

        var archive = new byte[prependedDataLength + originalArchive.Length];

        archive.AsSpan(0, prependedDataLength).Fill(0xA5);
        originalArchive.CopyTo(archive, prependedDataLength);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => ReadEntriesAsync(archive, eocd));

        // Assert
        Assert.Contains(
            "prepended data is not supported",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "ReadAsync throws InvalidDataException when entriesTotal exceeds int.MaxValue")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenEntriesTotalExceedsIntMaxValue()
    {
        // Arrange
        const ulong unsupportedEntriesTotal = (ulong)int.MaxValue + 1;
        var handler = new StubZipServer(new byte[128]);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions());

        // Act / Assert
        await using (stream)
        {
            var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
                CentralDirectoryReader.ReadAsync(
                    stream,
                    offsetOfCD: 0,
                    sizeOfCD: 46,
                    diskNumber: 0,
                    entriesOnDisk: unsupportedEntriesTotal,
                    entriesTotal: unsupportedEntriesTotal));

            Assert.Contains(unsupportedEntriesTotal.ToString(), exception.Message);
            Assert.Contains(int.MaxValue.ToString(), exception.Message);
        }
    }

    [Theory(DisplayName = "ReadAsync validates ZIP64 extra field when diskStart is 0xFFFF")]
    [InlineData(0u, true)]
    [InlineData(4u, false)]
    public async Task ReadAsync_ValidatesZip64DiskStart_WhenDiskStartIsSentinel(
    uint resolvedDiskStart,
    bool shouldSucceed)
    {
        // Arrange: build a 46-byte CD record with diskStart = 0xFFFF and a 16-byte ZIP64 extra field (header 4B + headerId 2B + size 2B + diskStart 4B = 12B).
        var extraField = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(0, 2), 0x0001); // ZIP64 tag
        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(2, 2), 4);      // payload size (uint diskStart)
        BinaryPrimitives.WriteUInt32LittleEndian(extraField.AsSpan(4, 4), resolvedDiskStart);

        var record = new byte[46 + extraField.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0, 4), 0x02014B50);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(30, 2), (ushort)extraField.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(34, 2), ushort.MaxValue);
        extraField.CopyTo(record.AsSpan(46));

        var handler = new StubZipServer(record);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            RemoteZipOptions.Default);

        // Act / Assert
        await using (stream)
        {
            if (shouldSucceed)
            {
                var entries = await CentralDirectoryReader.ReadAsync(
                    stream,
                    offsetOfCD: 0,
                    sizeOfCD: (ulong)record.Length,
                    diskNumber: 0,
                    entriesOnDisk: 1,
                    entriesTotal: 1);

                var entry = Assert.Single(entries);
                Assert.Equal(ushort.MaxValue, entry.DiskStart);
            }
            else
            {
                var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
                    CentralDirectoryReader.ReadAsync(
                        stream,
                        offsetOfCD: 0,
                        sizeOfCD: (ulong)record.Length,
                        diskNumber: 0,
                        entriesOnDisk: 1,
                        entriesTotal: 1));

                Assert.Contains("Multi-disk", exception.Message);
            }
        }
    }


    private static async Task<IReadOnlyList<CentralDirectoryEntry>> ReadEntriesAsync(
        byte[] archive,
        ZipEndOfCentralDirectory eocd,
        ulong? diskNumber = null,
        ulong? entriesOnDisk = null,
        ulong? sizeOfCD = null)
    {
        var handler = new StubZipServer(archive);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/archive.zip"),
            new RemoteZipOptions { TailSize = 128 * 1024 });

        await using (stream)
        {
            return await CentralDirectoryReader.ReadAsync(
                stream,
                eocd.OffsetOfCD,
                sizeOfCD ?? eocd.SizeOfCD,
                diskNumber ?? eocd.DiskNumber,
                entriesOnDisk ?? eocd.EntriesOnDisk,
                eocd.EntriesTotal);
        }
    }

    private static async Task<byte[]> ReadFixtureAsync(string fixtureName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);

        return await File.ReadAllBytesAsync(path);
    }

    private static ZipEndOfCentralDirectory ReadEocd(byte[] archive)
    {
        var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(archive);

        if (eocdOffset < 0)
            throw new InvalidDataException("The fixture does not contain an EOCD record.");

        return ZipEndOfCentralDirectory.Parse(archive.AsSpan(eocdOffset));
    }

    private static int CalculateDataOffset(byte[] archive, uint localHeaderOffset)
    {
        var offset = checked((int)localHeaderOffset);

        var fileNameLength =
            BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(offset + 26, 2));

        var extraFieldLength =
            BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(offset + 28, 2));

        return checked(offset + 30 + fileNameLength + extraFieldLength);
    }
}
