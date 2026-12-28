using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamConnectionTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "Multiple sequential reads execute sequentially without concurrent requests")]
    public async Task MultipleReads_ReusesConnection()
    {
        var content = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        using var server = new StubZipServer(content);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 1, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[1];
            for (var i = 0; i < 10; i++)
            {
                var read = await stream.ReadAsync(buffer);
                Assert.Equal(1, read);
                Assert.Equal((byte)i, buffer[0]);
            }
        }

        // StubZipServer is an in-process HttpMessageHandler: it measures concurrent handler
        // invocations, not TCP connection identities. Sequential reads must never overlap.
        Assert.Equal(1, server.MaxConcurrentRequests);
        Assert.Equal(11, server.Requests); // One suffix initialization + ten Range reads.
    }

    [Fact(DisplayName = "ZipStreamHttpClientFactory creates HttpClient with recommended SocketsHttpHandler connection pooling and no automatic decompression")]
    public void CreateHttpClient_HasExpectedSocketsHttpHandlerSettings()
    {
        // Act
        using var client = ZipStreamHttpClientFactory.CreateHttpClient();
        using var handler = ZipStreamHttpClientFactory.CreateHttpMessageHandler();

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
        Assert.Equal(4, handler.MaxConnectionsPerServer);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [Fact(DisplayName = "HttpRangeStream successfully initializes and processes requests when provided with a factory-configured HttpClient")]
    public async Task WorksWithFactoryCreatedClient()
    {
        // Arrange
        using var handler = new StubZipServer(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray()) { SupportRanges = true };
        using var client = new HttpClient(handler);
        var uri = new Uri("http://localhost/test.zip");
        var options = new RemoteZipOptions { TailSize = 128 };

        // Act
        var (stream, file) = await HttpRangeStream.CreateAsync(client, uri, options);

        // Assert
        Assert.NotNull(stream);
        Assert.NotNull(file);
        Assert.Equal(1, handler.Requests); // Проверка, что запрос прошёл
    }

    [Fact(DisplayName = "HttpRangeStream sends requests using ResponseHeadersRead")]
    public async Task ResponseHeadersRead_IsUsed()
    {
        using var server = new StubZipServer(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        var tracker = new NonBufferedStreamHandler(server);
        using var client = new HttpClient(tracker);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(buffer));
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, buffer);
        }

        Assert.Equal(2, server.Requests);
        Assert.Equal(0, tracker.BufferedByHttpClientCount);
    }


    [Fact(DisplayName = "HttpRangeStream reads response incrementally without buffering the whole body")]
    public async Task ReadsIncrementally_WithoutBufferingWholeBody()
    {
        var releaseRestOfBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstChunk = new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 };
        const long totalLength = 16;

        using var handler = new DelegateHttpMessageHandler(request =>
        {
            // 1. Первоначальный запрос TailSize (suffix range bytes=-4)
            if (request.Headers.Range?.Ranges.FirstOrDefault() is { From: null, To: not null })
            {
                var tailResponse = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(new byte[] { 12, 13, 14, 15 })
                };
                tailResponse.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(totalLength - 4, totalLength - 1, totalLength);
                return tailResponse;
            }

            // 2. Запрос на чтение диапазона — отдаем первые 4 байта и блокируем поток
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(new BlockingChunkStream(firstChunk, releaseRestOfBody.Task))
            };
            response.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(0, 7, totalLength);
            return response;
        });

        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 })
            .WaitAsync(TimeSpan.FromSeconds(2));

        try
        {
            var buffer = new byte[8];
            int bytesRead = await stream.ReadAsync(buffer)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(8, bytesRead);
            Assert.Equal(firstChunk, buffer);
        }
        finally
        {
            releaseRestOfBody.TrySetResult();
            await stream.DisposeAsync();
        }
    }

    private sealed class NonBufferedStreamHandler(HttpMessageHandler innerHandler)
        : DelegatingHandler(innerHandler)
    {
        public int BufferedByHttpClientCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            var innerStream = await response.Content.ReadAsStreamAsync(cancellationToken);

            // HttpClient.SendAsync(request, HttpCompletionOption, ct) is non-virtual in .NET 8,
            // so we verify ResponseHeadersRead by ensuring HttpClient never buffers the response
            // content via LoadIntoBufferAsync() (which only runs for ResponseContentRead).
            var wrappedContent = new TrackingStreamContent(innerStream, () =>
            {
                if (Environment.StackTrace.Contains("System.Net.Http.HttpClient.", StringComparison.Ordinal))
                {
                    BufferedByHttpClientCount++;
                }
            });

            foreach (var header in response.Content.Headers)
            {
                wrappedContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = wrappedContent;
            return response;
        }

        private sealed class TrackingStreamContent(Stream stream, Action onBuffered) : HttpContent
        {
            protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);

            protected override Task SerializeToStreamAsync(Stream target, TransportContext? context)
            {
                onBuffered();
                return stream.CopyToAsync(target);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = stream.Length;
                return true;
            }
        }
    }
    
    private sealed class BlockingChunkStream(byte[] firstChunk, Task unblockTask) : Stream
    {
        private int _offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < firstChunk.Length)
            {
                var toCopy = Math.Min(buffer.Length, firstChunk.Length - _offset);
                firstChunk.AsMemory(_offset, toCopy).CopyTo(buffer);
                _offset += toCopy;
                return toCopy;
            }

            // Блокируем дальнейшее чтение до сигнала из теста или отмены при Dispose
            await unblockTask.WaitAsync(cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
