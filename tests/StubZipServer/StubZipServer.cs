using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Testing;

/// <summary>
/// An in-memory HTTP handler that emulates a remote file server with optional Range support.
/// </summary>
public sealed class StubZipServer : HttpMessageHandler
{
    private byte[] _content;
    private readonly object _headerLogLock = new();
    private readonly object _contentLock = new();
    private readonly List<HttpRequestMessage> _headerLog = [];
    private int _requests;
    private long _bytesServed;
    private int _activeRequests;
    private int _maxConcurrentRequests;
    private int _etagVersion = 1;
    private int _changeEtagOnNextRequest;
    private int _returnFullBodyOnNextRequest;
    private int _truncateNextRangeResponseTo = -1;
    private long _delayNextRequestTicks;
    private int _delayedRequestCount;
    private int _nextStatusCode;
    private int _nextStatusCodeCount;

    public StubZipServer(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content.ToArray();
    }

    /// <summary>Gets or sets whether Range requests are honored. Defaults to <see langword="true"/>.</summary>
    public bool SupportRanges { get; set; } = true;

    /// <summary>Gets or sets whether 206 responses expose Content-Range. Defaults to <see langword="true"/>.</summary>
    public bool ExposeContentRange { get; set; } = true;

    /// <summary>Gets the total number of requests received.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>Gets a snapshot of the received requests, including their headers.</summary>
    public IReadOnlyList<HttpRequestMessage> HeaderLog
    {
        get
        {
            lock (_headerLogLock)
                return new ReadOnlyCollection<HttpRequestMessage>(_headerLog.ToArray());
        }
    }

    /// <summary>Gets the total number of response-body bytes served.</summary>
    public long BytesServed => Interlocked.Read(ref _bytesServed);

    /// <summary>Gets the maximum number of concurrently executing requests observed.</summary>
    public int MaxConcurrentRequests => Volatile.Read(ref _maxConcurrentRequests);

    /// <summary>Changes only the ETag returned by the next request and subsequent requests.</summary>
    public void SimulateETagChange() => Interlocked.Exchange(ref _changeEtagOnNextRequest, 1);

    /// <summary>
    /// Changes one byte of the in-memory file and its ETag when the next request arrives.
    /// That request receives 200 OK with the complete changed file body.
    /// </summary>
    public void SimulateFileChange() => Interlocked.Exchange(ref _returnFullBodyOnNextRequest, 1);

