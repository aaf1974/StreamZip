using System.Diagnostics;
using System.Net;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;
using ZipStream.Tests.TestInfrastructure.Http;

namespace ZipStream.Tests.HttpRangeStreamTests.Retry;

[Trait(TestTraits.Category, TestTraits.Slow)]
public sealed class HttpRangeStreamRetryTests
{
    [Fact(DisplayName = "ReadAsync retries after a connection drop and completes the requested range")]
    public async Task ReadAsync_ConnectionDrop_RetriesAndSucceeds()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var handler = new FailNextRequestHandler(server);
        using var client = new HttpClient(handler);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 1);

        await using (stream)
        {
            handler.FailNext();
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync retries after an internal per-attempt timeout")]
    public async Task ReadAsync_InternalTimeout_RetriesAndSucceeds()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(
            client,
            readTimeout: TimeSpan.FromMilliseconds(150),
            maxRetries: 1);

        await using (stream)
        {
            server.SimulateRequestDelay(TimeSpan.FromMilliseconds(600), requestCount: 1);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal(3, server.Requests); // Initial suffix request, timed-out attempt, retry.
        }
    }

    [Fact(DisplayName = "ReadAsync does not retry after external cancellation")]
    public async Task ReadAsync_ExternalCancellation_NoRetry_ThrowsOperationCanceled()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(
            client,
            readTimeout: TimeSpan.FromSeconds(5),
            maxRetries: 3);

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            server.SimulateRequestDelay(TimeSpan.FromSeconds(10), requestCount: 1);
            var readTask = stream.ReadAsync(new byte[4], cancellation.Token).AsTask();

            await Task.Delay(100);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
            Assert.Equal(2, server.Requests); // Initial request plus one canceled attempt.
        }
    }

    [Fact(DisplayName = "ReadAsync preserves the actual status code after exhausting retries")]
    public async Task ReadAsync_ExceedsMaxRetries_ThrowsHttpRequestException_WithActualStatusCode()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 3);

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(HttpStatusCode.BadGateway, requestCount: 4);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
                stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
            Assert.Equal(5, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync retries retryable 5xx responses and then succeeds")]
    public async Task ReadAsync_5xx_RetriesAndSucceeds()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 2);

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(HttpStatusCode.ServiceUnavailable, requestCount: 2);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal(4, server.Requests);
        }
    }

    [Theory(DisplayName = "ReadAsync retries each supported transient 5xx status")]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task ReadAsync_EachRetryable5xx_RetriesAndSucceeds(HttpStatusCode statusCode)
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 1);

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(statusCode, requestCount: 1);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal(3, server.Requests); // Initial suffix, failed Range attempt, successful retry.
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=0-3", server.HeaderLog[2].Range);
        }
    }

    [Theory(DisplayName = "ReadAsync does not retry non-retryable 5xx statuses")]
    [InlineData(HttpStatusCode.NotImplemented)]
    [InlineData(HttpStatusCode.HttpVersionNotSupported)]
    public async Task ReadAsync_NonRetryable5xx_DoesNotRetry(HttpStatusCode statusCode)
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 3);

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(statusCode, requestCount: 1);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
                stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(statusCode, exception.StatusCode);
            Assert.Equal(2, server.Requests); // Initial suffix plus one failed Range attempt.
        }
    }

    [Fact(DisplayName = "ReadAsync throws the final 5xx status after MaxRetries")]
    public async Task ReadAsync_5xx_AfterMaxRetries_ThrowsWithActualStatusCode()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 3);

        await using (stream)
        {
            server.ReturnStatusCodeForNextRequests(HttpStatusCode.GatewayTimeout, requestCount: 4);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
                stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(HttpStatusCode.GatewayTimeout, exception.StatusCode);
            Assert.Equal(5, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync retries from the first unread byte")]
    public async Task ReadAsync_RetryRangeHeader_IsCorrect()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 1);

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 3);
            var destination = new byte[8];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(8, read);
            Assert.Equal(TestFiles.FileBytes[..8], destination);
            Assert.Equal("bytes=0-7", server.HeaderLog[1].Range);
            Assert.Equal("bytes=3-7", server.HeaderLog[2].Range);
        }
    }

    [Fact(DisplayName = "ReadAsync observes the 200 ms, 500 ms and 1 s retry delays")]
    [Trait(TestTraits.Category, TestTraits.Slow)]
    [Trait(TestTraits.Category, TestTraits.TimingSensitive)]
    public async Task ReadAsync_ExponentialDelay_IsRespected()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var handler = new RequestTimingHandler(server);
        using var client = new HttpClient(handler);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 3);

        await using (stream)
        {
            handler.ClearTimestamps();
            server.ReturnStatusCodeForNextRequests(HttpStatusCode.ServiceUnavailable, requestCount: 3);

            var read = await stream.ReadAsync(new byte[4]);

            Assert.Equal(4, read);
            var timestamps = handler.GetTimestamps();
            Assert.Equal(4, timestamps.Count);

            (TimeSpan Expected, TimeSpan Tolerance)[] delayExpectations =
            [
            (TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(150)),
            (TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(150)),
            (TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200))
                ];

            for (var i = 0; i < delayExpectations.Length; i++)
            {
                var (expected, tolerance) = delayExpectations[i];
                var actualDelay = Stopwatch.GetElapsedTime(timestamps[i], timestamps[i + 1]);
                Assert.InRange(
                    actualDelay,
                    expected - tolerance,
                    expected + tolerance);
            }

            Assert.Equal(5, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync retries when a 206 response body is shorter than its Content-Range")]
    public async Task ReadAsync_ShortResponseBody_TriggersRetry()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 1);

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 2);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=2-3", server.HeaderLog[2].Range);
        }
    }

    [Fact(DisplayName = "ReadAsync retries a truncated response when Content-Range is hidden by CORS")]
    public async Task ReadAsync_MissingContentRange_ShortBody_RetriesAndSucceeds()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, maxRetries: 1);

        await using (stream)
        {
            server.ExposeContentRange = false;
            server.SimulateRangeResponseTruncation(bytesToServe: 2);
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], destination);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=2-3", server.HeaderLog[2].Range);
        }
    }

    private static Task<(HttpRangeStream Stream, IRemoteFile File)> CreateStreamAsync(
        HttpClient client,
        int maxRetries,
        TimeSpan? readTimeout = null) =>
        HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = readTimeout ?? TimeSpan.FromSeconds(5),
                MaxRetries = maxRetries
            });
}
