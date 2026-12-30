using System.Net;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure.Http;
using ZipStream.Tests.TestInfrastructure.Streams;

namespace ZipStream.Tests.HttpRangeStreamTests.Fallback;

public sealed class HttpRangeStreamFallbackTests
{
    [Fact]
    public async Task Fallback_SmallFile_BuffersEntirely()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(TestFiles.FileBytes.Length, file.Length);
            Assert.Equal(TestFiles.FileBytes, stream.FallbackCache.ToArray());
            Assert.Equal(1, server.Requests);
        }
    }

    [Fact(DisplayName = "Fallback throws InvalidDataException before opening stream when Content-Length exceeds MaxBufferLength")]
    public async Task Fallback_ExceedsMaxBufferLength_WithContentLength_ThrowsInvalidData()
    {
        var content = new TrackingContent(TestFiles.FileBytes, exposeLength: true);
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client, TestFiles.FileUri,
                new RemoteZipOptions { MaxBufferLength = TestFiles.FileBytes.Length - 1 }));

        Assert.Contains("MaxBufferLength", exception.Message);
        Assert.True(content.TryComputeLengthCount > 0);
        Assert.Equal(TestFiles.FileBytes.Length, content.Headers.ContentLength);
        Assert.Equal(0, content.StreamOpenCount);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "Fallback throws InvalidDataException when response without Content-Length exceeds MaxBufferLength")]
    public async Task Fallback_ExceedsMaxBufferLength_WithoutContentLength_ThrowsInvalidData()
    {
        var body = new NonSeekableReadStream(TestFiles.FileBytes);
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client, TestFiles.FileUri,
                new RemoteZipOptions { MaxBufferLength = TestFiles.FileBytes.Length - 1 }));

        Assert.Contains("MaxBufferLength", exception.Message);
        // The stream must have been opened and read (at least MaxBufferLength bytes,
        // plus one probe byte to detect the overflow). This guards against a regression
        // where the exception is thrown before any body read.
        Assert.InRange(body.BytesRead, 1, TestFiles.FileBytes.Length);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Fallback_ReadAsync_ReturnsZeroAtEndOfBuffer()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            var destination = new byte[TestFiles.FileBytes.Length + 1];
            Assert.Equal(TestFiles.FileBytes.Length, await stream.ReadAsync(destination));
            Assert.Equal(0, await stream.ReadAsync(destination));
        }
    }

    [Theory(DisplayName = "HttpRangeStream.CreateAsync throws ArgumentOutOfRangeException when MaxBufferLength is out of valid range")]
    [InlineData(-1L)]
    [InlineData(0L)]
    [InlineData((long)int.MaxValue + 1)]
    public async Task CreateAsync_InvalidMaxBufferLength_ThrowsArgumentOutOfRangeException(long maxBufferLength)
    {
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, TestFiles.FileUri,
                new RemoteZipOptions { MaxBufferLength = maxBufferLength }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync accepts MaxBufferLength equal to Int32.MaxValue without allocating the maximum buffer")]
    public async Task CreateAsync_MaxBufferLengthIntMaxValue_AcceptedWithoutAllocation()
    {
        // Arrange
        byte[] responseBody = [10, 20, 30, 40];

        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(responseBody)
            });
        using var client = new HttpClient(handler);

        // Act
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { MaxBufferLength = int.MaxValue });

        // Assert
        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(responseBody.Length, file.Length);
            Assert.Equal(responseBody, stream.FallbackCache.ToArray());
            Assert.Equal(responseBody.Length, stream.FallbackCache.Length);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "CreateAsync accepts MaxBufferLength equal to Int32.MaxValue without allocating the maximum buffer")]
    public async Task CreateAsync_MaxBufferLengthIntMaxValue_AcceptedWithoutAllocation_GC()
    {
        // Arrange
        byte[] responseBody = [10, 20, 30, 40];
        const long maxReasonableAllocationBytes = 10 * 1024 * 1024; // 10 MiB ceiling vs 2 GiB int.MaxValue

        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(responseBody)
            });
        using var client = new HttpClient(handler);

        // Act
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { MaxBufferLength = int.MaxValue });
        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;

        // Assert
        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(responseBody.Length, file.Length);
            Assert.Equal(responseBody, stream.FallbackCache.ToArray());
            Assert.Equal(responseBody.Length, stream.FallbackCache.Length);
            Assert.Equal(1, handler.CallCount);
            Assert.True(
                allocatedBytes < maxReasonableAllocationBytes,
                $"Expected incremental allocation well below 2 GiB, but process allocated {allocatedBytes} bytes.");
        }
    }

}
