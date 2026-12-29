using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestData;

namespace ZipStream.Tests.HttpRangeStreamTests.Requests;

public sealed class HttpRangeStreamHeadersAndErrorsTests
{
    [Fact]
    public async Task EveryRequest_HasAcceptEncodingIdentity()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal(4, await stream.ReadAsync(new byte[4]));
            Assert.Equal(4, await stream.ReadAsync(new byte[4]));

            Assert.Equal(3, server.HeaderLog.Count);
            Assert.All(server.HeaderLog, request => Assert.Equal("identity", request.AcceptEncoding));
        }
    }

    [Fact]
    public void HttpClientFactory_DisablesAutomaticDecompression()
    {
        using var handler = ZipStreamHttpClientFactory.CreateSocketsHttpHandler();

        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [Fact]
    public async Task FirstRequest_416_EmptyFile_ThrowsInvalidData_WithExactMessage()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        server.ReturnStatusCodeOnNextRequest(
            HttpStatusCode.RequestedRangeNotSatisfiable,
            new ContentRangeHeaderValue(0));
        using var client = new HttpClient(server);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, TestFiles.FileUri, new RemoteZipOptions()));

        Assert.Equal("Empty file", exception.Message);
        Assert.Equal(1, server.Requests);
        Assert.Equal("identity", Assert.Single(server.HeaderLog).AcceptEncoding);
    }

    [Fact]
    public async Task FirstRequest_416_NoContentRange_ThrowsInvalidData_WithExactMessage()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        server.ReturnStatusCodeOnNextRequest(HttpStatusCode.RequestedRangeNotSatisfiable);
        using var client = new HttpClient(server);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, TestFiles.FileUri, new RemoteZipOptions()));

        Assert.Equal("Server does not support suffix range", exception.Message);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task FirstRequest_416_NotSatisfiable_ThrowsInvalidData_WithExactMessage()
    {
        const long fileSize = 42;
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        server.ReturnStatusCodeOnNextRequest(
            HttpStatusCode.RequestedRangeNotSatisfiable,
            new ContentRangeHeaderValue(fileSize));
        using var client = new HttpClient(server);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(client, TestFiles.FileUri, new RemoteZipOptions()));

        Assert.Equal(
            $"Suffix range not satisfiable for file of size {fileSize}",
            exception.Message);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task MidSession_416_ReturnsEof()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal(4, await stream.ReadAsync(new byte[4]));
            server.ReturnStatusCodeOnNextRequest(HttpStatusCode.RequestedRangeNotSatisfiable);

            Assert.Equal(0, await stream.ReadAsync(new byte[4]));
            Assert.Equal(0, await stream.ReadAsync(new byte[4]));
            Assert.Equal(3, server.Requests);
            Assert.All(server.HeaderLog, request => Assert.Equal("identity", request.AcceptEncoding));
        }
    }

    [Theory(DisplayName = "HttpRangeStream.CreateAsync throws HttpRequestException on non-retryable client error status")]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task InitialClientErrorStatus_ThrowsHttpRequestException(HttpStatusCode statusCode)
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        server.ReturnStatusCodeOnNextRequest(statusCode);
        using var client = new HttpClient(server);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                TestFiles.FileUri,
                new RemoteZipOptions { MaxRetries = 0 }));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Equal(1, server.Requests);
    }
}
