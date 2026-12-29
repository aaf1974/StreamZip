using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;

namespace ZipStream.Testing;

/// <summary>
/// An in-memory HTTP handler that emulates a remote file server with optional Range support.
/// </summary>
public sealed class StubZipServer : HttpMessageHandler
{
    public sealed record RequestSnapshot(
        string? Range,
        string? IfRange,
        string? AcceptEncoding);

    private sealed record DelayedRequestState(int Count, long DelayTicks);
    private sealed record NextStatusState(
        int Count,
        int StatusCode,
        ContentRangeHeaderValue? ContentRange);

    private byte[] _content;
    private readonly object _headerLogLock = new();
    private readonly object _contentLock = new();
    private readonly List<RequestSnapshot> _headerLog = [];
    private int _requests;
    private long _bytesServed;
    private int _activeRequests;
    private int _maxConcurrentRequests;
    private int _etagVersion = 1;
    private int _changeEtagOnNextRequest;
    private int _returnFullBodyOnNextRequest;
    private int _truncateNextRangeResponseTo = -1;
    private DelayedRequestState _delayedRequestState = new(0, 0);
    private NextStatusState _nextStatusState = new(0, 0, null);

    public StubZipServer(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content.ToArray();
    }

    /// <summary>Gets or sets whether Range requests are honored. Defaults to <see langword="true"/>.</summary>
    public bool SupportRanges { get; set; } = true;

    /// <summary>Gets or sets whether 206 responses expose Content-Range. Defaults to <see langword="true"/>.</summary>
    public bool ExposeContentRange { get; set; } = true;

    /// <summary>Gets or sets whether responses expose an ETag. Defaults to <see langword="true"/>.</summary>
    public bool ExposeETag { get; set; } = true;

    /// <summary>Gets or sets the Last-Modified value returned with response content, when configured.</summary>
    public DateTimeOffset? LastModified { get; set; }

    /// <summary>Gets the total number of requests received.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>
    /// Gets an immutable snapshot of the headers received with each request.
    /// The snapshots remain readable after the original requests are disposed.
    /// </summary>
    public IReadOnlyList<RequestSnapshot> HeaderLog
    {
        get
        {
            lock (_headerLogLock)
                return new ReadOnlyCollection<RequestSnapshot>(_headerLog.ToArray());
        }
    }

    /// <summary>Gets the total number of response-body bytes served.</summary>
    public long BytesServed => Interlocked.Read(ref _bytesServed);

    /// <summary>Gets the maximum number of concurrently executing requests observed.</summary>
    public int MaxConcurrentRequests => Volatile.Read(ref _maxConcurrentRequests);

    /// <summary>
    /// Increments the ETag version on the next request; all subsequent responses
    /// return the new ETag. The next request receives 206 with the new ETag (not 200),
    /// so HttpRangeStream can detect the ETag change by comparing the response ETag
    /// with the saved one.
    /// </summary>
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

