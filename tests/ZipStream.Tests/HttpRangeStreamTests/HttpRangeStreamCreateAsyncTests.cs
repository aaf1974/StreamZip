using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamCreateAsyncTests
{
    [Fact(DisplayName = "CreateAsync returns stream and metadata when the server responds with 206 Partial Content")]
    public async Task CreateAsync_ReturnsStreamAndFile_WhenServerReturns206()
    {
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("bytes=-128000", request.Headers.Range?.ToString());
            Assert.Contains(request.Headers.AcceptEncoding,
                value => value.Value == "identity");

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([1, 2, 3])
            };
            response.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(7, 9, 10);
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/archive.zip"),
            new RemoteZipOptions { TailSize = 128_000 });

        Assert.NotNull(stream);
        Assert.NotNull(file);
        Assert.Null(file.Length);
        Assert.Equal("\"v1\"", file.ETag);
        Assert.False(file.DownloadedWholeFile);
        Assert.Equal(1, handler.CallCount);
    }


    [Fact(DisplayName = "CreateAsync accepts an initial 206 without Content-Range and preserves its unknown-offset tail cache")]
    public async Task CreateAsync_AcceptsInitial206WithoutContentRange()
    {
        var lastModified = new DateTimeOffset(2025, 4, 5, 6, 7, 8, TimeSpan.Zero);
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([11, 22, 33, 44])
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"cors-v1\"");
            response.Content.Headers.LastModified = lastModified;
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/archive.zip"),
            new RemoteZipOptions { TailSize = 4 });

        await using (stream)
        {
            Assert.Equal("\"cors-v1\"", file.ETag);
            Assert.Equal(lastModified, file.LastModified);
            Assert.Equal(new byte[] { 11, 22, 33, 44 }, stream.InitialRangeCache.ToArray());
            Assert.Equal(-1, stream.InitialRangeStart);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "CreateAsync rejects an initial 206 body larger than TailSize while streaming")]
    public async Task CreateAsync_ThrowsWhenInitial206BodyExceedsTailSize()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([1, 2, 3, 4, 5, 6, 7, 8])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 7, 8);
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                new Uri("https://example.test/archive.zip"),
                new RemoteZipOptions { TailSize = 4 }));

        Assert.Contains("TailSize", exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync uses the in-memory fallback when the first request responds with 200 OK")]
    public async Task CreateAsync_UsesFallback_WhenFirstRequestReturns200()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([10, 20, 30, 40])
            }));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            new Uri("https://example.test/archive.zip"),
            new RemoteZipOptions { MaxBufferLength = 16 });

        Assert.NotNull(stream);
        Assert.True(file.DownloadedWholeFile);
        Assert.Equal(4, file.Length);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync throws InvalidDataException when the initial suffix Range request responds with 416")]
    public async Task CreateAsync_ThrowsInvalidDataException_WhenFirstRequestReturns416()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(0);
            return Task.FromResult(response);
        });

        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                new Uri("https://example.test/archive.zip"),
                new RemoteZipOptions()));
        Assert.Equal(1, handler.CallCount);
    }

    [Theory(DisplayName = "CreateAsync throws ArgumentOutOfRangeException when TailSize is zero or negative")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-1024)]
    public async Task CreateAsync_ThrowsArgumentOutOfRangeException_WhenTailSizeIsNotPositive(
        int invalidTailSize)
    {
        // Arrange
        var handler = new StubZipServer(new byte[1024]);
        using var client = new HttpClient(handler);
        var options = new RemoteZipOptions { TailSize = invalidTailSize };

        // Act / Assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                new Uri("https://example.test"),
                options));

        Assert.Equal(0, handler.Requests);
    }


    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return send(request, cancellationToken);
        }
    }
}
