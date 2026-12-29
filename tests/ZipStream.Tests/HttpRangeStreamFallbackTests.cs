using System.Net;
using System.Net.Http;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamFallbackTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];

    [Fact]
    public async Task Fallback_SmallFile_BuffersEntirely()
    {
        using var server = new StubZipServer(FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client, FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = FileBytes.Length });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(FileBytes.Length, file.Length);
            Assert.Equal(FileBytes, stream.FallbackCache.ToArray());
            Assert.Equal(1, server.Requests);
        }
    }

    [Fact]
    public async Task Fallback_ExceedsMaxBufferLength_WithContentLength_ThrowsInvalidData()
    {
        var content = new TrackingContent(FileBytes, exposeLength: true);
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri,
                new RemoteZipOptions { MaxBufferLength = FileBytes.Length - 1 }));

        Assert.Contains("MaxBufferLength", exception.Message);
        Assert.Equal(0, content.StreamOpenCount);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Fallback_ExceedsMaxBufferLength_WithoutContentLength_ThrowsInvalidData()
    {
        var body = new NonSeekableReadStream(FileBytes);
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri,
                new RemoteZipOptions { MaxBufferLength = FileBytes.Length - 1 }));

        Assert.Contains("MaxBufferLength", exception.Message);
        // The stream must have been opened and read (at least MaxBufferLength bytes,
        // plus one probe byte to detect the overflow). This guards against a regression
        // where the exception is thrown before any body read.
        Assert.True(body.BytesRead > FileBytes.Length - 1,
            $"Expected the body to be read up to MaxBufferLength + probe, but BytesRead was {body.BytesRead}.");
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Fallback_ReadAsync_ReturnsZeroAtEndOfBuffer()
    {
        using var server = new StubZipServer(FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = FileBytes.Length });

        await using (stream)
        {
            var destination = new byte[FileBytes.Length + 1];
            Assert.Equal(FileBytes.Length, await stream.ReadAsync(destination));
            Assert.Equal(0, await stream.ReadAsync(destination));
        }
    }

    [Fact]
    public async Task CreateAsync_InvalidMaxBufferLength_ThrowsArgumentOutOfRangeException()
    {
        await AssertInvalidMaxBufferLengthAsync(-1);
    }

    [Fact]
    public async Task CreateAsync_MaxBufferLengthZero_ThrowsArgumentOutOfRangeException()
    {
        await AssertInvalidMaxBufferLengthAsync(0);
    }

    [Fact]
    public async Task CreateAsync_MaxBufferLengthExceedsIntMax_ThrowsArgumentOutOfRangeException()
    {
        await AssertInvalidMaxBufferLengthAsync((long)int.MaxValue + 1);
    }

    private static async Task AssertInvalidMaxBufferLengthAsync(long maxBufferLength)
    {
        using var handler = new SingleResponseHandler(() =>
            new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            HttpRangeStream.CreateAsync(
                client, FileUri,
                new RemoteZipOptions { MaxBufferLength = maxBufferLength }));

        Assert.Equal(0, handler.CallCount);
    }

    private sealed class SingleResponseHandler(Func<HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(responseFactory());
        }
    }

    private sealed class TrackingContent(byte[] bytes, bool exposeLength) : HttpContent
    {
        public int StreamOpenCount { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = exposeLength ? bytes.Length : 0;
            return exposeLength;
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            StreamOpenCount++;
            return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }
    }

    private sealed class NonSeekableReadStream(byte[] bytes) : Stream
    {
        private int _position;

        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> destination,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(destination.Length, bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(destination);
            _position += count;
            BytesRead += count;
            return ValueTask.FromResult(count);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
