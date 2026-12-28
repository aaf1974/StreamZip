using System.Diagnostics;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamTimeoutTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];

    [Fact(DisplayName = "ReadAsync retries a stalled Range request after the per-attempt timeout")]
    public async Task ReadAsync_StalledRead_RetriesAfterTimeout()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, TimeSpan.FromMilliseconds(150), maxRetries: 2);

        await using (stream)
        {
            // The first attempt stalls before headers. The next response is truncated,
            // exercising the body-read retry path before the final complete response.
            server.SimulateRequestDelay(TimeSpan.FromMilliseconds(600), requestCount: 1);
            server.SimulateRangeResponseTruncation(bytesToServe: 2);

            var destination = new byte[4];
            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], destination);
            Assert.Equal(4, server.Requests); // Initial + timeout + truncated body + successful continuation.
        }
    }

    [Fact(DisplayName = "ReadAsync propagates user cancellation immediately without retry")]
    public async Task ReadAsync_UserCancellation_ThrowsImmediately_NoRetry()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, TimeSpan.FromSeconds(3), maxRetries: 3);

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            server.SimulateRequestDelay(TimeSpan.FromSeconds(5), requestCount: 1);
            var readTask = stream.ReadAsync(new byte[4], cancellation.Token).AsTask();

            await Task.Delay(100);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
            Assert.Equal(2, server.Requests); // No retry after the canceled request.
        }
    }

    [Fact(DisplayName = "ReadAsync completes a successful response before the timeout")]
    public async Task ReadAsync_SuccessfulRead_NotAffectedByTimeout()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, TimeSpan.FromSeconds(2), maxRetries: 2);

        await using (stream)
        {
            var destination = new byte[4];
            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], destination);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "Each retry receives a fresh full ReadTimeout")]
    public async Task ReadAsync_MultipleAttempts_EachHasFullTimeout()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var timeout = TimeSpan.FromMilliseconds(180);
        var (stream, _) = await CreateStreamAsync(client, timeout, maxRetries: 2);

        await using (stream)
        {
            server.SimulateRequestDelay(TimeSpan.FromMilliseconds(650), requestCount: 2);
            var stopwatch = Stopwatch.StartNew();

            var destination = new byte[4];
            var read = await stream.ReadAsync(destination);

            stopwatch.Stop();
            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], destination);
            Assert.Equal(4, server.Requests); // Initial request + two timed out attempts + success.

            // Two independent timeouts plus the 200 ms retry backoff between attempts.
            // A single timeout shared by the whole operation would complete substantially earlier.
            Assert.True(
                stopwatch.Elapsed >= timeout + timeout,
                $"Expected at least two full attempt timeouts; elapsed {stopwatch.Elapsed}.");
        }
    }

    [Fact(DisplayName = "An internal read timeout does not cancel the caller's token")]
    public async Task ReadAsync_TimeoutDoesNotCancelExternalToken()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await CreateStreamAsync(client, TimeSpan.FromMilliseconds(150), maxRetries: 1);

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            server.SimulateRequestDelay(TimeSpan.FromMilliseconds(600), requestCount: 1);

            var destination = new byte[4];
            var read = await stream.ReadAsync(destination, cancellation.Token);

            Assert.Equal(4, read);
            Assert.False(cancellation.IsCancellationRequested);
            Assert.Equal(3, server.Requests);
        }
    }

    private static Task<(HttpRangeStream Stream, IRemoteFile File)> CreateStreamAsync(
        HttpClient client,
        TimeSpan readTimeout,
        int maxRetries) =>
        HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = readTimeout,
                MaxRetries = maxRetries
            });
}
