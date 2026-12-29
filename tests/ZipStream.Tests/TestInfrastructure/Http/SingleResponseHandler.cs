namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class SingleResponseHandler(Func<HttpResponseMessage> responseFactory)
    : HttpMessageHandler
{
    public int CallCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CallCount++;
        return Task.FromResult(responseFactory());
    }
}
