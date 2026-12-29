using System.Net;

namespace ZipStream.Tests.TestInfrastructure.Http;

/// <summary>
/// Verifies that <see cref="HttpClient"/> uses <see cref="HttpCompletionOption.ResponseHeadersRead"/>
/// by ensuring <see cref="HttpContent.SerializeToStreamAsync"/> (invoked by <c>LoadIntoBufferAsync</c>
/// under <c>ResponseContentRead</c>) is never triggered.
/// </summary>
/// <remarks>
/// Because <c>HttpClient.SendAsync(HttpRequestMessage, HttpCompletionOption, CancellationToken)</c>
/// is non-virtual, this check relies on the .NET 8+ <see cref="HttpClient"/> buffering behavior.
/// </remarks>
internal sealed class NonBufferedStreamHandler(HttpMessageHandler innerHandler)
    : DelegatingHandler(innerHandler)
{
    public int BufferedByHttpClientCount { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var innerStream = await response.Content.ReadAsStreamAsync(cancellationToken);

        var wrappedContent = new TrackingStreamContent(innerStream, () => BufferedByHttpClientCount++);

        foreach (var header in response.Content.Headers)
        {
            wrappedContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        response.Content = wrappedContent;
        return response;
    }

    private sealed class TrackingStreamContent(Stream stream, Action onBuffered) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);

        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context)
        {
            onBuffered();
            return stream.CopyToAsync(target);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = stream.Length;
            return true;
        }
    }
}
