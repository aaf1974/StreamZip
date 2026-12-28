using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace ZipStream;

/// <summary>
/// A sequential, non-seekable stream over a remote file accessed with HTTP Range requests.
/// </summary>
public sealed class HttpRangeStream : Stream, IAsyncDisposable
{
    private const int FallbackReadBufferSize = 81920;

    /// <summary> Single source of truth for all SendAsync calls to stream responses without buffering the entire body.</summary>
    private const HttpCompletionOption ResponseCompletionOption = HttpCompletionOption.ResponseHeadersRead;

    // Progressive backoff: увеличивающиеся интервалы между повторными запросами.
    private static readonly TimeSpan[] DefaultRetryDelays =
    [
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1)
    ];

    private byte[] _initialRangeBuffer;
    private readonly long _initialRangeStart;
    private byte[]? _fallbackBuffer;
    private int _fallbackLength;
    private readonly long? _length;
    private readonly string? _etag;
    private readonly DateTimeOffset? _lastModified;
    private readonly CancellationTokenSource _disposeCts = new();
    private long _position;
    private bool _eof;
    private int _disposeState;

    private bool _disposed => Volatile.Read(ref _disposeState) != 0;

    private HttpRangeStream(
        HttpClient client,
        Uri uri,
        RemoteZipOptions options,
        byte[] initialRangeBuffer,
        long initialRangeStart,
        byte[]? fallbackBuffer,
        int fallbackLength,
        IRemoteFile metadata)
    {
        _client = client;
        _uri = uri;
        _options = options;
        _initialRangeBuffer = initialRangeBuffer;
        _initialRangeStart = initialRangeStart;
        _fallbackBuffer = fallbackBuffer;
        _fallbackLength = fallbackLength;
        _length = metadata.Length;
        _etag = metadata.ETag;
        _lastModified = metadata.LastModified;
    }

    private readonly HttpClient _client;
    private readonly Uri _uri;
    private readonly RemoteZipOptions _options;

    // State used by the sequential ReadAsync implementation and its initial suffix cache.
    internal HttpClient Client => _client;
    internal Uri RemoteUri => _uri;
    internal RemoteZipOptions Options => _options;
    internal ReadOnlyMemory<byte> InitialRangeCache => _initialRangeBuffer;
    internal long InitialRangeStart => _initialRangeStart;
    internal ReadOnlyMemory<byte> FallbackCache =>
        _fallbackBuffer is null
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(_fallbackBuffer, 0, _fallbackLength);

    /// <summary>
    /// Creates and initializes a remote stream using the initial suffix Range request.
    /// The response body is retained as the initial tail cache for subsequent sequential reads.
    /// </summary>
    /// <param name="client">The caller-owned HTTP client. The stream uses
    /// <see cref="HttpCompletionOption.ResponseHeadersRead"/> explicitly for every request;
    /// callers do not need to configure a completion option on the client.</param>
    /// <param name="uri">The remote file URI.</param>
    /// <param name="options">Transport and buffering options.</param>
    /// <param name="cancellationToken">Token used to cancel initialization.</param>
    /// <returns>The initialized stream and remote-file metadata.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid value.</exception>
    /// <exception cref="InvalidDataException">The server returned an invalid Range response, an unsupported initial 416 response, or exceeded the fallback buffer limit.</exception>
    /// <exception cref="HttpRequestException">The server returned an unsuccessful status code or a request failed after retries.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled initialization.</exception>
    /// <remarks>
    /// The supplied <see cref="HttpClient"/> is not owned or disposed by this stream.
    /// Reuse one client for multiple Range requests and archives. For recommended connection
    /// pooling defaults, use <see cref="ZipStreamHttpClientFactory.CreateHttpClient"/> and dispose that client
    /// when the caller is finished with it.
    /// </remarks>
    public static async Task<(HttpRangeStream Stream, IRemoteFile File)> CreateAsync(
        HttpClient client,
        Uri uri,
        RemoteZipOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCts = new CancellationTokenSource(options.ReadTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token);

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            // A null start with a non-null end produces the suffix range "bytes=-N".
            request.Headers.Range = new RangeHeaderValue(from: null, to: options.TailSize);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

            HttpResponseMessage? response = null;
            try
            {
                response = await client.SendAsync(
                    request,
                    ResponseCompletionOption,
                    linkedCts.Token).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.InternalServerError
                    || response.StatusCode == HttpStatusCode.BadGateway
                    || response.StatusCode == HttpStatusCode.ServiceUnavailable
                    || response.StatusCode == HttpStatusCode.GatewayTimeout)
                {
                    var statusCode = response.StatusCode;
                    response.Dispose();
                    response = null;

                    if (attempt >= options.MaxRetries)
                    {
                        throw new HttpRequestException(
                            $"The server returned a retryable 5xx response after {attempt} retries.",
                            inner: null,
                            statusCode: statusCode);
                    }

                    await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    var contentRange = response.Content.Headers.ContentRange;

                    if (contentRange is null)
                    {
                        throw new InvalidDataException(
                            "Server does not support suffix range");
                    }

                    if (contentRange is { Unit: "bytes", HasLength: true, Length: 0 })
                    {
                        throw new InvalidDataException("Empty file");
                    }

                    if (contentRange is { Unit: "bytes", HasLength: true, Length: > 0 } range)
                    {
                        throw new InvalidDataException(
                            $"Suffix range not satisfiable for file of size {range.Length}");
                    }

                    throw new InvalidDataException(
                        "Invalid Content-Range for initial suffix range response");
                }

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var metadata = CreateRemoteFile(response, downloadedWholeFile: true);
                    var (fallback, fallbackLength) = await ReadFallbackBodyAsync(
                        response, options.MaxBufferLength, linkedCts.Token).ConfigureAwait(false);

                    var stream = new HttpRangeStream(
                        client, uri, options, Array.Empty<byte>(), 0, fallback, fallbackLength, metadata);
                    return (stream, metadata);
                }

                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var contentRange = response.Content.Headers.ContentRange;
                    ValidateInitialContentRange(contentRange);

                    var tail = await response.Content.ReadAsByteArrayAsync(linkedCts.Token)
                        .ConfigureAwait(false);

                    var expectedLength = contentRange!.To!.Value - contentRange.From!.Value + 1;
                    if (expectedLength != tail.LongLength)
                    {
                        throw new InvalidDataException(
                            $"The initial Range response body contains {tail.LongLength} bytes, but Content-Range declares {expectedLength} bytes.");
                    }

                    if (tail.LongLength > options.TailSize)
                    {
                        throw new InvalidDataException(
                            $"The initial Range response contains {tail.LongLength} bytes, exceeding TailSize ({options.TailSize}).");
                    }

                    var metadata = CreateRemoteFile(response, downloadedWholeFile: false);
                    var stream = new HttpRangeStream(
                        client, uri, options, tail, contentRange.From.Value, fallbackBuffer: null, fallbackLength: 0, metadata: metadata);
                    return (stream, metadata);
                }

                response.EnsureSuccessStatusCode();
                throw new HttpRequestException(
                    $"Unexpected HTTP status code {(int)response.StatusCode} ({response.StatusCode}) for the initial Range request.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
                                                       && timeoutCts.IsCancellationRequested)
            {
                response?.Dispose();
                if (attempt >= options.MaxRetries)
                {
                    throw new TimeoutException(
                        $"The initial HTTP Range request exceeded ReadTimeout ({options.ReadTimeout}).");
                }

                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (attempt < options.MaxRetries && exception.StatusCode is null)
            {
                response?.Dispose();
                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < options.MaxRetries)
            {
                response?.Dispose();
                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                response?.Dispose();
            }
        }
    }

    private static void ValidateOptions(RemoteZipOptions options)
    {
        if (options.TailSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.TailSize));
        if (options.ReadTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options.ReadTimeout));
        if (options.MaxRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(options.MaxRetries));
        if (options.MaxBufferLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.MaxBufferLength));
        if (options.MaxBufferLength > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.MaxBufferLength),
                options.MaxBufferLength,
                $"MaxBufferLength cannot exceed {int.MaxValue} bytes.");
        }
    }

    private static TimeSpan GetRetryDelay(int attempt) =>
        DefaultRetryDelays[Math.Min(attempt, DefaultRetryDelays.Length - 1)];

    private static void ValidateInitialContentRange(ContentRangeHeaderValue? contentRange)
    {
        if (contentRange is null
            || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || contentRange.From is null
            || contentRange.To is null)
        {
            throw new InvalidDataException(
                "The initial 206 response must contain a valid byte Content-Range header.");
        }

        if (contentRange.From < 0 || contentRange.To < contentRange.From)
        {
            throw new InvalidDataException("The initial Content-Range contains an invalid byte interval.");
        }

        if (contentRange.HasLength && contentRange.To.Value >= contentRange.Length!.Value)
        {
            throw new InvalidDataException("The initial Content-Range exceeds the declared complete length.");
        }
        if (contentRange.HasLength && contentRange.To.Value != contentRange.Length!.Value - 1)
        {
            throw new InvalidDataException(
                "The initial suffix Content-Range does not end at the last byte of the remote file.");
        }
    }

    private static IRemoteFile CreateRemoteFile(
        HttpResponseMessage response,
        bool downloadedWholeFile)
    {
        var contentLength = response.Content.Headers.ContentLength;
        // Content-Length on a 206 describes the returned range, not the complete file.
        // The transport does not depend on Content-Range/Content-Length to discover file size.
        var length = response.StatusCode == HttpStatusCode.PartialContent
            ? null
            : contentLength;

        return new RemoteFile(
            length,
            response.Headers.ETag?.ToString(),
            response.Content.Headers.LastModified,
            downloadedWholeFile);
    }

    private static async Task<(byte[] Buffer, int Length)> ReadFallbackBodyAsync(
        HttpResponseMessage response,
        long maxBufferLength,
        CancellationToken cancellationToken)
    {
        var declaredLength = response.Content.Headers.ContentLength;
        if (declaredLength > maxBufferLength)
        {
            throw new InvalidDataException(
                $"The remote file length ({declaredLength} bytes) exceeds MaxBufferLength ({maxBufferLength} bytes).");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        var initialCapacity = declaredLength is > 0 and <= int.MaxValue
            ? (int)declaredLength.Value
            : 0;
        using var destination = new MemoryStream(initialCapacity);

        var buffer = new byte[FallbackReadBufferSize];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            if (destination.Length + read > maxBufferLength)
            {
                throw new InvalidDataException(
                    $"The remote file exceeds MaxBufferLength ({maxBufferLength} bytes).");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);
        }

        destination.TryGetBuffer(out var segment);
        return (segment.Array!, checked((int)destination.Length));
    }

    private sealed record RemoteFile(
        long? Length,
        string? ETag,
        DateTimeOffset? LastModified,
        bool DownloadedWholeFile) : IRemoteFile;

    /// <summary>Gets whether the stream supports reading.</summary>
    public override bool CanRead => !_disposed;

    /// <summary>Gets whether the stream supports seeking.</summary>
    public override bool CanSeek => false;

    /// <summary>Gets whether the stream supports writing.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the length of the stream, when known.</summary>
    public override long Length =>
        throw new NotSupportedException("The remote stream does not support seeking.");

    /// <summary>Gets or sets the current position.</summary>
    /// <exception cref="NotSupportedException">The remote stream does not support seeking.</exception>
    public override long Position
    {
        get => throw new NotSupportedException("The remote stream does not support seeking.");
        set => throw new NotSupportedException("The remote stream does not support seeking.");
    }

    /// <summary>Flushes the stream. This read-only stream has no buffered writes, so this is a no-op.</summary>
    public override void Flush()
    {
    }

    /// <summary>Reads bytes synchronously. Not supported.</summary>
    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Use ReadAsync for remote stream reads.");

    /// <summary>Reads bytes asynchronously.</summary>
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (buffer.Length == 0)
            return 0;

        var fallbackLength = Volatile.Read(ref _fallbackLength);
        var fallbackBuffer = Volatile.Read(ref _fallbackBuffer);

        if (fallbackBuffer is not null)
        {
            // 3. Используем ТОЛЬКО локальные переменные fallbackLength и fallbackBuffer
            var fallbackCount = (int)Math.Min(buffer.Length, fallbackLength - _position);
            if (fallbackCount <= 0)
                return 0;

            fallbackBuffer.AsMemory((int)_position, fallbackCount).CopyTo(buffer);
            _position += fallbackCount;
            return fallbackCount;
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_eof || (_length is long knownLength && _position >= knownLength))
            return 0;

        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (_length is long length && _position >= length)
            {
                _eof = true;
                break;
            }

            var initialRangeBuffer = Volatile.Read(ref _initialRangeBuffer);
            var cacheEnd = _initialRangeStart + initialRangeBuffer.LongLength;
            if (initialRangeBuffer.Length > 0
                && _position >= _initialRangeStart
                && _position < cacheEnd)
            {
                var cacheOffset = checked((int)(_position - _initialRangeStart));
                var cacheCount = Math.Min(buffer.Length - totalRead, initialRangeBuffer.Length - cacheOffset);
                initialRangeBuffer.AsMemory(cacheOffset, cacheCount)
                    .CopyTo(buffer.Slice(totalRead, cacheCount));
                _position += cacheCount;
                totalRead += cacheCount;

                if (_position >= cacheEnd)
                    _eof = true;

                continue;
            }

            if (initialRangeBuffer.Length > 0 && _position >= cacheEnd)
            {
                Debug.Assert(
                    _position == cacheEnd,
                    "Sequential reading must not advance beyond the end of the initial suffix cache.");
                _eof = true;
                break;
            }

            var requestedCount = buffer.Length - totalRead;
            if (initialRangeBuffer.Length > 0 && _position < _initialRangeStart)
            {
                requestedCount = (int)Math.Min(
                    requestedCount,
                    _initialRangeStart - _position);
            }

            if (_length is long known && _position < known)
            {
                requestedCount = (int)Math.Min(requestedCount, known - _position);
            }

            if (requestedCount <= 0)
                break;

            var requestedTo = checked(_position + requestedCount - 1);
            var result = await ReadRangeWithRetriesAsync(
                buffer.Slice(totalRead, requestedCount),
                _position,
                requestedTo,
                cancellationToken).ConfigureAwait(false);

            _position += result.BytesRead;
            totalRead += result.BytesRead;

            if (result.EndOfFile)
            {
                _eof = true;
                break;
            }

            if (result.BytesRead == 0)
            {
                _eof = true;
                break;
            }
        }

        return totalRead;
    }

    private async Task<RangeReadResult> ReadRangeWithRetriesAsync(
        Memory<byte> destination,
        long initialFrom,
        long requestedTo,
        CancellationToken cancellationToken)
    {
        var alreadyRead = 0;

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeoutCts = new CancellationTokenSource(_options.ReadTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token, _disposeCts.Token);

            var from = checked(initialFrom + alreadyRead);
            using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
            request.Headers.Range = new RangeHeaderValue(from, requestedTo);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

            if (!string.IsNullOrEmpty(_etag))
            {
                request.Headers.IfRange = new RangeConditionHeaderValue(
                    EntityTagHeaderValue.Parse(_etag));
            }
            else if (_lastModified is DateTimeOffset lastModified)
            {
                request.Headers.IfRange = new RangeConditionHeaderValue(lastModified);
            }

            HttpResponseMessage? response = null;
            var attemptRead = 0;
            try
            {
                response = await _client.SendAsync(
                    request,
                    ResponseCompletionOption,
                    linkedCts.Token).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    return new RangeReadResult(alreadyRead, EndOfFile: true);

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    throw new RemoteFileChangedException(
                        "The server returned 200 OK for a mid-session Range request. The remote file may have changed.");
                }

                if (response.StatusCode == HttpStatusCode.InternalServerError
                    || response.StatusCode == HttpStatusCode.BadGateway
                    || response.StatusCode == HttpStatusCode.ServiceUnavailable
                    || response.StatusCode == HttpStatusCode.GatewayTimeout)
                {
                    if (attempt >= _options.MaxRetries)
                    {
                        throw new HttpRequestException(
                            $"The server returned a retryable 5xx response after {attempt} retries.",
                            inner: null,
                            statusCode: response.StatusCode);
                    }

                    await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new InvalidDataException(
                        $"Unexpected HTTP status code {(int)response.StatusCode} ({response.StatusCode}) for a Range request.");
                }

                ValidateResponseEntityTag(response);
                var contentRange = response.Content.Headers.ContentRange;
                ValidateReadContentRange(contentRange, from, requestedTo);

                var declaredBytes = checked((int)(contentRange!.To!.Value - from + 1));
                await using var source = await response.Content
                    .ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);

                while (attemptRead < declaredBytes)
                {
                    var read = await source.ReadAsync(
                        destination.Slice(alreadyRead + attemptRead,
                            declaredBytes - attemptRead),
                        linkedCts.Token).ConfigureAwait(false);

                    if (read == 0)
                    {
                        throw new IOException(
                            "The Range response body ended before the number of bytes declared by Content-Range was read.");
                    }

                    attemptRead += read;
                }

                alreadyRead += attemptRead;
                var shortRange = contentRange.To!.Value < requestedTo;
                return new RangeReadResult(alreadyRead, EndOfFile: shortRange);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
                                                       && !_disposeCts.IsCancellationRequested
                                                       && timeoutCts.IsCancellationRequested)
            {
                alreadyRead += attemptRead;
                if (attempt >= _options.MaxRetries)
                {
                    throw new TimeoutException(
                        $"The HTTP Range read exceeded ReadTimeout ({_options.ReadTimeout}).");
                }

                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (RemoteFileChangedException)
            {
                throw;
            }
            catch (IOException) when (attempt < _options.MaxRetries)
            {
                alreadyRead += attemptRead;
                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.StatusCode is null
                                                          && attempt < _options.MaxRetries)
            {
                alreadyRead += attemptRead;
                await Task.Delay(GetRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                response?.Dispose();
            }
        }
    }

    private void ValidateResponseEntityTag(HttpResponseMessage response)
    {
        if (_etag is not null
            && !string.Equals(_etag, response.Headers.ETag?.ToString(), StringComparison.Ordinal))
        {
            throw new RemoteFileChangedException(
                $"The remote ETag changed from '{_etag}' to '{response.Headers.ETag}'.");
        }

        var actualLastModified = response.Content.Headers.LastModified;

        if (_etag is null
            && _lastModified is DateTimeOffset expectedLastModified
            && actualLastModified is DateTimeOffset actual
            && TruncateToSeconds(actual) != TruncateToSeconds(expectedLastModified))
        {
            throw new RemoteFileChangedException(
                $"The remote Last-Modified value changed from '{expectedLastModified:O}' to '{actual:O}'.");
        }
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        return new DateTimeOffset(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            value.Second,
            value.Offset);
    }

    private static void ValidateReadContentRange(
        ContentRangeHeaderValue? contentRange,
        long requestedFrom,
        long requestedTo)
    {
        if (contentRange is null
            || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || contentRange.From is null
            || contentRange.To is null)
        {
            throw new InvalidDataException(
                "A 206 response must contain a valid byte Content-Range header.");
        }

        if (contentRange.From.Value != requestedFrom
            || contentRange.To.Value < contentRange.From.Value
            || contentRange.To.Value > requestedTo)
        {
            throw new InvalidDataException(
                $"The server returned Content-Range '{contentRange}' for the requested range bytes={requestedFrom}-{requestedTo}.");
        }

        if (contentRange.HasLength && contentRange.To.Value >= contentRange.Length!.Value)
        {
            throw new InvalidDataException(
                $"The returned Content-Range '{contentRange}' exceeds the declared file length.");
        }
    }

    private readonly record struct RangeReadResult(int BytesRead, bool EndOfFile);

    /// <summary>Reads bytes asynchronously into an array segment.</summary>
    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>Changes the current position. Not supported.</summary>
    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException("The remote stream does not support seeking.");

    /// <summary>Changes the stream length. Not supported.</summary>
    public override void SetLength(long value) =>
        throw new NotSupportedException("The remote stream does not support changing its length.");

    /// <summary>Writes bytes. Not supported.</summary>
    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    /// <summary>Asynchronously releases stream resources.</summary>
    /// <remarks>
    /// This method is not guaranteed to be thread-safe with respect to <see cref="ReadAsync(Memory{byte}, CancellationToken)"/>.
    /// Callers must not invoke disposal concurrently with reads unless they provide external synchronization.
    /// </remarks>
    public override ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) == 0)
        {
            CleanupManagedResources();
        }

        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>Releases stream resources synchronously.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposeState, 1) == 0)
        {
            CleanupManagedResources();
        }

        base.Dispose(disposing);
    }

    private void CleanupManagedResources()
    {
        try
        {
            _disposeCts.Cancel();
        }
        finally
        {
            _disposeCts.Dispose();

            var initialBuffer = Interlocked.Exchange(ref _initialRangeBuffer, Array.Empty<byte>());
            if (initialBuffer.Length > 0)
            {
                Array.Clear(initialBuffer);
            }

            var fallbackBuffer = Interlocked.Exchange(ref _fallbackBuffer, null);
            Interlocked.Exchange(ref _fallbackLength, 0);

            if (fallbackBuffer is { Length: > 0 })
            {
                Array.Clear(fallbackBuffer);
            }
        }
    }
}
