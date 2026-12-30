using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;

namespace ZipStream.Tests.InfrastructureTests;

public sealed class StubZipServerTests
{
    private static readonly byte[] FileBytes = [10, 20, 30, 40, 50, 60];

    [Fact(DisplayName = "StubZipServer serves the requested suffix range")]
    public async Task SendAsync_SuffixRange_ReturnsLastNBytes()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file.zip");
        request.Headers.Range = new RangeHeaderValue(from: null, to: 3);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new byte[] { 40, 50, 60 }, body);
        Assert.Equal(new ContentRangeHeaderValue(3, 5, 6), response.Content.Headers.ContentRange);
        Assert.Equal(1, server.Requests);
        Assert.Equal(3, server.BytesServed);
    }

    [Fact(DisplayName = "StubZipServer falls back to 200 with the full body for an unsatisfiable range")]
    public async Task SendAsync_UnsatisfiableRange_ReturnsFullBody()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file.zip");
        request.Headers.Range = new RangeHeaderValue(from: 100, to: 120);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FileBytes, body);
        Assert.Equal(FileBytes.Length, server.BytesServed);
    }

    [Fact(DisplayName = "StubZipServer returns 200 with the full body when Range support is disabled")]
    public async Task SendAsync_RangeSupportDisabled_ReturnsFullBody()
    {
        using var server = new StubZipServer(FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file.zip");
        request.Headers.Range = new RangeHeaderValue(1, 2);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FileBytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Null(response.Content.Headers.ContentRange);
    }

    [Fact(DisplayName = "StubZipServer can hide Content-Range from partial responses")]
    public async Task SendAsync_ContentRangeHidden_DoesNotExposeHeader()
    {
        using var server = new StubZipServer(FileBytes) { ExposeContentRange = false };
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file.zip");
        request.Headers.Range = new RangeHeaderValue(1, 2);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentRange);
        Assert.Equal(new byte[] { 20, 30 }, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact(DisplayName = "StubZipServer changes ETag on the next request while preserving Range semantics")]
    public async Task SendAsync_ETagChange_ReturnsNewETagOnNextRequest()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        using var firstRequest = CreateRangeRequest();
        using var firstResponse = await client.SendAsync(firstRequest);
        var firstETag = firstResponse.Headers.ETag;
        var firstBody = await firstResponse.Content.ReadAsByteArrayAsync();

        server.SimulateETagChange();

        using var secondRequest = CreateRangeRequest();
        using var secondResponse = await client.SendAsync(secondRequest);

        Assert.Equal(HttpStatusCode.PartialContent, secondResponse.StatusCode);
        Assert.NotNull(firstETag);
        Assert.NotNull(secondResponse.Headers.ETag);
        Assert.NotEqual(firstETag, secondResponse.Headers.ETag);
        Assert.Equal(firstBody, await secondResponse.Content.ReadAsByteArrayAsync());
    }

    [Fact(DisplayName = "StubZipServer returns 200 with the full body after a simulated file change")]
    public async Task SendAsync_FileChange_ReturnsFullBodyWithOk()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        using var initialRequest = CreateRangeRequest();
        using var initialResponse = await client.SendAsync(initialRequest);
        var initialETag = initialResponse.Headers.ETag;
        server.SimulateFileChange();

        using var request = CreateRangeRequest();
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(initialETag, response.Headers.ETag);
        var expectedChangedBytes = FileBytes.ToArray();
        expectedChangedBytes[0] ^= 0xFF;
        Assert.Equal(expectedChangedBytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(FileBytes.Length + 2, server.BytesServed);
    }

    [Fact(DisplayName = "StubZipServer returns 416 for a zero-length suffix range")]
    public async Task SendAsync_ZeroLengthSuffixRange_Returns416()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://example.test/file.zip");

        Assert.True(request.Headers.TryAddWithoutValidation("Range", "bytes=-"));

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Empty(body);
        Assert.Equal(0, server.BytesServed);
    }

    private static HttpRequestMessage CreateRangeRequest()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file.zip");
        request.Headers.Range = new RangeHeaderValue(0, 1);
        return request;
    }
}
