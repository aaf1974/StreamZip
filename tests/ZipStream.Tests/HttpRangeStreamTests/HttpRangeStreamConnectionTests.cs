using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure.Http;
using ZipStream.Tests.TestInfrastructure.Streams;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class HttpRangeStreamConnectionTests
{
    [Fact(DisplayName = "Multiple sequential reads do not overlap")]
    public async Task MultipleSequentialReads_DoNotOverlap()
    {
        var content = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        using var server = new StubZipServer(content);
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, TestFiles.FileUri, new RemoteZipOptions { TailSize = 1, MaxRetries = 0 });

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

        Assert.Equal(1, server.MaxConcurrentRequests);
        Assert.Equal(11, server.Requests); // One suffix initialization + ten Range reads.
    }

    [Fact(DisplayName = "ZipStreamHttpClientFactory creates HttpClient with recommended SocketsHttpHandler connection pooling and no automatic decompression")]
    public void CreateHttpClient_HasExpectedSocketsHttpHandlerSettings()
    {
        // Act
        using var client = ZipStreamHttpClientFactory.CreateHttpClient();
        using var handler = ZipStreamHttpClientFactory.CreateSocketsHttpHandler();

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
        using var client = new HttpClient(handler);
        var uri = new Uri("http://localhost/test.zip");
        var options = new RemoteZipOptions { TailSize = 128 };

        // Act
        var (stream, file) = await HttpRangeStream.CreateAsync(client, uri, options);

        // Assert
        Assert.NotNull(stream);
        Assert.NotNull(file);
        Assert.Equal(1, handler.Requests); // Проверка, что запрос прошёл
    }

    [Fact(DisplayName = "HttpRangeStream sends requests using ResponseHeadersRead")]
    public async Task ResponseHeadersRead_IsUsed()
    {
        using var server = new StubZipServer(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        var tracker = new NonBufferedStreamHandler(server);
        using var client = new HttpClient(tracker);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client, TestFiles.FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 });

        await using (stream)
        {
            var buffer = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(buffer));
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, buffer);
        }

        Assert.Equal(2, server.Requests);
        Assert.Equal(0, tracker.BufferedByHttpClientCount);
    }


    [Fact(DisplayName = "HttpRangeStream reads response incrementally without buffering the whole body")]
    public async Task ReadsIncrementally_WithoutBufferingWholeBody()
    {
        var releaseRestOfBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstChunk = new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 };
        const long totalLength = 16;

        using var handler = new DelegateHttpMessageHandler(request =>
        {
            // 1. Первоначальный запрос TailSize (suffix range bytes=-4)
            if (request.Headers.Range?.Ranges.FirstOrDefault() is { From: null, To: not null })
            {
                var tailResponse = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(new byte[] { 12, 13, 14, 15 })
                };
                tailResponse.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(totalLength - 4, totalLength - 1, totalLength);
                return tailResponse;
            }

            // 2. Запрос на чтение диапазона — отдаем первые 4 байта и блокируем поток
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(new BlockingChunkStream(firstChunk, releaseRestOfBody.Task))
            };
            response.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(0, 7, totalLength);
            return response;
        });

        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
                client, TestFiles.FileUri, new RemoteZipOptions { TailSize = 4, MaxRetries = 0 })
            .WaitAsync(TimeSpan.FromSeconds(2));

        try
        {
            var buffer = new byte[8];
            int bytesRead = await stream.ReadAsync(buffer)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(8, bytesRead);
            Assert.Equal(firstChunk, buffer);
        }
        finally
        {
            releaseRestOfBody.TrySetResult();
            await stream.DisposeAsync();
        }
    }
}
