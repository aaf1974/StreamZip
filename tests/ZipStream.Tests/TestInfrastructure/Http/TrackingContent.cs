using System.Net;

namespace ZipStream.Tests.TestInfrastructure.Http;

internal sealed class TrackingContent(byte[] bytes, bool exposeLength) : HttpContent
{
    public int StreamOpenCount { get; private set; }
    public int TryComputeLengthCount { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(bytes).AsTask();

    protected override bool TryComputeLength(out long length)
    {
        TryComputeLengthCount++;
        length = exposeLength ? bytes.Length : 0;
        return exposeLength;
    }

    protected override Task<Stream> CreateContentReadStreamAsync()
    {
        StreamOpenCount++;
        return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }
}
