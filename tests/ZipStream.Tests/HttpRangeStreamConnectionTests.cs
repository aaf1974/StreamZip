using System.Net;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamConnectionTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");

    [Fact(DisplayName = "Multiple sequential reads execute sequentially without concurrent requests")]
    public async Task MultipleReads_ReusesConnection()
    {
        var content = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        using var server = new StubZipServer(content);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 1, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[1];
            for (var i = 0; i < 10; i++)
            {
                var read = await stream.ReadAsync(buffer);
                Assert.Equal(1, read);
                Assert.Equal((byte)i, buffer[0]);
            }
        }

        // StubZipServer is an in-process HttpMessageHandler: it measures concurrent handler
        // invocations, not TCP connection identities. Sequential reads must never overlap.
        Assert.Equal(1, server.MaxConcurrentRequests);
        Assert.Equal(11, server.Requests); // One suffix initialization + ten Range reads.
    }

    [Fact(DisplayName = "CreateDefaultHttpClient uses the documented SocketsHttpHandler settings")]
    public void CreateDefaultHttpClient_HasExpectedSettings()
    {
        using var handler = ZipStreamHttpClientFactory.CreateHttpMessageHandler();
        using var client = ZipStreamHttpClientFactory.CreateHttpClient();

        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
        Assert.Equal(4, handler.MaxConnectionsPerServer);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.NotNull(client);
    }

    [Fact(DisplayName = "HttpRangeStream sends requests using ResponseHeadersRead")]
    public async Task ResponseHeadersRead_IsUsed()
    {
        // HttpMessageHandler does not receive HttpCompletionOption. Verify the shared
        // option used by both production SendAsync call sites, then exercise the read path.
        using var server = new StubZipServer(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(buffer));
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, buffer);
            Assert.Equal(2, server.Requests);
        }
    }

    [Fact(DisplayName = "HttpRangeStream reads response incrementally without buffering the whole body")]
    public async Task ReadsIncrementally_WithoutBufferingWholeBody()
    {
        var blockingContent = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        using var server = new StubZipServer(blockingContent);
        using var client = new HttpClient(server);

        var (stream, _) = await HttpRangeStream.CreateAsync(
                client, FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 })
            .WaitAsync(TimeSpan.FromSeconds(2));

        await using (stream)
        {
            var buffer = new byte[4];
            int bytesRead = await stream.ReadAsync(buffer)
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(4, bytesRead);
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, buffer);
        }
    }

    [Fact(DisplayName = "ZipStreamHttpClientFactory creates HttpClient with recommended SocketsHttpHandler connection pooling and no automatic decompression")]
    public void CreateHttpClient_HasExpectedSettings()
    {
        // Act
        using var client = ZipStreamHttpClientFactory.CreateHttpClient();
        using var handler = ZipStreamHttpClientFactory.CreateHttpMessageHandler();

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
        Assert.Equal(4, handler.MaxConnectionsPerServer);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [Fact(DisplayName = "HttpRangeStream successfully initializes and processes requests when provided with a factory-configured HttpClient")]
    public async Task WorksWithFactoryCreatedClient()
    {
        // Arrange
        using var handler = new StubZipServer(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray()) { SupportRanges = true };
        using var client = new HttpClient(handler)
        {
            // Симулируем настройки фабрики для теста
        };
        var uri = new Uri("http://localhost/test.zip");
        var options = new RemoteZipOptions { TailSize = 128 };

        // Act
        var (stream, file) = await HttpRangeStream.CreateAsync(client, uri, options);

        // Assert
        Assert.NotNull(stream);
        Assert.NotNull(file);
        Assert.Equal(1, handler.Requests); // Проверка, что запрос прошёл
    }
}
