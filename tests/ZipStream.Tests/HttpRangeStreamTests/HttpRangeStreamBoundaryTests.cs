using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamBoundaryTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "ReadAsync preserves remote file metadata and stops at EOF for a buffered fallback")]
    public async Task ReadAsync_UsesKnownLength_AndStopsAtEofForFallback()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([10, 20, 30])
            }));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { MaxBufferLength = 16 });

        await using (stream)
        {
            Assert.Equal(3, file.Length);
            Assert.Throws<NotSupportedException>(() => _ = stream.Length);
            Assert.Throws<NotSupportedException>(() => _ = stream.Position);

            var buffer = new byte[8];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(3, read);
            Assert.Equal(new byte[] { 10, 20, 30 }, buffer[..3]);
            Assert.Throws<NotSupportedException>(() => _ = stream.Position);
            Assert.Equal(0, await stream.ReadAsync(buffer));
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "Length and Position throw NotSupportedException when the remote length is unknown")]
    public async Task LengthAndPosition_ThrowNotSupportedException_WhenLengthIsUnknown()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 128 });

        await using (stream)
        {
            Assert.Null(file.Length);
            Assert.Throws<NotSupportedException>(() => _ = stream.Length);
            Assert.Throws<NotSupportedException>(() => _ = stream.Position);
        }
    }

    [Fact(DisplayName = "ReadAsync reads the prefix before consuming the initial suffix cache")]
    public async Task ReadAsync_ReadsPrefixBeforeInitialSuffixCache()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(4, 5, 6, [5, 6])
                : CreatePartialResponse(0, 3, 6, [1, 2, 3, 4])));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 128 });

        await using (stream)
        {
            var buffer = new byte[6];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(6, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, buffer);
            Assert.Throws<NotSupportedException>(() => _ = stream.Position);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync returns zero for an empty destination without sending another request")]
    public async Task ReadAsync_ReturnsZeroForEmptyDestination_WithoutRequest()
    {
        var requestCount = 0;

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var currentRequest = Interlocked.Increment(ref requestCount);

            return Task.FromResult(currentRequest switch
            {
                // Initial suffix request: bytes 8-9.
                1 => CreatePartialResponse(8, 9, 10, [8, 9]),

                // Sequential read from position 0: bytes 0-1.
                2 => CreatePartialResponse(0, 1, 10, [0, 1]),

                _ => throw new InvalidOperationException(
                    $"Unexpected HTTP request number: {currentRequest}.")
            });
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 128 });

        await using (stream)
        {
            Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty));
            Assert.Equal(1, handler.CallCount);

            // An empty destination must not advance the internal sequential position.
            var buffer = new byte[2];
            Assert.Equal(2, await stream.ReadAsync(buffer));
            Assert.Equal(new byte[] { 0, 1 }, buffer);
            Assert.Equal(2, handler.CallCount);

            Assert.Throws<NotSupportedException>(() => _ = stream.Position);
        }
    }

    [Fact(DisplayName = "ReadAsync stops retrying after MaxRetries is exhausted")]
    public async Task ReadAsync_StopsAfterMaxRetries_WhenServerKeepsReturning5xx()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 128, MaxRetries = 1 });

        await using (stream)
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(
                () => stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
            Assert.Equal(3, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync does not retry a 5xx response when MaxRetries is zero")]
    public async Task ReadAsync_DoesNotRetry_WhenMaxRetriesIsZero()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : new HttpResponseMessage(HttpStatusCode.BadGateway)));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 128, MaxRetries = 0 });

        await using (stream)
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(
                () => stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "CreateAsync rejects a non-positive TailSize before making an HTTP request")]
    public async Task CreateAsync_RejectsNonPositiveTailSize()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { TailSize = 0 }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync rejects a non-positive ReadTimeout before making an HTTP request")]
    public async Task CreateAsync_RejectsNonPositiveReadTimeout()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { ReadTimeout = TimeSpan.Zero }));

        Assert.Equal(0, handler.CallCount);
    }


    [Fact(DisplayName = "CreateAsync rejects a ReadTimeout above the CancellationTokenSource maximum before HTTP")]
    public async Task CreateAsync_RejectsReadTimeoutAboveCancellationTokenSourceMaximum()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { ReadTimeout = TimeSpan.FromDays(60) }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync rejects a negative MaxRetries before making an HTTP request")]
    public async Task CreateAsync_RejectsNegativeMaxRetries()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { MaxRetries = -1 }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync rejects a non-positive MaxBufferLength before making an HTTP request")]
    public async Task CreateAsync_RejectsNonPositiveMaxBufferLength()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { MaxBufferLength = 0 }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync rejects MaxBufferLength greater than Int32.MaxValue before making an HTTP request")]
    public async Task CreateAsync_RejectsMaxBufferLengthExceedingIntMaxValue()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { MaxBufferLength = (long)int.MaxValue + 1 }));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync stops retrying after MaxRetries is exhausted")]
    public async Task CreateAsync_StopsAfterMaxRetries_WhenServerKeepsReturning5xx()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { TailSize = 128, MaxRetries = 1 }));

        Assert.Equal(2, handler.CallCount);
    }

    [Fact(DisplayName = "Dispose is idempotent and updates stream capabilities")]
    public async Task Dispose_IsIdempotent_AndUpdatesCapabilities()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            }));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { MaxBufferLength = 16 });

        stream.Dispose();
        stream.Dispose();

        Assert.False(stream.CanRead);
        Assert.False(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.True(stream.InitialRangeCache.IsEmpty);
        Assert.True(stream.FallbackCache.IsEmpty);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await stream.ReadAsync(new byte[1]));
    }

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
            new ContentRangeHeaderValue(from, to, totalLength);
        return response;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, int, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return send(request, CallCount);
        }
    }
}
