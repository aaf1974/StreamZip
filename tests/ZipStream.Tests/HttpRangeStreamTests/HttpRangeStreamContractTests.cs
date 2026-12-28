using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamContractTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "CreateAsync requests a suffix range even when the file is shorter than TailSize")]
    public async Task CreateAsync_RequestsSuffixRange_WhenFileIsShorterThanTailSize()
    {
        string? rangeHeader = null;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            rangeHeader = request.Headers.Range?.ToString();
            return Task.FromResult(CreatePartialResponse(0, 2, 3, [10, 20, 30]));
        });

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128 });

        await using (stream)
        {
            Assert.Equal("bytes=-128", rangeHeader);
            Assert.Null(file.Length);
            Assert.False(file.DownloadedWholeFile);

            var buffer = new byte[8];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(3, read);
            Assert.Equal(new byte[] { 10, 20, 30 }, buffer[..read]);
            Assert.Equal(0, await stream.ReadAsync(buffer));
        }
    }

    [Fact(DisplayName = "ReadAsync sends If-Range with the initial ETag and identity encoding on every request")]
    public async Task ReadAsync_SendsIfRangeAndIdentityEncoding_OnEveryRequest()
    {
        var requests = new List<(string? Range, string? IfRange, string[] Encodings)>();
        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            requests.Add((
                request.Headers.Range?.ToString(),
                request.Headers.IfRange?.EntityTag?.ToString(),
                request.Headers.AcceptEncoding.Select(value => value.Value).ToArray()));

            var response = callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);

            if (callNumber == 1 || callNumber == 2)
                response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");

            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var read = await stream.ReadAsync(new byte[4]);

            Assert.Equal(4, read);
            Assert.Equal(2, requests.Count);
            Assert.Equal("bytes=-128", requests[0].Range);
            Assert.Equal("bytes=0-3", requests[1].Range);
            Assert.Null(requests[0].IfRange);
            Assert.Equal("\"v1\"", requests[1].IfRange);
            Assert.All(requests, request => Assert.Contains("identity", request.Encodings));
        }
    }

    [Fact(DisplayName = "ReadAsync uses Last-Modified as If-Range when the initial response has no ETag")]
    public async Task ReadAsync_UsesLastModifiedAsIfRange_WhenETagIsMissing()
    {
        var lastModified = new DateTimeOffset(2025, 2, 3, 4, 5, 6, TimeSpan.Zero);
        DateTimeOffset? observedIfRange = null;

        var handler = new StubHttpMessageHandler((request, callNumber) =>
        {
            var response = callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 3, 10, [1, 2, 3, 4]);

            response.Content.Headers.LastModified = lastModified;

            if (callNumber > 1)
                observedIfRange = request.Headers.IfRange?.Date;

            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 0 });

        await using (stream)
        {
            var read = await stream.ReadAsync(new byte[4]);

            Assert.Equal(4, read);
            Assert.Equal(lastModified, observedIfRange);
        }
    }

    [Fact(DisplayName = "CreateAsync accepts a 206 response without Content-Range")]
    public async Task CreateAsync_AcceptsInitial206_WhenContentRangeIsMissing()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([1, 2, 3])
            }));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 2 });

        await using (stream)
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, stream.InitialRangeCache.ToArray());
            Assert.Equal(-1, stream.InitialRangeStart);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync rejects a 206 response whose Content-Range starts at the wrong offset")]
    public async Task ReadAsync_ThrowsInvalidDataException_WhenContentRangeStartsAtWrongOffset()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(1, 4, 10, [1, 2, 3, 4])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await stream.ReadAsync(new byte[4]));
        }
    }

    [Fact(DisplayName = "ReadAsync does not retry when the 206 Content-Range is invalid")]
    public async Task ReadAsync_DoesNotRetry_WhenContentRangeIsInvalid()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(1, 4, 10, [1, 2, 3, 4])));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 2 });

        await using (stream)
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await stream.ReadAsync(new byte[4]));

            // One suffix request during initialization and one invalid Range response.
            // The invalid protocol response must not be retried.
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadAsync returns the bytes from a short 206 range and then reports EOF")]
    public async Task ReadAsync_ReturnsShortRangeThenEof_WhenLengthIsUnknown()
    {
        var handler = new StubHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(0, 1, 10, [1, 2])));

        using var client = new HttpClient(handler);
        var (stream, file) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            Assert.Null(file.Length);

            var buffer = new byte[4];
            var firstRead = await stream.ReadAsync(buffer);
            var secondRead = await stream.ReadAsync(buffer);

            Assert.Equal(2, firstRead);
            Assert.Equal(new byte[] { 1, 2 }, buffer[..firstRead]);
            Assert.Equal(0, secondRead);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Fact(DisplayName = "HttpRangeStream does not support seeking or synchronous reads")]
    public async Task Stream_IsNonSeekable_AndRejectsSynchronousReadAndSeek()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            Assert.False(stream.CanSeek);
            Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => stream.Position = 0);
            Assert.Throws<NotSupportedException>(() => stream.Read(new byte[1], 0, 1));
        }
    }

    [Fact(DisplayName = "CreateAsync propagates HttpRequestException for a 404 response")]
    public async Task CreateAsync_ThrowsHttpRequestException_WhenServerReturns404()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                FileUri,
                new RemoteZipOptions { TailSize = 128, MaxRetries = 0 }));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    private static Task<(HttpRangeStream Stream, IRemoteFile File)> CreateInitializedStreamAsync(
        HttpClient client) =>
        HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 128, MaxRetries = 0 });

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
