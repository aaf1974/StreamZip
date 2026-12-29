namespace ZipStream.Tests.TestInfrastructure.Http;

/// <summary>
/// Synchronous scripted handler for deterministic request/response scenarios.
/// Note: <see cref="CancellationToken"/> is only checked prior to invoking <paramref name="respond"/>;
/// for mid-flight network cancellation tests, use <see cref="StubZipServer"/> instead.
/// </summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests++;
        return Task.FromResult(respond(request, Requests));
    }
}
