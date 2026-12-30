using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.InfrastructureTests;

[Trait(TestTraits.Category, TestTraits.Integration)]
public sealed class KestrelZipServerTests
{
    private static readonly byte[] FileBytes = [10, 20, 30, 40, 50, 60];

    [Fact(DisplayName = "KestrelZipServer serves the requested byte range")]
    public async Task SendAsync_RangeRequest_ReturnsPartialContent()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        using var request = CreateRangeRequest(server.Address, 1, 3);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new byte[] { 20, 30, 40 }, body);
        Assert.Equal("bytes 1-3/6", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(3, response.Content.Headers.ContentLength);
        Assert.Equal(1, server.Requests);
        Assert.Equal(3, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer serves the requested suffix range")]
    public async Task SendAsync_SuffixRange_ReturnsLastNBytes()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Address);
        request.Headers.Range = new RangeHeaderValue(from: null, to: 3);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new byte[] { 40, 50, 60 }, body);
        Assert.Equal("bytes 3-5/6", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(1, server.Requests);
        Assert.Equal(3, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer returns 416 for an unsatisfiable range")]
    public async Task SendAsync_UnsatisfiableRange_ReturnsRangeNotSatisfiable()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        using var request = CreateRangeRequest(server.Address, 10, 20);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Equal("bytes */6", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(1, server.Requests);
        Assert.Equal(0, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer returns the full body when no Range header is sent")]
    public async Task SendAsync_WithoutRange_ReturnsFullContent()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Address);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FileBytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(FileBytes.Length, response.Content.Headers.ContentLength);
        Assert.Equal(1, server.Requests);
        Assert.Equal(FileBytes.Length, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer changes ETag and ignores a stale If-Range validator")]
    public async Task SendAsync_ETagChanges_StaleIfRangeReturnsFullContent()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();

        using var initialRequest = CreateRangeRequest(server.Address, 0, 1);
        using var initialResponse = await client.SendAsync(initialRequest);
        var initialETag = initialResponse.Headers.ETag;

        Assert.Equal(HttpStatusCode.PartialContent, initialResponse.StatusCode);
        Assert.NotNull(initialETag);

        server.SimulateETagChange();

        using var nextRequest = CreateRangeRequest(server.Address, 0, 1);
        nextRequest.Headers.IfRange = new RangeConditionHeaderValue(initialETag);
        using var nextResponse = await client.SendAsync(nextRequest);

        Assert.Equal(HttpStatusCode.OK, nextResponse.StatusCode);
        Assert.NotEqual(initialETag, nextResponse.Headers.ETag);
        Assert.Equal(FileBytes, await nextResponse.Content.ReadAsByteArrayAsync());
        Assert.Equal(2, server.Requests);
        const int initialRangeLength = 2; // Initial Range: bytes=0-1.
        var expectedBytes = initialRangeLength + FileBytes.Length;
        Assert.Equal(expectedBytes, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer truncates the next Range response after the configured byte count")]
    public async Task SendAsync_TruncatedRangeResponse_ClosesResponseEarly()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        server.SimulateRangeResponseTruncation(2);
        using var request = CreateRangeRequest(server.Address, 0, 4);

        var exception = await Record.ExceptionAsync(async () =>
        {
            using var response = await client.SendAsync(request);
            await response.Content.ReadAsByteArrayAsync();
        });

        Assert.NotNull(exception);
        Assert.True(
            exception is IOException or HttpRequestException,
            $"Expected an I/O failure caused by the truncated HTTP body, " +
            $"but received {exception.GetType().FullName}.");

        Assert.Equal(1, server.Requests);
        Assert.Equal(2, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer observes cancellation while delaying the next request")]
    public async Task SendAsync_DelayedRequest_CanBeCanceledByClient()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        using var cancellation = new CancellationTokenSource();
        server.SimulateNextRequestDelay(TimeSpan.FromSeconds(5));
        using var request = CreateRangeRequest(server.Address, 0, 1);
        var sendTask = client.SendAsync(request, cancellation.Token);

        await WaitForRequestAsync(server);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sendTask);

        Assert.Equal(1, server.Requests);
        Assert.Equal(0, server.BytesServed);
    }

    [Theory(DisplayName = "KestrelZipServer can return configured server error statuses")]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task SendAsync_ConfiguredErrorStatus_ReturnsStatusWithoutBody(HttpStatusCode statusCode)
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);
        using var client = new HttpClient();
        server.ReturnStatusCodeOnNextRequest(statusCode);
        using var request = CreateRangeRequest(server.Address, 0, 1);

        using var response = await client.SendAsync(request);

        Assert.Equal(statusCode, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, server.Requests);
        Assert.Equal(0, server.BytesServed);
    }

    [Fact(DisplayName = "KestrelZipServer rejects unsupported configured error statuses")]
    public async Task ReturnStatusCodeOnNextRequest_UnsupportedStatus_Throws()
    {
        await using var server = await KestrelZipServer.StartAsync(FileBytes);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => server.ReturnStatusCodeOnNextRequest(HttpStatusCode.NotFound));
    }

    private static Task WaitForRequestAsync(KestrelZipServer server) =>
        server.FirstRequestReceived.WaitAsync(TimeSpan.FromSeconds(15));

    private static HttpRequestMessage CreateRangeRequest(Uri address, long from, long to)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Range = new RangeHeaderValue(from, to);
        return request;
    }
}
