namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class StubCallCountHttpMessageHandler(
        Func<HttpRequestMessage, int, Task<HttpResponseMessage>> send)
    : HttpMessageHandler
{
    public int CallCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        CallCount++;
        return send(request, CallCount);
    }
}
