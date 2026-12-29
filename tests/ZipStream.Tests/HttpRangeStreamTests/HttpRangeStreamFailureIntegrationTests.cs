using System.Net;
using ZipStream.Testing;
using ZipStream.Tests.TestData;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamFailureIntegrationTests
{
    [Fact(DisplayName = "CreateAsync downloads the complete file when the server ignores the initial Range request")]
    public async Task CreateAsync_UsesFallback_WhenServerIgnoresInitialRange()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(TestFiles.FileBytes.Length, file.Length);

            var actual = new byte[TestFiles.FileBytes.Length];
            Assert.Equal(5, await stream.ReadAsync(actual.AsMemory(0, 5)));
            Assert.Equal(11, await stream.ReadAsync(actual.AsMemory(5)));
            Assert.Equal(TestFiles.FileBytes, actual);
            Assert.Equal(0, await stream.ReadAsync(new byte[1]));

            Assert.Equal(1, server.Requests);
            Assert.Equal(TestFiles.FileBytes.Length, server.BytesServed);
        }
    }

    [Fact(DisplayName = "ReadAsync retries a truncated Range response and returns the complete requested data")]
    public async Task ReadAsync_RetriesTruncatedRangeResponse_AndReturnsCompleteData()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 2);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal(3, server.Requests);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=2-3", server.HeaderLog[2].Range);
            Assert.Equal(8, server.BytesServed); // Initial suffix + truncated response + retry remainder.
        }
    }

    [Fact(DisplayName = "ReadAsync retries after a timed-out Range request and returns data")]
    public async Task ReadAsync_RetriesAfterTimeout_AndReturnsData()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = TimeSpan.FromMilliseconds(300),
                MaxRetries = 1
            });

        await using (stream)
        {
            server.SimulateNextRequestDelay(TimeSpan.FromSeconds(5));
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);

            // 1 initial suffix request + 1 timed-out attempt + 1 retry.
            Assert.Equal(3, server.Requests);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=0-3", server.HeaderLog[2].Range);
        }
    }

    [Fact(DisplayName = "ReadAsync throws TimeoutException after all Range request retries time out")]
    public async Task ReadAsync_ThrowsTimeoutException_WhenRetriesAreExhausted()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = TimeSpan.FromMilliseconds(300),
                MaxRetries = 1
            });

        await using (stream)
        {
            server.SimulateRequestDelay(TimeSpan.FromSeconds(1), requestCount: 2);
            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(3, server.Requests);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=0-3", server.HeaderLog[2].Range);
        }
    }

    [Fact(DisplayName = "CreateAsync throws InvalidDataException when Kestrel returns 416 for an empty file")]
    public async Task CreateAsync_ThrowsInvalidDataException_WhenInitialRangeReturns416()
    {
        await using var server = await KestrelZipServer.StartAsync([]);
        using var client = new HttpClient();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                server.Address,
                new RemoteZipOptions { TailSize = 4, MaxRetries = 2 }));

        Assert.Contains("Empty file", exception.Message);
        Assert.Equal(1, server.Requests);
    }

    [Fact(DisplayName = "ReadAsync treats a mid-session 416 as EOF and remembers EOF")]
    public async Task ReadAsync_ReturnsZeroAndRemembersEof_WhenServerReturns416MidSession()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            var firstBuffer = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(firstBuffer));
            Assert.Equal(TestFiles.FileBytes[..4], firstBuffer);

            server.ReturnStatusCodeOnNextRequest(HttpStatusCode.RequestedRangeNotSatisfiable);
            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();

            Assert.Equal(0, await stream.ReadAsync(destination));
            Assert.Equal(0, await stream.ReadAsync(new byte[4]));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(3, server.Requests);
            Assert.Equal("bytes=4-7", server.HeaderLog[2].Range);
            Assert.Equal(file.ETag, server.HeaderLog[2].IfRange);
        }
    }

    [Fact(DisplayName = "ReadAsync retries repeated HTTP 500 responses and preserves the final StatusCode")]
    public async Task ReadAsync_ThrowsHttpRequestExceptionWithStatusCode_WhenServerErrorsExhaustRetries()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(HttpStatusCode.InternalServerError, requestCount: 2);
            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();

            var exception = await Assert.ThrowsAsync<HttpRequestException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(3, server.Requests);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=0-3", server.HeaderLog[2].Range);
            Assert.Equal(file.ETag, server.HeaderLog[2].IfRange);
        }
    }
}
