using System.Net;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamCapabilitiesTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact]
    public async Task Seek_ThrowsNotSupportedException()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        var exception = Assert.Throws<NotSupportedException>(
            () => stream.Seek(0, SeekOrigin.Begin));

        Assert.Contains("does not support seeking", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Position_Get_ThrowsNotSupportedException()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        var exception = Assert.Throws<NotSupportedException>(() => _ = stream.Position);

        Assert.Contains("does not support seeking", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Position_Set_ThrowsNotSupportedException()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        var exception = Assert.Throws<NotSupportedException>(() => stream.Position = 42);

        Assert.Contains("does not support seeking", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetLength_ThrowsNotSupportedException()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        var exception = Assert.Throws<NotSupportedException>(() => stream.SetLength(42));

        Assert.Contains("does not support changing its length", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CanSeek_ReturnsFalse()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        Assert.False(stream.CanSeek);
    }

    [Fact]
    public async Task CanRead_ReturnsTrue()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task CanWrite_ReturnsFalse()
    {
        using var client = CreateClient();
        await using var stream = await CreateStreamAsync(client);

        Assert.False(stream.CanWrite);
    }

    private static HttpClient CreateClient()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            }));
        return new HttpClient(handler);
    }

    private static async Task<HttpRangeStream> CreateStreamAsync(HttpClient client)
    {
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions { MaxBufferLength = 16 });
        return stream;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
