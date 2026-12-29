namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class FailNextRequestHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    private int _failNext;

    public void FailNext() => Interlocked.Exchange(ref _failNext, 1);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _failNext, 0) == 1)
        {
            return Task.FromException<HttpResponseMessage>(
                new HttpRequestException("Simulated connection drop."));
        }

        return base.SendAsync(request, cancellationToken);
    }
}
