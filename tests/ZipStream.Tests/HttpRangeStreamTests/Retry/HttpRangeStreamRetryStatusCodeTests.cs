using System.Net;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;
using ZipStream.Tests.TestInfrastructure.Http;

namespace ZipStream.Tests.HttpRangeStreamTests.Retry;

public sealed class HttpRangeStreamRetryStatusCodeTests
{
    [Trait(TestTraits.Category, TestTraits.Slow)]
    [Theory(DisplayName = "CreateAsync preserves the actual 5xx status code after exhausting retries")]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task CreateAsync_ThrowsHttpRequestExceptionWithActualStatusCode_AfterRetries(
        HttpStatusCode statusCode)
    {
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)));

        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                TestFiles.FileUri,
                new RemoteZipOptions
                {
                    TailSize = 128,
                    MaxRetries = 1
                }));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Equal(2, handler.CallCount);
    }


    [Trait(TestTraits.Category, TestTraits.Slow)]
    [Theory(DisplayName = "ReadAsync preserves the actual 5xx status code after exhausting retries")]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task ReadAsync_ThrowsHttpRequestExceptionWithActualStatusCode_AfterRetries(
        HttpStatusCode statusCode)
    {
        var handler = new StubCallCountHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : new HttpResponseMessage(statusCode)));

        using var client = new HttpClient(handler);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 128,
                MaxRetries = 1
            });

        await using (stream)
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(
                () => stream.ReadAsync(new byte[4]).AsTask());

            Assert.Equal(statusCode, exception.StatusCode);
            Assert.Equal(3, handler.CallCount);
        }
    }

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
            new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, totalLength);
        return response;
    }
}
