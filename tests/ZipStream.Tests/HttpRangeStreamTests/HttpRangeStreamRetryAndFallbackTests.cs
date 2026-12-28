using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamRetryAndFallbackTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "CreateAsync reports an empty file for an initial 416 with Content-Range bytes */0")]
    public async Task CreateAsync_ReportsEmptyFile_WhenInitial416HasZeroLength()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0);
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions { TailSize = 128 }));

        Assert.Contains("Empty file", exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync reports unsupported suffix ranges when an initial 416 has no Content-Range")]
    public async Task CreateAsync_ReportsUnsupportedSuffixRange_WhenInitial416HasNoContentRange()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)));

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions { TailSize = 128 }));

        Assert.Contains("does not support", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync reports the file size when an initial suffix range is not satisfiable")]
    public async Task CreateAsync_ReportsFileSize_WhenInitial416HasNonZeroLength()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(42);
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions { TailSize = 128 }));

        Assert.Contains("42", exception.Message);
        Assert.Contains("not satisfiable", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync rejects a fallback response whose declared Content-Length exceeds MaxBufferLength")]
    public async Task CreateAsync_RejectsFallback_WhenDeclaredLengthExceedsLimit()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3, 4])
            }));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { MaxBufferLength = 3 }));

        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync stops streaming fallback when the body exceeds MaxBufferLength without Content-Length")]
    public async Task CreateAsync_StopsStreamingFallback_WhenUnknownLengthExceedsLimit()
    {
        var body = new ChunkedReadStream([1, 2, 3, 4, 5, 6], chunkSize: 2);
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(body)
            }));

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { MaxBufferLength = 3 }));

        Assert.Null(handler.LastResponseContentLength);
        Assert.True(body.BytesRead <= 4);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "ReadAsync retries a stalled Range request after ReadTimeout")]
    public async Task ReadAsync_RetriesAfterReadTimeout_WhenFirstRangeRequestStalls()
    {
        var handler = new StubHttpMessageHandler(async (request, callNumber, cancellationToken) =>
        {
            if (callNumber == 1)
                return CreatePartialResponse(8, 9, 10, [8, 9]);

            if (callNumber == 2)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(
            client,
            new RemoteZipOptions
            {
                TailSize = 128,
                ReadTimeout = TimeSpan.FromMilliseconds(300),
                MaxRetries = 1
            });

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
            Assert.Equal(3, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync propagates external cancellation without retrying")]
    public async Task ReadAsync_PropagatesExternalCancellation_WithoutRetry()
    {
        var handler = new StubHttpMessageHandler(async (_, callNumber, cancellationToken) =>
        {
            if (callNumber == 1)
                return CreatePartialResponse(8, 9, 10, [8, 9]);

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The delay should end only by cancellation.");
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(
            client,
            new RemoteZipOptions
            {
                TailSize = 128,
                ReadTimeout = TimeSpan.FromSeconds(5),
                MaxRetries = 3
            });

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            var readTask = stream.ReadAsync(new byte[4], cancellation.Token).AsTask();
            await Task.Delay(50);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync retries a 5xx response and returns data when the next response is 206")]
    public async Task ReadAsync_Retries5xx_ThenReturnsData()
    {
        var handler = new StubHttpMessageHandler((_, callNumber, _) =>
        {
            if (callNumber == 1)
                return Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9]));

            if (callNumber == 2)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));

            return Task.FromResult(CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]));
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(
            client,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 1 });

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
            Assert.Equal(3, handler.CallCount);
        }
    }

    [Fact(DisplayName = "CreateAsync retries an initial 5xx response before accepting a 206 response")]
    public async Task CreateAsync_Retries5xx_ThenInitializesStream()
    {
        var handler = new StubHttpMessageHandler((_, callNumber, _) =>
            Task.FromResult(callNumber == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 1 });

        await using (stream)
        {
            Assert.False(file.DownloadedWholeFile);
            Assert.Equal(2, handler.CallCount);
        }
    }

    private static Task<(HttpRangeStream Stream, IRemoteFile File)> CreateInitializedStreamAsync(
        HttpClient client,
        RemoteZipOptions options) =>
        HttpRangeStream.CreateAsync(client, FileUri, options);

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

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> _send;

        public StubHttpMessageHandler(
            Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> send) =>
            _send = send;

        public int CallCount { get; private set; }
        public long? LastResponseContentLength { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            var response = await _send(request, CallCount, cancellationToken);
            LastResponseContentLength = response.Content.Headers.ContentLength;
            return response;
        }
    }

    private sealed class ChunkedReadStream(byte[] content, int chunkSize) : Stream
    {
        private int _position;

        public int BytesRead => _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(Math.Min(buffer.Length, chunkSize), content.Length - _position);
            if (count == 0)
                return ValueTask.FromResult(0);

            content.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