        Interlocked.Exchange(ref _delayedRequestState, new DelayedRequestState(requestCount, delay.Ticks));
    }

    /// <summary>Returns the specified status code for the next request without serving a file body.</summary>
    public void ReturnStatusCodeOnNextRequest(
        HttpStatusCode statusCode,
        ContentRangeHeaderValue? contentRange = null) =>
        ReturnStatusCodeForNextRequests(statusCode, requestCount: 1, contentRange: contentRange);

    /// <summary>
    /// Returns the specified status code for each of the next <paramref name="requestCount"/> requests.
    /// </summary>
    /// <remarks>
    /// When <paramref name="contentRange"/> is specified, the same <c>Content-Range</c> header value
    /// is attached to every response in the series.
    /// </remarks>
    public void ReturnStatusCodeForNextRequests(
        HttpStatusCode statusCode,
        int requestCount,
        ContentRangeHeaderValue? contentRange = null)
    {
        if ((int)statusCode is < 100 or > 599)
            throw new ArgumentOutOfRangeException(nameof(statusCode));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestCount);

        Interlocked.Exchange(
            ref _nextStatusState,
            new NextStatusState(requestCount, (int)statusCode, contentRange));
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
            var snapshot = new RequestSnapshot(
                GetHeaderValue(request.Headers, "Range"),
                GetHeaderValue(request.Headers, "If-Range"),
                GetHeaderValue(request.Headers, "Accept-Encoding"));

            lock (_headerLogLock)
                _headerLog.Add(snapshot);

            var delayTicks = TryConsumeDelayedRequest();

            if (delayTicks > 0)
                await Task.Delay(TimeSpan.FromTicks(delayTicks), cancellationToken).ConfigureAwait(false);

            var nextStatus = TryConsumeNextStatusCode();
            if (nextStatus is not null)
            {
                var httpResponse = new HttpResponseMessage((HttpStatusCode)nextStatus.StatusCode)
                {
                    Content = new ByteArrayContent([])
                };
                if (nextStatus.ContentRange is not null)
                    httpResponse.Content.Headers.ContentRange = nextStatus.ContentRange;
                return httpResponse;
            }

            if (Interlocked.Exchange(ref _changeEtagOnNextRequest, 0) == 1)
            {
                lock (_contentLock)
                    _etagVersion++;
            }

            if (Interlocked.Exchange(ref _returnFullBodyOnNextRequest, 0) == 1)
            {
                lock (_contentLock)
                {
                    if (_content.Length > 0)
                        _content[0] ^= 0xFF;
                    else
                        _content = [0xFF];

                    _etagVersion++;
                    return CreateFullResponse();
                }
            }

            if (!SupportRanges)
                return CreateFullResponse();

            var rawRange = GetHeaderValue(request.Headers, "Range");

            if (rawRange is null)
                return CreateFullResponse();

            if (string.Equals(rawRange.Trim(), "bytes=-", StringComparison.OrdinalIgnoreCase))
                return CreateRangeNotSatisfiableResponse();

            if (!RangeHeaderValue.TryParse(rawRange, out var range)
                || !TryGetRange(range, out var start, out var end))
            {
                return CreateFullResponse();
            }

            var count = checked((int)(end - start + 1));
            var bodyLength = Interlocked.Exchange(ref _truncateNextRangeResponseTo, -1);
            if (bodyLength >= 0)
                count = Math.Min(count, bodyLength);

            byte[] body;
            int contentLength;
            EntityTagHeaderValue? etag;
            lock (_contentLock)
            {
                body = new byte[count];
                Buffer.BlockCopy(_content, checked((int)start), body, 0, count);
                contentLength = _content.Length;
                etag = ExposeETag ? CreateETag(_etagVersion) : null;
            }

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(body)
            };
            if (etag is not null)
                response.Headers.ETag = etag;
            if (LastModified is DateTimeOffset lastModified)
                response.Content.Headers.LastModified = lastModified;

            if (ExposeContentRange)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, contentLength);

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
        EntityTagHeaderValue? etag;
        lock (_contentLock)
        {
            body = _content.ToArray();
            etag = ExposeETag ? CreateETag(_etagVersion) : null;
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body)
        };
        if (etag is not null)
            response.Headers.ETag = etag;
        if (LastModified is DateTimeOffset lastModified)
            response.Content.Headers.LastModified = lastModified;

        Interlocked.Add(ref _bytesServed, body.Length);
        return response;
    }

    /// <summary>
    /// Parses a supported byte range. A zero-length suffix ("bytes=-") is
    /// rejected by SendAsync with 416 before this method is called.
    /// </summary>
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

    private static EntityTagHeaderValue CreateETag(int version) =>
        new($"\"stub-v{version}\"");

    private long TryConsumeDelayedRequest()
    {
        while (true)
        {
            var current = Volatile.Read(ref _delayedRequestState);
            if (current.Count <= 0)
                return 0;

            var updated = current with { Count = current.Count - 1 };
            if (ReferenceEquals(Interlocked.CompareExchange(ref _delayedRequestState, updated, current), current))
                return current.DelayTicks;
        }
    }

    private NextStatusState? TryConsumeNextStatusCode()
    {
        while (true)
        {
            var current = Volatile.Read(ref _nextStatusState);
            if (current.Count <= 0)
                return null;

            var updated = current with { Count = current.Count - 1 };
            if (ReferenceEquals(Interlocked.CompareExchange(ref _nextStatusState, updated, current), current))
                return current;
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

    private static string? GetHeaderValue(HttpRequestHeaders headers, string name)
    {
        return headers.TryGetValues(name, out var values)
            ? string.Join(", ", values)
            : null;
    }

    private HttpResponseMessage CreateRangeNotSatisfiableResponse()
    {
        var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            Content = new ByteArrayContent([])
        };

        response.Content.Headers.ContentRange =
            new ContentRangeHeaderValue(_content.LongLength);

        lock (_contentLock)
        {
            if (ExposeETag)
                response.Headers.ETag = CreateETag(_etagVersion);
        }
        if (LastModified is DateTimeOffset lastModified)
            response.Content.Headers.LastModified = lastModified;

        return response;
    }
}
