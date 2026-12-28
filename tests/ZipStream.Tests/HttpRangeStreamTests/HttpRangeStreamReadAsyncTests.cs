using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamReadAsyncTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "ReadAsync returns bytes from a 206 Partial Content response")]
    public async Task ReadAsync_ReturnsDataFrom206Response()
    {
        var requests = new List<string>();
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            requests.Add(request.Headers.Range?.ToString() ?? string.Empty);
            return Task.FromResult(requests.Count == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]));
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
            Assert.Equal("bytes=0-3", requests[1]);
        }
    }

    [Fact(DisplayName = "ReadAsync retries an interrupted response from the first unread byte")]
    public async Task ReadAsync_RetriesFromPositionPlusAlreadyRead_WhenResponseIsInterrupted()
    {
        var requests = new List<string>();
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            requests.Add(request.Headers.Range?.ToString() ?? string.Empty);
            return Task.FromResult(requests.Count switch
            {
                1 => CreatePartialResponse(8, 9, 10, [8, 9]),
                2 => CreatePartialResponse(0, 3, 10, new InterruptedReadStream([1, 2])),
                _ => CreatePartialResponse(2, 3, 10, [3, 4])
            });
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
            Assert.Equal(
                new[] { "bytes=-128000", "bytes=0-3", "bytes=2-3" },
                requests);
        }
    }

    [Fact(DisplayName = "ReadAsync throws RemoteFileChangedException when a mid-session request returns 200 OK")]
    public async Task ReadAsync_ThrowsRemoteFileChangedException_WhenServerReturns200MidSession()
    {
        var handler = new StubHttpMessageHandler((request, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3, 4])
                }));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(new byte[4]));
        }
    }

    [Fact(DisplayName = "ReadAsync returns zero when a mid-session Range request receives 416")]
    public async Task ReadAsync_ReturnsZeroAtEndOfFile_WhenServerReturns416()
    {
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            if (callNumber == 1)
                return Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9]));

            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(10);
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var read = await stream.ReadAsync(new byte[4]);

            Assert.Equal(0, read);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync reads bytes from the in-memory fallback buffer")]
    public async Task ReadAsync_ReadsFromFallbackBuffer_WhenInitialRequestReturns200()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([10, 20, 30])
            }));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { MaxBufferLength = 16 });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);

            var buffer = new byte[5];
            var firstRead = await stream.ReadAsync(buffer);
            var secondRead = await stream.ReadAsync(buffer);

            Assert.Equal(3, firstRead);
            Assert.Equal(new byte[] { 10, 20, 30 }, buffer[..3]);
            Assert.Equal(0, secondRead);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync throws RemoteFileChangedException when the response ETag differs")]
    public async Task ReadAsync_ThrowsRemoteFileChangedException_WhenETagChanges()
    {
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            if (callNumber == 1)
            {
                var initial = CreatePartialResponse(8, 9, 10, [8, 9]);
                initial.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return Task.FromResult(initial);
            }

            var changed = CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);
            changed.Headers.ETag = new EntityTagHeaderValue("\"v2\"");
            return Task.FromResult(changed);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(new byte[4]));
        }
    }

    [Fact(DisplayName = "ReadAsync throws RemoteFileChangedException when Last-Modified changes")]
    public async Task ReadAsync_ThrowsOnLastModifiedChange()
    {
        var date1 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var date2 = date1.AddSeconds(1);
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            var response = callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);

            response.Content.Headers.LastModified = callNumber == 1 ? date1 : date2;
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(new byte[4]));
        }
    }

    [Fact(DisplayName = "ReadAsync works when ETag and Last-Modified are absent")]
    public async Task ReadAsync_WorksWithoutETagAndLastModified()
    {
        var ifRangeHeaders = new List<string?>();
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            ifRangeHeaders.Add(request.Headers.IfRange?.ToString());
            return Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]));
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
            Assert.Equal(2, ifRangeHeaders.Count);
            Assert.All(ifRangeHeaders, header => Assert.Null(header));
        }
    }

    [Fact(DisplayName = "ReadAsync sends If-Range with Last-Modified when ETag is absent")]
    public async Task ReadAsync_SendsIfRangeWithLastModified()
    {
        var lastModified = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        string? ifRangeHeader = null;
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            if (callNumber == 2)
                ifRangeHeader = request.Headers.IfRange?.ToString();

            var response = callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);
            response.Content.Headers.LastModified = lastModified;
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var read = await stream.ReadAsync(new byte[4]);

            Assert.Equal(4, read);
            Assert.Equal(
                new RangeConditionHeaderValue(lastModified).ToString(),
                ifRangeHeader);
        }
    }

    [Fact(DisplayName = "ReadAsync accepts equivalent Last-Modified values with different UTC offsets")]
    public async Task ReadAsync_AcceptsEquivalentLastModifiedValuesWithDifferentOffsets()
    {
        var date1 = new DateTimeOffset(2025, 1, 1, 2, 0, 0, TimeSpan.FromHours(2));
        var date2 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            var response = callNumber == 1
                    ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);

            response.Content.Headers.LastModified = callNumber == 1 ? date1 : date2;
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
        }
    }

    [Fact(DisplayName = "ReadAsync succeeds when Last-Modified is missing from a subsequent response")]
    public async Task ReadAsync_DoesNotThrow_WhenLastModifiedIsMissingInResponse()
    {
        var lastModified = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            var response = callNumber == 1
                    ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);

            if (callNumber == 1)
                response.Content.Headers.LastModified = lastModified;

            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
        }
    }

    private static async Task<(HttpRangeStream Stream, IRemoteFile File)> CreateInitializedStreamAsync(
        HttpClient client) =>
        await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128_000, MaxRetries = 2 });

    private static HttpResponseMessage CreatePartialResponse(
        long from,
        long to,
        long totalLength,
        byte[] body) =>
        CreatePartialResponse(from, to, totalLength, new MemoryStream(body, writable: false));

    private static HttpResponseMessage CreatePartialResponse(
        long from,
        long to,
        long totalLength,
        Stream body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new StreamContent(body)
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, totalLength);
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

    private sealed class InterruptedReadStream(byte[] firstChunk) : Stream
    {
        private int _readCount;
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => firstChunk.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_readCount++ == 0)
            {
                firstChunk.AsMemory().CopyTo(buffer);
                _position = firstChunk.Length;
                return ValueTask.FromResult(firstChunk.Length);
            }

            return ValueTask.FromException<int>(new IOException("Simulated connection interruption."));
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
