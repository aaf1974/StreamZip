
using System.Net;
using System.Net.Http.Headers;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure.Http;

namespace ZipStream.Tests.HttpRangeStreamTests.Reading;

public sealed class HttpRangeStreamReadRangeAsyncTests
{
    [Fact(DisplayName = "ReadRangeAsync reads the exact requested byte range")]
    public async Task ReadRangeAsync_ReadsExactRequestedRange()
    {
        // Arrange
        var requests = new List<string>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests.Add(request.Headers.Range?.ToString() ?? string.Empty);

            return Task.FromResult(requests.Count == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(2, 4, 10, [3, 4, 5]));
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[3];

            // Act
            await stream.ReadRangeAsync(2, buffer);

            // Assert
            Assert.Equal(new byte[] { 3, 4, 5 }, buffer);
            Assert.Equal("bytes=2-4", requests[1]);
            Assert.Equal(2, requests.Count);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync does not change the sequential read position")]
    public async Task ReadRangeAsync_DoesNotChangeSequentialPosition()
    {
        // Arrange
        var requests = new List<string>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests.Add(request.Headers.Range?.ToString() ?? string.Empty);

            return Task.FromResult(requests.Count switch
            {
                1 => CreatePartialResponse(8, 9, 10, [8, 9]),
                2 => CreatePartialResponse(4, 5, 10, [5, 6]),
                3 => CreatePartialResponse(0, 1, 10, [1, 2]),
                _ => throw new InvalidOperationException(
                    $"Unexpected request number: {requests.Count}.")
            });
        });

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var rangeBuffer = new byte[2];
            var sequentialBuffer = new byte[2];

            // Act
            await stream.ReadRangeAsync(4, rangeBuffer);
            var bytesRead = await stream.ReadAsync(sequentialBuffer);

            // Assert
            Assert.Equal(new byte[] { 5, 6 }, rangeBuffer);
            Assert.Equal(2, bytesRead);
            Assert.Equal(new byte[] { 1, 2 }, sequentialBuffer);
            Assert.Equal(
                new[] { "bytes=-128", "bytes=4-5", "bytes=0-1" },
                requests);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync reads from fallback buffer without another HTTP request")]
    public async Task ReadRangeAsync_ReadsFromFallbackBuffer()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([10, 20, 30, 40])
            }));

        using var client = new HttpClient(handler);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { MaxBufferLength = 16 });

        await using (stream)
        {
            var buffer = new byte[2];

            // Act
            await stream.ReadRangeAsync(1, buffer);

            // Assert
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(new byte[] { 20, 30 }, buffer);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync throws InvalidDataException when the HTTP response is shorter than requested")]
    public async Task ReadRangeAsync_ThrowsInvalidDataException_WhenResponseIsShort()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, callNumber) =>
            Task.FromResult(callNumber == 1
                ? CreatePartialResponse(8, 9, 10, [8, 9])
                : CreatePartialResponse(2, 4, 10, [3, 4])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[3];

            // Act
            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => stream.ReadRangeAsync(2, buffer).AsTask());

            // Assert
            Assert.Contains(
                "The HTTP Range response body for bytes",
                exception.Message,
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, handler.CallCount);
        }
    }

    [Theory(DisplayName = "ReadRangeAsync rejects invalid absolute ranges")]
    [InlineData(-1, 1)]
    [InlineData(9, 2)]
    public async Task ReadRangeAsync_ThrowsForInvalidRange(
        long from,
        int destinationLength)
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0, 1, 2, 3, 4, 5, 6, 7, 8, 9])
            }));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[destinationLength];

            // Act
            var action = () => stream.ReadRangeAsync(from, buffer).AsTask();

            // Assert
            if (from < 0)
            {
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(action);
            }
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(action);
            }

            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync throws InvalidDataException when the HTTP range end overflows")]
    public async Task ReadRangeAsync_ThrowsInvalidDataException_WhenRangeEndOverflows()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponseWithoutTotal(8, 9, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            var buffer = new byte[4];

            // Act
            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => stream.ReadRangeAsync(long.MaxValue - 1, buffer).AsTask());

            // Assert
            Assert.Contains("overflowed", exception.Message);
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync does not send an HTTP request for an empty destination")]
    public async Task ReadRangeAsync_DoesNotSendRequest_WhenDestinationIsEmpty()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        {
            // Act
            await stream.ReadRangeAsync(0, Memory<byte>.Empty);

            // Assert
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync observes cancellation before sending an HTTP request")]
    public async Task ReadRangeAsync_ThrowsOperationCanceledException_WhenAlreadyCanceled()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        await using (stream)
        using (var cancellation = new CancellationTokenSource())
        {
            var buffer = new byte[2];
            await cancellation.CancelAsync();

            // Act
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => stream.ReadRangeAsync(
                    0,
                    buffer,
                    cancellation.Token).AsTask());

            // Assert
            Assert.Equal(1, handler.CallCount);
        }
    }

    [Fact(DisplayName = "ReadRangeAsync throws ObjectDisposedException after stream disposal")]
    public async Task ReadRangeAsync_ThrowsObjectDisposedException_WhenStreamIsDisposed()
    {
        // Arrange
        var handler = new StubCallCountHttpMessageHandler((_, _) =>
            Task.FromResult(CreatePartialResponse(8, 9, 10, [8, 9])));

        using var client = new HttpClient(handler);
        var (stream, _) = await CreateInitializedStreamAsync(client);

        var buffer = new byte[2];
        await stream.DisposeAsync();

        // Act
        var exception = await Assert.ThrowsAsync<ObjectDisposedException>(
            () => stream.ReadRangeAsync(0, buffer).AsTask());

        // Assert
        Assert.Equal(typeof(HttpRangeStream).FullName, exception.ObjectName);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact(DisplayName = "ReadAsync throws IOException when the HTTP range response body ends prematurely")]
    public async Task ReadAsync_ThrowsIOException_WhenResponseBodyIsTruncated()
    {
        // Arrange
        var fullArchive = new byte[256 * 1024];
        Random.Shared.NextBytes(fullArchive);

        var handler = new StubZipServer(fullArchive);
        using var client = new HttpClient(handler);

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 64 * 1024,
                MaxRetries = 0
            });

        handler.SimulateRangeResponseTruncation(bytesToServe: 1024);

        // Act / Assert
        await using (stream)
        {
            var buffer = new byte[64 * 1024];
            await Assert.ThrowsAnyAsync<IOException>(() =>
                stream.ReadAsync(buffer).AsTask());
        }
    }


    private static Task<(HttpRangeStream Stream, IRemoteFile File)>
        CreateInitializedStreamAsync(HttpClient client) =>
        HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 128,
                MaxRetries = 0
            });

    private static HttpResponseMessage CreatePartialResponse(
        long from,
        long to,
        long totalLength,
        byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body)
        };

        response.Content.Headers.ContentRange =
            new ContentRangeHeaderValue(from, to, totalLength);

        return response;
    }

    private static HttpResponseMessage CreatePartialResponseWithoutTotal(
        long from,
        long to,
        byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body)
        };

        response.Content.Headers.ContentRange =
            new ContentRangeHeaderValue(from, to);

        return response;
    }
}
