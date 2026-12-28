using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamReadTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    [Fact]
    public async Task ReadAsync_WithExplicitRange_ReturnsExpectedBytes()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal(2, server.Requests); // Initial suffix request + one ordinary Range request.
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
            Assert.Equal("identity", server.HeaderLog[1].AcceptEncoding);
        }
    }

    [Fact]
    public async Task ReadAsync_AfterEof_ReturnsZero()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[FileBytes.Length];

            Assert.Equal(FileBytes.Length, await stream.ReadAsync(buffer));
            Assert.Equal(FileBytes, buffer);
            Assert.Equal(0, await stream.ReadAsync(buffer));
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync returns zero for an empty buffer without an HTTP request")]
    public async Task ReadAsync_EmptyBuffer_ReturnsZeroWithoutRequest()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var requestsBefore = server.Requests;

            var bytesRead = await stream.ReadAsync(Array.Empty<byte>(), 0, 0);

            Assert.Equal(0, bytesRead);
            Assert.Equal(requestsBefore, server.Requests);
        }
    }

    [Fact]
    public async Task ReadAsync_Cancellation_ThrowsOperationCanceled()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            server.SimulateNextRequestDelay(TimeSpan.FromSeconds(5));
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(100));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                _ = await stream.ReadAsync(new byte[4], cancellation.Token));

            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync in buffered fallback mode reads only available bytes when buffer exceeds file length")]
    public async Task ReadAsync_FallbackMode_TruncatesToAvailableBytes()
    {
        // A 200 response enters bounded fallback mode and establishes a known length.
        // The caller's larger buffer must receive only the bytes that exist in the file.
        using var server = new StubZipServer(FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal(FileBytes.Length, file.Length);
            var buffer = new byte[FileBytes.Length + 8];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(FileBytes.Length, read);
            Assert.Equal(FileBytes, buffer[..read]);
            Assert.Equal(1, server.Requests);
        }
    }
    
    [Fact]
    public async Task ReadAsync_WithKnownLength_FromExceedsLength_ReturnsZero()
    {
        using var server = new StubZipServer(FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal(FileBytes.Length, file.Length);
            var buffer = new byte[FileBytes.Length + 1];

            Assert.Equal(FileBytes.Length, await stream.ReadAsync(buffer));
            Assert.Equal(0, await stream.ReadAsync(buffer));
            Assert.Equal(1, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync in 206 range mode leaves Length as null and detects EOF via 416 response")]
    public async Task ReadAsync_WithoutContentLength_EofVia416()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            // Even though StubZipServer includes the total size in Content-Range on 206 responses,
            // HttpRangeStream intentionally leaves Length as null in Range mode and detects EOF via 416.
            Assert.Null(file.Length);
            server.ReturnStatusCodeOnNextRequest(HttpStatusCode.RequestedRangeNotSatisfiable);

            Assert.Equal(0, await stream.ReadAsync(new byte[4]));
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact]
    public async Task ReadAsync_WithoutContentLength_EofViaShort206()
    {
        var handler = new ScriptedHandler((request, requestNumber) =>
        {
            if (requestNumber == 1)
                return PartialResponse(12, 15, 16, [12, 13, 14, 15]);

            Assert.Equal("bytes=0-3", request.Headers.Range?.ToString());
            return PartialResponse(0, 1, 16, [0, 1]);
        });

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Null(file.Length);
            var buffer = new byte[4];

            Assert.Equal(2, await stream.ReadAsync(buffer));
            Assert.Equal(new byte[] { 0, 1 }, buffer[..2]);
            Assert.Equal(0, await stream.ReadAsync(buffer));
            Assert.Equal(2, handler.Requests);
        }
    }

    [Fact]
    public async Task ReadAsync_ContentRangeMismatch_ThrowsInvalidData()
    {
        var handler = new ScriptedHandler((_, requestNumber) => requestNumber == 1
            ? PartialResponse(12, 15, 16, [12, 13, 14, 15])
            : PartialResponse(1, 4, 16, [0, 1, 2, 3]));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                _ = await stream.ReadAsync(new byte[4]));
            Assert.Equal(2, handler.Requests);
        }
    }
    
    [Fact]
    public async Task ReadAsync_ContentRangeMissing_ReadsSuccessfully()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            // Keep Content-Range visible for the initial suffix response.
            // Hide it only for the subsequent ordinary 206 response.
            server.ExposeContentRange = false;

            var buffer = new byte[4];

            var bytesRead = await stream.ReadAsync(buffer);

            Assert.Equal(4, bytesRead);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "ReadAsync(Memory<byte>) reads data into sliced memory buffer")]
    public async Task ReadAsync_Memory_ReadsDataIntoBuffer()
    {
        var payload = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        using var server = new StubZipServer(payload);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var backingArray = new byte[6];
            Memory<byte> slice = backingArray.AsMemory(1, 4);

            int bytesRead = await stream.ReadAsync(slice);

            Assert.Equal(4, bytesRead);
            Assert.Equal(new byte[] { 0, 0, 1, 2, 3, 0 }, backingArray);
        }
    }

    [Fact(DisplayName = "ReadAsync(Memory<byte>) honors CancellationToken")]
    public async Task ReadAsync_Memory_HonorsCancellation()
    {
        var payload = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        using var server = new StubZipServer(payload);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => stream.ReadAsync(new byte[4].AsMemory(), cts.Token).AsTask());
        }
    }

    [Fact(DisplayName = "ReadAsync(Memory<byte>) throws ObjectDisposedException when disposed")]
    public async Task ReadAsync_Memory_ThrowsWhenDisposed()
    {
        var payload = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        using var server = new StubZipServer(payload);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await stream.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => stream.ReadAsync(new byte[4].AsMemory()).AsTask());
    }

    private static HttpResponseMessage PartialResponse(
        long from,
        long to,
        long totalLength,
        byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body)
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, totalLength);
        response.Headers.ETag = new EntityTagHeaderValue("\"test-v1\"");
        return response;
    }

    /// <summary>
    /// Synchronous scripted handler for deterministic request/response scenarios.
    /// Note: <see cref="CancellationToken"/> is only checked prior to invoking <paramref name="respond"/>;
    /// for mid-flight network cancellation tests, use <see cref="StubZipServer"/> instead.
    /// </summary>
    private sealed class ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            return Task.FromResult(respond(request, Requests));
        }
    }
}
