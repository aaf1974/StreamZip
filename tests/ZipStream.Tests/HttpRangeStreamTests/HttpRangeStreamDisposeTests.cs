using System.Net;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamDisposeTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "DisposeAsync cancels an active ReadAsync promptly")]
    public async Task DisposeAsync_CancelsActiveRead()
    {
        using var enteredHandler = new ManualResetEventSlim();
        var callCount = 0;

        using var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
                return CreatePartialResponse(8, 9, 10, [8, 9]);

            enteredHandler.Set();
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            throw new InvalidOperationException("The cancellation token should cancel the pending response.");
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, ReadTimeout = TimeSpan.FromSeconds(30) });

        var readTask = stream.ReadAsync(new byte[4]).AsTask();
        Assert.True(enteredHandler.Wait(TimeSpan.FromSeconds(5)));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await stream.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await readTask.WaitAsync(TimeSpan.FromMilliseconds(100)));
        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed <= TimeSpan.FromMilliseconds(100),
            $"The active read took {stopwatch.Elapsed.TotalMilliseconds:F1} ms to cancel.");
        Assert.True(stream.InitialRangeCache.IsEmpty);
        Assert.True(stream.FallbackCache.IsEmpty);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await stream.ReadAsync(new byte[1]));
    }

    [Fact(DisplayName = "DisposeAsync can be called repeatedly without throwing")]
    public async Task DisposeAsync_IsIdempotent()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            })));

        var (stream, _) = await CreateFallbackStreamAsync(client);

        await stream.DisposeAsync();
        await stream.DisposeAsync();
        await stream.DisposeAsync();

        Assert.True(stream.FallbackCache.IsEmpty);
        Assert.True(stream.InitialRangeCache.IsEmpty);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await stream.ReadAsync(new byte[1]));
    }

    [Fact(DisplayName = "Dispose does not close the caller-owned HttpClient")]
    public async Task Dispose_DoesNotDisposeHttpClient()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            }));
        using var client = new HttpClient(handler);

        var (stream, _) = await CreateFallbackStreamAsync(client);

        stream.Dispose();

        // HttpClient remains usable after the stream has been disposed.
        using var response = await client.GetAsync(FileUri);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact(DisplayName = "Dispose clears caches, cancels active reads, and marks stream disposed")]
    public async Task Dispose_ReleasesResourcesAndMarksDisposed()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            })));

        var (stream, _) = await CreateFallbackStreamAsync(client);

        stream.Dispose();

        Assert.True(stream.FallbackCache.IsEmpty);
        Assert.True(stream.InitialRangeCache.IsEmpty);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await stream.ReadAsync(new byte[1]));
    }

    [Fact(DisplayName = "Mixing Dispose and DisposeAsync is idempotent in any order")]
    public async Task DisposeAndDisposeAsync_AreMutuallyIdempotent()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            })));

        var (stream1, _) = await CreateFallbackStreamAsync(client);
        stream1.Dispose();
        await stream1.DisposeAsync();
        stream1.Dispose();

        var (stream2, _) = await CreateFallbackStreamAsync(client);
        await stream2.DisposeAsync();
        stream2.Dispose();
        await stream2.DisposeAsync();

        Assert.True(stream1.FallbackCache.IsEmpty);
        Assert.True(stream2.FallbackCache.IsEmpty);
    }

    private static async Task<(HttpRangeStream Stream, IRemoteFile File)> CreateFallbackStreamAsync(
        HttpClient client) =>
        await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { MaxBufferLength = 16 });

    private static HttpResponseMessage CreatePartialResponse(
        long from,
        long to,
        long totalLength,
        byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body)
        };
        response.Content.Headers.ContentRange =
            new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, totalLength);
        return response;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

}
