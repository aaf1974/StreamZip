using System.Net;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;
using ZipStream.Tests.TestInfrastructure.Http;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamDisposeTests
{
    [Fact(DisplayName = "DisposeAsync cancels an active ReadAsync promptly")]
    [Trait(TestTraits.Category, TestTraits.TimingSensitive)]
    public async Task DisposeAsync_CancelsActiveRead()
    {
        // Arrange
        var enteredHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        using var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
                return CreatePartialResponse(8, 9, 10, [8, 9]);

            enteredHandler.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            throw new InvalidOperationException("The cancellation token should cancel the pending response.");
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 128, ReadTimeout = TimeSpan.FromSeconds(30) });

        // Act
        var readTask = stream.ReadAsync(new byte[4]).AsTask();
        await enteredHandler.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await stream.DisposeAsync();

        // Assert
        // The handler sleeps for 10s; completing well under 2s proves DisposeAsync canceled it promptly
        // while giving the CI thread pool plenty of headroom.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await readTask.WaitAsync(TimeSpan.FromMilliseconds(500)));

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
        using var response = await client.GetAsync(TestFiles.FileUri);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact(DisplayName = "Dispose clears caches and marks stream disposed")]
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
            TestFiles.FileUri,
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
}
