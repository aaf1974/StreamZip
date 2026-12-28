using System.Net;
using ZipStream.Testing;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class StubZipServerIntegrationTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];

    [Fact(DisplayName = "ReadAsync detects an ETag change and sends the original ETag in If-Range")]
    public async Task ReadAsync_ThrowsWhenStubServerChangesETag_AndSendsOriginalIfRange()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var originalETag = file.ETag;
            Assert.Equal("\"stub-v1\"", originalETag);

            server.SimulateETagChange();

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(originalETag, server.HeaderLog[1].IfRange);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
        }
    }

    [Fact(DisplayName = "ReadAsync detects a file change from a mid-session 200 response before returning data")]
    public async Task ReadAsync_ThrowsWhenStubServerChangesFile_WithoutReturningOldData()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var originalETag = file.ETag;
            server.SimulateFileChange();

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(originalETag, server.HeaderLog[1].IfRange);
            // Exact byte count depends on the request sequence; at least one full file body was served.
            Assert.True(server.BytesServed >= FileBytes.Length);
        }
    }

    [Fact(DisplayName = "ReadAsync detects a Range response body that ends before Content-Range declares")]
    public async Task ReadAsync_ThrowsIOException_WhenRangeResponseBodyIsTruncated()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 2);

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<IOException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { FileBytes[0], FileBytes[1], 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(6, server.BytesServed); // Initial suffix (4) plus truncated Range body (2).
        }
    }

    [Fact(DisplayName = "ReadAsync converts a stalled Range request into TimeoutException")]
    public async Task ReadAsync_ThrowsTimeoutException_WhenRangeRequestExceedsReadTimeout()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = TimeSpan.FromMilliseconds(300),
                MaxRetries = 0
            });

        await using (stream)
        {
            server.SimulateNextRequestDelay(TimeSpan.FromSeconds(1));

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync propagates an HTTP 500 response")]
    public async Task ReadAsync_ThrowsHttpRequestException_WhenServerReturns500()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.ReturnStatusCodeOnNextRequest(HttpStatusCode.InternalServerError);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync rejects a 206 response without Content-Range")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenContentRangeIsMissing()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.ExposeContentRange = false;

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
        }
    }
}