    /// <summary>Truncates the body of the next 206 response while preserving its original Content-Range.</summary>
    public void SimulateRangeResponseTruncation(int bytesToServe)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesToServe);
        Interlocked.Exchange(ref _truncateNextRangeResponseTo, bytesToServe);
    }

    /// <summary>Delays the next request for the specified duration; the delay observes request cancellation.</summary>
    public void SimulateNextRequestDelay(TimeSpan delay) =>
        SimulateRequestDelay(delay, requestCount: 1);

    /// <summary>Delays each of the next <paramref name="requestCount"/> requests.</summary>
    public void SimulateRequestDelay(TimeSpan delay, int requestCount)
    {
        if (delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delay));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestCount);

        Interlocked.Exchange(ref _delayNextRequestTicks, delay.Ticks);
        Interlocked.Exchange(ref _delayedRequestCount, requestCount);
    }

    /// <summary>Returns the specified status code for the next request without serving a file body.</summary>
    public void ReturnStatusCodeOnNextRequest(HttpStatusCode statusCode) =>
        ReturnStatusCodeForNextRequests(statusCode, requestCount: 1);

    /// <summary>Returns the specified status code for each of the next <paramref name="requestCount"/> requests.</summary>
    public void ReturnStatusCodeForNextRequests(HttpStatusCode statusCode, int requestCount)
    {
        if ((int)statusCode is < 100 or > 599)
            throw new ArgumentOutOfRangeException(nameof(statusCode));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestCount);

        Interlocked.Exchange(ref _nextStatusCode, (int)statusCode);
        Interlocked.Exchange(ref _nextStatusCodeCount, requestCount);
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var active = Interlocked.Increment(ref _activeRequests);
        UpdateMaxConcurrentRequests(active);

        try
        {
            Interlocked.Increment(ref _requests);
            lock (_headerLogLock)
                _headerLog.Add(request);

            if (TryConsumeRequestCount(ref _delayedRequestCount))
            {
                var delayTicks = Interlocked.Read(ref _delayNextRequestTicks);
                if (delayTicks > 0)
                    await Task.Delay(TimeSpan.FromTicks(delayTicks), cancellationToken).ConfigureAwait(false);
            }

            var statusCode = TryConsumeRequestCount(ref _nextStatusCodeCount)
                ? Volatile.Read(ref _nextStatusCode)
                : 0;
            if (statusCode != 0)
            {
                return new HttpResponseMessage((HttpStatusCode)statusCode)
                {
                    Content = new ByteArrayContent([])
                };
            }

            if (Interlocked.Exchange(ref _changeEtagOnNextRequest, 0) == 1)
                Interlocked.Increment(ref _etagVersion);

            if (Interlocked.Exchange(ref _returnFullBodyOnNextRequest, 0) == 1)
            {
                lock (_contentLock)
                {
                    if (_content.Length > 0)
                        _content[0] ^= 0xFF;
                    else
                        _content = [0xFF];

                    Interlocked.Increment(ref _etagVersion);
                    return CreateFullResponse();
                }
            }

            if (!SupportRanges || request.Headers.Range is null)
                return CreateFullResponse();

            if (!TryGetRange(request.Headers.Range, out var start, out var end))
                return CreateFullResponse();

            var count = checked((int)(end - start + 1));
            var bodyLength = Interlocked.Exchange(ref _truncateNextRangeResponseTo, -1);
            if (bodyLength >= 0)
                count = Math.Min(count, bodyLength);

            var body = new byte[count];
            lock (_contentLock)
                Buffer.BlockCopy(_content, checked((int)start), body, 0, count);

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(body)
            };
            response.Headers.ETag = CurrentETag;

            if (ExposeContentRange)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, _content.Length);

            Interlocked.Add(ref _bytesServed, body.Length);
            return response;
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
        }
    }

    private HttpResponseMessage CreateFullResponse()
    {
        byte[] body;
        lock (_contentLock)
            body = _content.ToArray();
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body)
        };
        response.Headers.ETag = CurrentETag;
        Interlocked.Add(ref _bytesServed, body.Length);
        return response;
    }

    private bool TryGetRange(RangeHeaderValue range, out long start, out long end)
    {
        start = 0;
        end = -1;

        // This test server intentionally supports one byte range per request.
        if (!string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || range.Ranges.Count != 1
            || _content.Length == 0)
        {
            return false;
        }

        var item = range.Ranges.Single();
        if (item.From is null)
        {
            // Suffix range: bytes=-N. A zero-length suffix is not satisfiable.
            if (item.To is not > 0)
                return false;

            var suffixLength = Math.Min(item.To.Value, _content.LongLength);
            start = _content.LongLength - suffixLength;
            end = _content.LongLength - 1;
            return true;
        }

        start = item.From.Value;
        if (start >= _content.LongLength || (item.To is not null && item.To.Value < start))
            return false;

        end = Math.Min(item.To ?? (_content.LongLength - 1), _content.LongLength - 1);
        return true;
    }

    private EntityTagHeaderValue CurrentETag =>
        new($"\"stub-v{Volatile.Read(ref _etagVersion)}\"");

    private static bool TryConsumeRequestCount(ref int remaining)
    {
        while (true)
        {
            var current = Volatile.Read(ref remaining);
            if (current <= 0)
                return false;
            if (Interlocked.CompareExchange(ref remaining, current - 1, current) == current)
                return true;
        }
    }

    private void UpdateMaxConcurrentRequests(int active)
    {
        while (true)
        {
            var current = Volatile.Read(ref _maxConcurrentRequests);
            if (active <= current
                || Interlocked.CompareExchange(ref _maxConcurrentRequests, active, current) == current)
            {
                return;
            }
        }
    }
}
