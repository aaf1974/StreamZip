using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ZipStream.Testing;

/// <summary>A minimal in-process Kestrel server for HTTP Range integration tests.</summary>
public sealed class KestrelZipServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly byte[] _content;
    private readonly string? _contentEncoding;
    private int _requests;
    private long _bytesServed;
    private int _etagVersion = 1;
    private int _changeEtagOnNextRequest;
    private int _truncateNextRangeResponseTo = -1;
    private long _delayNextRequestTicks;
    private int _nextStatusCode;
    private readonly TaskCompletionSource _firstRequestReceived =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private KestrelZipServer(WebApplication app, byte[] content, string? contentEncoding)
    {
        _app = app;
        _content = content;
        _contentEncoding = contentEncoding;
    }

    public Uri Address { get; private set; } = null!;
    public int Requests => Volatile.Read(ref _requests);
    public long BytesServed => Interlocked.Read(ref _bytesServed);

    /// <summary>Gets or sets whether 206 responses expose Content-Range.</summary>
    public bool ExposeContentRange { get; set; } = true;

    /// <summary>Gets or sets the Content-Encoding header for 206 responses.</summary>
    public string? ContentEncoding { get; set; }

    /// <summary>Completes when the server begins handling its first HTTP request.</summary>
    public Task FirstRequestReceived => _firstRequestReceived.Task;

    public static async Task<KestrelZipServer> StartAsync(
        byte[] content,
        CancellationToken cancellationToken = default,
        string? contentEncoding = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var server = new KestrelZipServer(app, content.ToArray(), contentEncoding);

        app.Run(server.HandleRequestAsync);

        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()?.Addresses;
            var addressText = addresses?.SingleOrDefault()
                ?? throw new InvalidOperationException("Kestrel did not publish its listening address.");

            server.Address = new Uri($"{addressText.TrimEnd('/')}/archive.zip");
            return server;
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Changes the ETag on the next request; a stale If-Range causes a full 200 response.</summary>
    public void SimulateETagChange() => Interlocked.Exchange(ref _changeEtagOnNextRequest, 1);

    /// <summary>Closes the next 206 response after writing at most the specified number of body bytes.</summary>
    public void SimulateRangeResponseTruncation(int bytesToServe)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesToServe);
        Interlocked.Exchange(ref _truncateNextRangeResponseTo, bytesToServe);
    }

    /// <summary>Delays the next request; the delay observes client cancellation.</summary>
    public void SimulateNextRequestDelay(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delay));
        Interlocked.Exchange(ref _delayNextRequestTicks, delay.Ticks);
    }

    /// <summary>Returns 500, 502, 503, or 504 on the next request.</summary>
    public void ReturnStatusCodeOnNextRequest(HttpStatusCode statusCode)
    {
        if (statusCode is not (HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
            throw new ArgumentOutOfRangeException(nameof(statusCode));
        Interlocked.Exchange(ref _nextStatusCode, (int)statusCode);
    }

    /// <summary>
    /// Handles one HTTP request. If-Range is intentionally compared only with this
    /// server's strong ETag: weak ETags (W/"...") and HTTP dates (Last-Modified)
    /// do not match and therefore cause a full 200 response. This follows RFC 7233,
    /// which does not permit weak entity-tags for If-Range; HttpRangeStream tests
    /// send a strong ETag.
    /// </summary>
    private async Task HandleRequestAsync(HttpContext context)
    {
        Interlocked.Increment(ref _requests);
        _firstRequestReceived.TrySetResult();

        var truncateTo = Interlocked.Exchange(ref _truncateNextRangeResponseTo, -1);
        var delayTicks = Interlocked.Exchange(ref _delayNextRequestTicks, 0);
        if (delayTicks > 0)
            await Task.Delay(TimeSpan.FromTicks(delayTicks), context.RequestAborted).ConfigureAwait(false);

        var statusCode = Interlocked.Exchange(ref _nextStatusCode, 0);
        if (statusCode != 0)
        {
            context.Response.StatusCode = statusCode;
            return;
        }

        if (Interlocked.Exchange(ref _changeEtagOnNextRequest, 0) == 1)
            Interlocked.Increment(ref _etagVersion);

        var etag = CurrentETag;
        context.Response.Headers["ETag"] = etag;
        if (_contentEncoding is not null)
            context.Response.Headers.ContentEncoding = _contentEncoding;
        var rangeHeader = context.Request.Headers["Range"].ToString();
        var ifRange = context.Request.Headers["If-Range"].ToString();

        if (string.IsNullOrEmpty(rangeHeader)
            || (!string.IsNullOrEmpty(ifRange) && !string.Equals(ifRange, etag, StringComparison.Ordinal)))
        {
            await WriteFullResponseAsync(context).ConfigureAwait(false);
            return;
        }

        if (!TryParseRange(rangeHeader, _content.LongLength, out var start, out var end))
        {
            context.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            context.Response.Headers["Content-Range"] = $"bytes */{_content.LongLength}";
            return;
        }

        var expectedLength = checked((int)(end - start + 1));
        context.Response.StatusCode = StatusCodes.Status206PartialContent;
        context.Response.Headers["Accept-Ranges"] = "bytes";
        if (ExposeContentRange)
        {
            context.Response.Headers["Content-Range"] = $"bytes {start}-{end}/{_content.LongLength}";
        }

        if (ContentEncoding is not null)
        {
            context.Response.Headers["Content-Encoding"] = ContentEncoding;
        }
        context.Response.ContentLength = expectedLength;

        var bytesToWrite = truncateTo < 0 ? expectedLength : Math.Min(expectedLength, truncateTo);
        if (bytesToWrite > 0)
        {
            await context.Response.Body.WriteAsync(
                _content.AsMemory(checked((int)start), bytesToWrite), context.RequestAborted)
                .ConfigureAwait(false);
            Interlocked.Add(ref _bytesServed, bytesToWrite);
            await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        }

        if (bytesToWrite < expectedLength)
            context.Abort();
    }

    private async Task WriteFullResponseAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentLength = _content.Length;
        if (_content.Length == 0)
            return;

        await context.Response.Body.WriteAsync(_content, context.RequestAborted).ConfigureAwait(false);
        Interlocked.Add(ref _bytesServed, _content.Length);
    }

    /// <summary>
    /// Parses a single byte range. Only single-range requests are supported.
    /// Multi-range requests (a range value containing ',') return <see langword="false"/>
    /// and are answered with 416. RFC 7233 permits a server to ignore a multi-range
    /// request and return 200 with the full body, or to reject it with 416; this test
    /// server deliberately chooses 416 to make the unsupported case explicit.
    /// A zero-length suffix range (bytes=-) is also invalid and results in 416.
    /// </summary>
    private static bool TryParseRange(string value, long length, out long start, out long end)
    {
        start = 0;
        end = -1;
        if (length == 0 || !value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var range = value[6..].Trim();
        if (range.Contains(','))
            return false;
        var separator = range.IndexOf('-');
        if (separator < 0)
            return false;

        var fromText = range[..separator].Trim();
        var toText = range[(separator + 1)..].Trim();
        if (fromText.Length == 0)
        {
            if (!long.TryParse(toText, out var suffixLength) || suffixLength <= 0)
                return false;
            var actualLength = Math.Min(suffixLength, length);
            start = length - actualLength;
            end = length - 1;
            return true;
        }

        if (!long.TryParse(fromText, out start) || start < 0 || start >= length)
            return false;
        if (toText.Length == 0)
        {
            end = length - 1;
            return true;
        }
        if (!long.TryParse(toText, out var requestedEnd) || requestedEnd < start)
            return false;
        end = Math.Min(requestedEnd, length - 1);
        return true;
    }

    private string CurrentETag => $"\"kestrel-v{Volatile.Read(ref _etagVersion)}\"";

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
