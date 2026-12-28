using System.Net;
using ZipStream.Testing;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class StubZipServerIntegrationTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];


    [Fact(DisplayName = "CreateAsync preserves an initial suffix when CORS hides Content-Range")]
    public async Task CreateAsync_AcceptsInitial206WithoutContentRange_AndReadAsyncStartsAtZero()
    {
        using var server = new StubZipServer(FileBytes)
        {
            ExposeContentRange = false
        };
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal(-1, stream.InitialRangeStart);
            Assert.Equal(FileBytes[^4..], stream.InitialRangeCache.ToArray());
            Assert.NotNull(file.ETag);

            // Later ordinary Range responses still expose Content-Range as required by the contract.
            server.ExposeContentRange = true;
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
        }
    }

    [Fact(DisplayName = "Full CORS mode: initial 206 without Content-Range and subsequent 206 without Content-Range retries on truncation")]
    public async Task CreateAsync_AndReadAsync_FullCorsMode_RetriesOnTruncation()
    {
        using var server = new StubZipServer(FileBytes)
        {
            ExposeContentRange = false
        };
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            Assert.Equal(-1, stream.InitialRangeStart);
            Assert.Equal(FileBytes[^4..], stream.InitialRangeCache.ToArray());

            server.SimulateRangeResponseTruncation(bytesToServe: 2);
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("bytes=2-3", server.HeaderLog[2].Range);
            Assert.Equal(3, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync detects an ETag change and sends the original ETag in If-Range")]
    public async Task ReadAsync_ThrowsWhenStubServerChangesETag_AndSendsOriginalIfRange()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var originalETag = file.ETag;
            Assert.Equal("\"stub-v1\"", originalETag);

            server.SimulateETagChange();

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(originalETag, server.HeaderLog[1].IfRange);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
        }
    }

    [Fact(DisplayName = "ReadAsync detects a file change from a mid-session 200 response before returning data")]
    public async Task ReadAsync_ThrowsWhenStubServerChangesFile_WithoutReturningOldData()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var originalETag = file.ETag;
            server.SimulateFileChange();

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(originalETag, server.HeaderLog[1].IfRange);
            // Exact byte count depends on the request sequence; at least one full file body was served.
            Assert.True(server.BytesServed >= FileBytes.Length);
        }
    }

    [Fact(DisplayName = "ReadAsync detects a Range response body that ends before Content-Range declares")]
    public async Task ReadAsync_ThrowsIOException_WhenRangeResponseBodyIsTruncated()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 2);

            var destination = Enumerable.Repeat((byte)0xCC, 4).ToArray();
            await Assert.ThrowsAsync<IOException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { FileBytes[0], FileBytes[1], 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            Assert.Equal(6, server.BytesServed); // Initial suffix (4) plus truncated Range body (2).
        }
    }

    [Fact(DisplayName = "ReadAsync converts a stalled Range request into TimeoutException")]
    public async Task ReadAsync_ThrowsTimeoutException_WhenRangeRequestExceedsReadTimeout()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                ReadTimeout = TimeSpan.FromMilliseconds(300),
                MaxRetries = 0
            });

        await using (stream)
        {
            server.SimulateNextRequestDelay(TimeSpan.FromSeconds(1));

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync propagates an HTTP 500 response")]
    public async Task ReadAsync_ThrowsHttpRequestException_WhenServerReturns500()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.ReturnStatusCodeOnNextRequest(HttpStatusCode.InternalServerError);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync treats a shorter Content-Range as EOF")]
    public async Task ReadAsync_ShortContentRange_ReturnsAvailableBytesAndThenEof()
    {
        using var handler = new ShortContentRangeHandler(FileBytes);
        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            var destination = new byte[4];

            var read = await stream.ReadAsync(destination);
            var nextRead = await stream.ReadAsync(new byte[4]);

            Assert.Equal(2, read);
            Assert.Equal(FileBytes[..2], destination[..2]);
            Assert.Equal(0, nextRead);
            Assert.Equal(2, handler.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync accepts a complete 206 response without Content-Range")]
    public async Task ReadAsync_Succeeds_WhenContentRangeIsMissing()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            server.ExposeContentRange = false;

            var destination = new byte[4];
            var read = await stream.ReadAsync(destination);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], destination);
            Assert.Equal(2, server.Requests);
        }
    }

    private sealed class ShortContentRangeHandler(byte[] fileBytes) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;

            var expectedRange = Requests == 1 ? "bytes=-4" : "bytes=0-3";
            Assert.Equal(expectedRange, request.Headers.Range?.ToString());

            var (from, to, body) = Requests switch
            {
                1 => (12L, 15L, fileBytes[12..16]), // Initial suffix cache.
                2 => (0L, 1L, fileBytes[0..2]),     // Shorter-than-requested Range, valid EOF.
                _ => throw new InvalidOperationException("Unexpected additional HTTP request.")
            };

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(body)
            };
            response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse("\"stub-v1\"");
            response.Content.Headers.ContentRange =
                new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, fileBytes.LongLength);

            return Task.FromResult(response);
        }
    }
}
