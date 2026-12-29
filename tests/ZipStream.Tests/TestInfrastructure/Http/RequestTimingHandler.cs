using System.Diagnostics;

namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class RequestTimingHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    private readonly object _sync = new();
    private readonly List<long> _timestamps = [];
    private Action? _onNextRequest;

    public void OnNextRequest(Action callback)
    {
        lock (_sync)
            _onNextRequest = callback;
    }

    public void ClearTimestamps()
    {
        lock (_sync)
            _timestamps.Clear();
    }

    public IReadOnlyList<long> GetTimestamps()
    {
        lock (_sync)
            return _timestamps.ToArray();
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Action? callback;
        lock (_sync)
        {
            _timestamps.Add(Stopwatch.GetTimestamp());
            callback = _onNextRequest;
            _onNextRequest = null;
        }

        callback?.Invoke();
        return base.SendAsync(request, cancellationToken);
    }
}
