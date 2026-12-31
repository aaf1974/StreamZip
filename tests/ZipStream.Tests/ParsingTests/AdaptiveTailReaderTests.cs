using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Area, TestTraits.Parsing)]
public sealed class AdaptiveTailReaderTests
{
    [Fact(DisplayName = "LocateAsync finds EOCD with a 64 KiB comment using the initial 128 KiB tail")]
    public async Task LocateAsync_FindsEocdWith64KiBComment_WithoutExpansion()
    {
        // Arrange
        var archive = CreateOrdinaryArchive(ushort.MaxValue);
        var handler = new RangeRecordingHandler(archive);
        using var client = new HttpClient(handler);

        // Act
        var result = await EndOfCentralDirectoryLocator.LocateAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(0u, result.OffsetOfCD);
        Assert.Equal(0u, result.SizeOfCD);
        Assert.Equal(ushort.MaxValue, result.CommentLength);
        Assert.Equal(new[] { "bytes=-131072" }, handler.RangeHeaders);
    }

    [Fact(DisplayName = "LocateAsync expands the tail to 512 KiB when ZIP64 EOCD is outside 128 KiB")]
    public async Task LocateAsync_ExpandsTo512KiB_WhenZip64EocdDoesNotFitIn128KiB()
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 500 * 1024, extensibleDataLength: 200 * 1024);
        var handler = new RangeRecordingHandler(archive);
        using var client = new HttpClient(handler);

        // Act
        var result = await EndOfCentralDirectoryLocator.LocateAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(0u, result.OffsetOfCD);
        Assert.Equal(0u, result.SizeOfCD);
        Assert.Equal(2, handler.RangeHeaders.Count);
        Assert.Equal("bytes=-131072", handler.RangeHeaders[0]);
        Assert.Equal(
            $"bytes={archive.Length - 512 * 1024}-{archive.Length - 131072 - 1}",
            handler.RangeHeaders[1]);
    }

    [Fact(DisplayName = "LocateAsync expands the tail to 4 MiB when ZIP64 EOCD is outside 512 KiB")]
    public async Task LocateAsync_ExpandsTo4MiB_WhenZip64EocdDoesNotFitIn512KiB()
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 4_500 * 1024, extensibleDataLength: 1024 * 1024);
        var handler = new RangeRecordingHandler(archive);
        using var client = new HttpClient(handler);

        // Act
        var result = await EndOfCentralDirectoryLocator.LocateAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(0u, result.OffsetOfCD);
        Assert.Equal(0u, result.SizeOfCD);
        Assert.Equal(3, handler.RangeHeaders.Count);
        Assert.Equal("bytes=-131072", handler.RangeHeaders[0]);
        Assert.Equal(
            $"bytes={archive.Length - 512 * 1024}-{archive.Length - 131072 - 1}",
            handler.RangeHeaders[1]);
        Assert.Equal(
            $"bytes={archive.Length - 4 * 1024 * 1024}-{archive.Length - 512 * 1024 - 1}",
            handler.RangeHeaders[2]);
    }

    [Fact(DisplayName = "LocateAsync throws InvalidDataException when ZIP64 EOCD exceeds the 4 MiB tail")]
    public async Task LocateAsync_ThrowsInvalidDataException_WhenZip64EocdDoesNotFitIn4MiB()
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 4_500 * 1024, extensibleDataLength: 5 * 1024 * 1024);
        var handler = new RangeRecordingHandler(archive);
        using var client = new HttpClient(handler);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            EndOfCentralDirectoryLocator.LocateAsync(client, TestFiles.FileUri));

        // Assert
        Assert.Contains("maximum 4 MiB", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, handler.RangeHeaders.Count);
        Assert.Equal(
            $"bytes={archive.Length - 4 * 1024 * 1024}-{archive.Length - 512 * 1024 - 1}",
            handler.RangeHeaders[2]);
    }

    [Fact(DisplayName = "Parsing requests only missing bytes when Content-Range is available")]
    public async Task ReadAsync_RequestsOnlyMissingBytes_WhenContentRangeIsAvailable()
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 500 * 1024, extensibleDataLength: 200 * 1024);
        var handler = new RangeRecordingHandler(archive);
        using var client = new HttpClient(handler);

        // Act
        var buffer = await AdaptiveTailReader.ReadAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(512 * 1024, buffer.Length);
        Assert.Equal(2, handler.RangeHeaders.Count);
        Assert.Equal("bytes=-131072", handler.RangeHeaders[0]);

        var expectedStart = archive.Length - 512 * 1024;
        var expectedEnd = archive.Length - 131072 - 1;
        Assert.Equal($"bytes={expectedStart}-{expectedEnd}", handler.RangeHeaders[1]);
        Assert.Equal(512L * 1024, handler.BytesServed);
    }

    [Fact(DisplayName = "Parsing repeats a larger suffix request when Content-Range is hidden")]
    public async Task ReadAsync_RepeatsLargerSuffixRequest_WhenContentRangeIsHidden()
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 500 * 1024, extensibleDataLength: 200 * 1024);
        var handler = new RangeRecordingHandler(archive, exposeContentRange: false);
        using var client = new HttpClient(handler);

        // Act
        var buffer = await AdaptiveTailReader.ReadAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(512 * 1024, buffer.Length);
        Assert.Equal(new[] { "bytes=-131072", "bytes=-524288" }, handler.RangeHeaders);
        Assert.Equal(131072L + 512 * 1024, handler.BytesServed);
    }

    [Fact(DisplayName = "ReadAsync uses custom initial TailSize and requests only missing prefix bytes on expansion")]
    public async Task ReadAsync_UsesCustomTailSize_WhenOptionsProvided()
    {
        // Arrange
        const int customTailSize = 65_557;
        const int extensibleDataLength = 70_000;
        const int prefixLength = 100_000;

        var archive = CreateZip64Archive(prefixLength, extensibleDataLength);
        var handler = new StubZipServer(archive);
        using var client = new HttpClient(handler);
        var options = new RemoteZipOptions { TailSize = customTailSize };

        // Act
        var tail = await AdaptiveTailReader.ReadAsync(
            client,
            TestFiles.FileUri,
            options);

        // Assert
        Assert.Equal(2, handler.HeaderLog.Count);
        Assert.Equal($"bytes=-{customTailSize}", handler.HeaderLog[0].Range);

        var expectedSecondFrom = archive.Length - RemoteZipOptions.DefaultTailSize;
        var expectedSecondTo = archive.Length - customTailSize - 1;
        Assert.Equal($"bytes={expectedSecondFrom}-{expectedSecondTo}", handler.HeaderLog[1].Range);

        var expectedTailLength = archive.Length - prefixLength;
        Assert.Equal(RemoteZipOptions.DefaultTailSize, tail.Length);
        Assert.Equal(
            archive.AsSpan(prefixLength, expectedTailLength).ToArray(),
            tail.AsSpan(tail.Length - expectedTailLength, expectedTailLength).ToArray());
    }

    [Theory(DisplayName = "ReadAsync throws InvalidDataException for multi-disk ZIP64 locator or EOCD fields")]
    [InlineData(1u, 1u, 0u, 0u, 1ul, 1ul, true)]   // Locator.DiskWithZip64Eocd != 0 (Content-Range)
    [InlineData(0u, 2u, 0u, 0u, 1ul, 1ul, true)]   // Locator.TotalDisks != 1 (Content-Range)
    [InlineData(0u, 1u, 1u, 0u, 1ul, 1ul, true)]   // Zip64Eocd.DiskNumber != 0 (Content-Range)
    [InlineData(0u, 1u, 0u, 1u, 1ul, 1ul, true)]   // Zip64Eocd.CdStartDisk != 0 (Content-Range)
    [InlineData(0u, 1u, 0u, 0u, 1ul, 2ul, true)]   // Zip64Eocd.EntriesOnDisk != EntriesTotal (Content-Range)
    [InlineData(0u, 1u, 1u, 0u, 1ul, 1ul, false)]  // Zip64Eocd.DiskNumber != 0 (CORS heuristic)
    [InlineData(0u, 1u, 0u, 0u, 1ul, 2ul, false)]  // Zip64Eocd.EntriesOnDisk != EntriesTotal (CORS heuristic)
    public async Task ReadAsync_ThrowsInvalidDataException_WhenZip64DeclaresMultiDisk(
    uint locatorDisk,
    uint locatorTotalDisks,
    uint zip64DiskNumber,
    uint zip64CdStartDisk,
    ulong entriesOnDisk,
    ulong entriesTotal,
    bool exposeContentRange)
    {
        // Arrange
        var archive = CreateZip64Archive(prefixLength: 1024, extensibleDataLength: 0);

        var eocdOffset = archive.Length - 22;
        var locatorOffset = eocdOffset - 20;
        var zip64Offset = locatorOffset - 56;

        // Patch ZIP64 EOCD fields.
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(zip64Offset + 16, 4), zip64DiskNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(zip64Offset + 20, 4), zip64CdStartDisk);
        BinaryPrimitives.WriteUInt64LittleEndian(archive.AsSpan(zip64Offset + 24, 8), entriesOnDisk);
        BinaryPrimitives.WriteUInt64LittleEndian(archive.AsSpan(zip64Offset + 32, 8), entriesTotal);

        // Patch ZIP64 Locator fields.
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(locatorOffset + 4, 4), locatorDisk);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(locatorOffset + 16, 4), locatorTotalDisks);

        var handler = new StubZipServer(archive)
        {
            ExposeContentRange = exposeContentRange
        };
        using var client = new HttpClient(handler);

        // Act / Assert
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            AdaptiveTailReader.ReadAsync(
                client,
                new Uri("https://example.test")));

        Assert.Contains("Multi-disk", exception.Message);
    }

    private static byte[] CreateOrdinaryArchive(int commentLength)
    {
        var archive = new byte[22 + commentLength];
        BinaryPrimitives.WriteUInt32LittleEndian(archive, 0x06054B50);
        BinaryPrimitives.WriteUInt16LittleEndian(archive.AsSpan(20, sizeof(ushort)), (ushort)commentLength);
        return archive;
    }

    private static byte[] CreateZip64Archive(int prefixLength, int extensibleDataLength)
    {
        const int zip64FixedSize = 56;
        const int locatorSize = 20;
        const int eocdSize = 22;

        var zip64RecordLength = checked(zip64FixedSize + extensibleDataLength);
        var locatorOffset = checked(prefixLength + zip64RecordLength);
        var archive = new byte[checked(locatorOffset + locatorSize + eocdSize)];
        archive.AsSpan(0, prefixLength).Fill(0xA5);

        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(prefixLength, sizeof(uint)), 0x06064B50);
        BinaryPrimitives.WriteUInt64LittleEndian(
            archive.AsSpan(prefixLength + 4, sizeof(ulong)),
            (ulong)(44 + extensibleDataLength));
        archive.AsSpan(prefixLength + zip64FixedSize, extensibleDataLength).Fill(0x5A);

        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(locatorOffset, sizeof(uint)), 0x07064B50);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(locatorOffset + 4, sizeof(uint)), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(archive.AsSpan(locatorOffset + 8, sizeof(ulong)), (ulong)prefixLength);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(locatorOffset + 16, sizeof(uint)), 1);

        var eocdOffset = locatorOffset + locatorSize;
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(eocdOffset, sizeof(uint)), 0x06054B50);
        return archive;
    }

    private sealed class RangeRecordingHandler(
        byte[] archive,
        bool exposeContentRange = true) : HttpMessageHandler
    {
        internal List<string> RangeHeaders { get; } = [];
        internal long BytesServed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var range = request.Headers.Range
                ?? throw new InvalidOperationException("The request did not contain a Range header.");
            var rangeText = range.ToString();
            RangeHeaders.Add(rangeText);

            long from;
            long to;
            if (range.Ranges.Single().From is null)
            {
                var suffixLength = range.Ranges.Single().To!.Value;
                from = Math.Max(0, archive.LongLength - suffixLength);
                to = archive.LongLength - 1;
            }
            else
            {
                from = range.Ranges.Single().From!.Value;
                to = Math.Min(range.Ranges.Single().To!.Value, archive.LongLength - 1);
            }

            var body = archive.AsSpan(checked((int)from), checked((int)(to - from + 1))).ToArray();
            BytesServed += body.Length;

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(body)
            };

            if (exposeContentRange)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, archive.LongLength);

            return Task.FromResult(response);
        }
    }
}
