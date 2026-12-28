using System.Buffers.Binary;
using System.Diagnostics;
using ZipStream.Testing;

namespace ZipStream.Tests.HttpRangeStreamTests;

public sealed class KestrelZipServerIntegrationTests
{
    [Fact(DisplayName = "CreateAsync reads the ZIP tail from Kestrel when TailSize covers EOCD and maximum comment")]
    public async Task CreateAsync_ReadsZipTail_AndTailSizeIsSufficient()
    {
        var archivePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "comment-64k.zip");
        var archive = await File.ReadAllBytesAsync(archivePath);
        const int eocdLength = 22;
        const int maximumCommentLength = ushort.MaxValue;
        const int requiredTailSize = eocdLength + maximumCommentLength;
        var expectedTailStart = archive.Length - requiredTailSize;

        await using var server = await KestrelZipServer.StartAsync(archive);
        using var client = new HttpClient();

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            new RemoteZipOptions
            {
                TailSize = requiredTailSize,
                MaxBufferLength = 1024 * 1024, // 1 MiB
                MaxRetries = 0
            });

        await using (stream)
        {
            // Length is intentionally unknown for an initial 206 response.
            Assert.Null(file.Length);
            Assert.False(file.DownloadedWholeFile);
            Assert.Equal(1, server.Requests);
            await WaitForBytesServedAsync(server, requiredTailSize);

            // Read the prefix first. The suffix requested by CreateAsync remains cached
            // and is then returned without another HTTP request.
            var prefix = new byte[expectedTailStart];
            var prefixRead = await stream.ReadAsync(prefix);
            Assert.Equal(prefix.Length, prefixRead);
            Assert.Equal(2, server.Requests);

            var tail = new byte[requiredTailSize];
            var tailRead = await stream.ReadAsync(tail);
            Assert.Equal(requiredTailSize, tailRead);
            Assert.Equal(archive.AsSpan(expectedTailStart).ToArray(), tail);

            // Validate that the cached tail contains the EOCD record and its complete comment.
            var eocdOffset = FindEocdOffset(tail);
            Assert.True(eocdOffset >= 0, "EOCD record was not found in the cached tail.");
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
                tail.AsSpan(eocdOffset + 20, sizeof(ushort)));
            Assert.Equal(maximumCommentLength, commentLength);
            Assert.Equal(tail.Length, eocdOffset + eocdLength + commentLength);

            Assert.Equal(2, server.Requests);
            await WaitForBytesServedAsync(server, archive.LongLength);
        }
    }

    [Fact(DisplayName = "ReadAsync detects an ETag change from the Kestrel server")]
    public async Task ReadAsync_ThrowsRemoteFileChangedException_WhenKestrelChangesETag()
    {
        byte[] archive = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];
        const int tailSize = 4;

        await using var server = await KestrelZipServer.StartAsync(archive);
        using var client = new HttpClient();
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            new RemoteZipOptions { TailSize = tailSize, MaxRetries = 0 });

        await using (stream)
        {
            Assert.Equal("\"kestrel-v1\"", file.ETag);

            server.SimulateETagChange();

            var destination = Enumerable.Repeat((byte)0xCC, tailSize).ToArray();
            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(destination));

            Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC, 0xCC }, destination);
            Assert.Equal(2, server.Requests);
            await WaitForBytesServedAsync(server, archive.Length + tailSize);
        }
    }

    [Fact(DisplayName = "ReadAsync detects a truncated Range response from the Kestrel server")]
    public async Task ReadAsync_ThrowsWhenKestrelTruncatesRangeResponse()
    {
        byte[] archive = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];
        const int tailSize = 4;

        await using var server = await KestrelZipServer.StartAsync(archive);
        using var client = new HttpClient();
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            new RemoteZipOptions { TailSize = tailSize, MaxRetries = 0 });

        await using (stream)
        {
            server.SimulateRangeResponseTruncation(bytesToServe: 2);

            var destination = Enumerable.Repeat((byte)0xCC, tailSize).ToArray();
            var exception = await Record.ExceptionAsync(async () =>
                await stream.ReadAsync(destination));

            Assert.NotNull(exception);
            Assert.True(
                exception is IOException or HttpRequestException,
                $"Expected an I/O failure caused by the truncated HTTP body, but received {exception.GetType().FullName}.");

            //Assert.Equal(new byte[] { archive[0], archive[1], 0xCC, 0xCC }, destination);
            // Kestrel may abort the connection before any buffered response bytes
            // reach the client. Only the successfully received prefix is guaranteed.
            var receivedBytes = 0;
            while (receivedBytes < destination.Length
                   && destination[receivedBytes] == archive[receivedBytes])
            {
                receivedBytes++;
            }

            Assert.InRange(receivedBytes, 0, 2);

            var expectedDestination = Enumerable.Repeat((byte)0xCC, tailSize).ToArray();
            archive.AsSpan(0, receivedBytes).CopyTo(expectedDestination);
            Assert.Equal(expectedDestination, destination);

            Assert.Equal(2, server.Requests);
            await WaitForBytesServedAsync(server, tailSize + 2);
        }
    }

    private static async Task WaitForBytesServedAsync(KestrelZipServer server, long expectedBytes)
    {
        var timeout = Stopwatch.StartNew();
        while (server.BytesServed < expectedBytes)
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(10))
            {
                Assert.True(
                    server.BytesServed >= expectedBytes,
                    $"Timed out waiting for Kestrel to account for {expectedBytes} bytes. Actual: {server.BytesServed}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        Assert.True(
            server.BytesServed >= expectedBytes,
            $"Expected at least {expectedBytes} bytes to be served, but actual count was {server.BytesServed}.");
    }

    private static int FindEocdOffset(byte[] data)
    {
        // EOCD must be followed by a comment of at most 65,535 bytes.
        var minimumOffset = Math.Max(0, data.Length - (22 + ushort.MaxValue));
        for (var offset = data.Length - 22; offset >= minimumOffset; offset--)
        {
            if (data[offset] == 0x50
                && data[offset + 1] == 0x4B
                && data[offset + 2] == 0x05
                && data[offset + 3] == 0x06)
            {
                var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
                    data.AsSpan(offset + 20, sizeof(ushort)));
                if (offset + 22 + commentLength == data.Length)
                    return offset;
            }
        }

        return -1;
    }
}
