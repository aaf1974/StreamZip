using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamInitial416MessageTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "CreateAsync reports Empty file when initial 416 has Content-Range bytes */0")]
    public async Task CreateAsync_ReportsExactEmptyFileMessage_WhenContentRangeIsZero()
    {
        var handler = new StubHttpMessageHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0);
            return response;
        });

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions()));

        Assert.Equal("Empty file", exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync reports unsupported suffix range when initial 416 has no Content-Range")]
    public async Task CreateAsync_ReportsExactUnsupportedSuffixRangeMessage_WhenContentRangeIsMissing()
    {
        var handler = new StubHttpMessageHandler(() =>
            new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions()));

        Assert.Equal(
            "Server does not support suffix range",
            exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "CreateAsync reports the file size when initial 416 has Content-Range bytes */N")]
    public async Task CreateAsync_ReportsExactFileSizeMessage_WhenContentRangeHasPositiveLength()
    {
        const long fileSize = 42;

        var handler = new StubHttpMessageHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(fileSize);
            return response;
        });

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, FileUri, new RemoteZipOptions()));

        Assert.Equal(
            $"Suffix range not satisfiable for file of size {fileSize}",
            exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    private sealed class StubHttpMessageHandler(Func<HttpResponseMessage> createResponse)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(createResponse());
        }
    }
}
