using System.Net;

namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class ShortContentRangeHandler(byte[] fileBytes) : HttpMessageHandler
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
            _ => throw new InvalidOperationException($"Unexpected HTTP request #{Requests}.")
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
