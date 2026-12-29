using System.Net;

namespace ZipStream;

/// <summary>
/// Provides factory methods for creating HTTP clients and handlers pre-configured 
/// with recommended settings for optimal performance with ZipStream.
/// </summary>
public static class ZipStreamHttpClientFactory
{
    /// <summary>
    /// Creates an <see cref="HttpClient"/> with recommended connection-pooling settings for ZipStream.
    /// </summary>
    /// <remarks>
    /// <para>The returned client uses a <see cref="SocketsHttpHandler"/> configured with:</para>
    /// <list type="bullet">
    ///   <item><description><c>PooledConnectionLifetime</c> = 5 minutes</description></item>
    ///   <item><description><c>MaxConnectionsPerServer</c> = 4</description></item>
    ///   <item><description><c>AutomaticDecompression</c> = None (to prevent conflicts with <c>Accept-Encoding: identity</c>)</description></item>
    /// </list>
    /// <para>
    /// <b>Ownership:</b> The caller owns the returned <see cref="HttpClient"/> and is responsible 
    /// for disposing it. It should be reused for the lifetime of the application or the archive, 
    /// not created per Range request.
    /// </para>
    /// </remarks>
    public static HttpClient CreateHttpClient() =>
        new(CreateSocketsHttpHandler(), disposeHandler: true);

    /// <summary>
    /// Creates a new <see cref="SocketsHttpHandler"/> pre-configured with ZipStream defaults.
    /// </summary>
    /// <remarks>
    /// <para>Use this method if you need to set additional properties (e.g., custom <see cref="IWebProxy"/> 
    /// or <see cref="ICredentials"/>) on the handler before passing it to <see cref="HttpClient"/>.</para>
    /// <para>
    /// If you pass this handler to <c>new HttpClient(handler, disposeHandler)</c>, decide whether 
    /// <c>disposeHandler</c> should be <c>true</c> (default for <c>new HttpClient(handler)</c> and 
    /// used by <see cref="CreateHttpClient"/>, typical for a single application-lifetime client) 
    /// or <c>false</c> (if you manage the handler lifetime separately).
    /// </para>
    /// <para>
    /// <b>WARNING:</b> Do not share the handler returned by this method between multiple 
    /// <see cref="HttpClient"/> instances unless you manage its lifetime manually. 
    /// Disposing an <see cref="HttpClient"/> created with <c>disposeHandler: true</c> 
    /// will also dispose the underlying handler, leading to use-after-dispose errors in other clients.
    /// </para>
    /// </remarks>
    public static SocketsHttpHandler CreateSocketsHttpHandler() =>
        new()
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 4,
            AutomaticDecompression = DecompressionMethods.None
        };
}
