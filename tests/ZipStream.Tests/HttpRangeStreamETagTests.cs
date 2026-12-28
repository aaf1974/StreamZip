using System.Net.Http.Headers;
using ZipStream.Testing;

namespace ZipStream.Tests;

public sealed class HttpRangeStreamETagTests
{
    private static readonly Uri FileUri = new("https://example.test/archive.zip");
    private static readonly byte[] FileBytes =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160];

    [Fact(DisplayName = "The initial Range request does not contain If-Range")]
    public async Task FirstRequest_NoIfRangeHeader()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        var (stream, _) = await CreateStreamAsync(client);
        await using (stream)
        {
            Assert.Single(server.HeaderLog);
            Assert.Null(server.HeaderLog[0].IfRange);
        }
    }

    [Fact(DisplayName = "Subsequent Range requests use the initial ETag in If-Range")]
    public async Task SubsequentRequests_HaveIfRangeHeader()
    {
        using var server = new StubZipServer(FileBytes)
        {
            LastModified = new DateTimeOffset(2025, 2, 3, 4, 5, 6, TimeSpan.Zero)
        };
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            Assert.Equal("\"stub-v1\"", file.ETag);
            Assert.Equal(server.LastModified, file.LastModified);

            var buffer = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(buffer));

            Assert.Equal(2, server.HeaderLog.Count);
            Assert.Null(server.HeaderLog[0].IfRange);
            Assert.Equal(file.ETag, server.HeaderLog[1].IfRange);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
        }
    }

    [Fact(DisplayName = "A changed response ETag throws RemoteFileChangedException")]
    public async Task ETagChangedMidSession_ThrowsRemoteFileChangedException()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            var originalETag = file.ETag;
            Assert.Equal("\"stub-v1\"", originalETag);

            server.SimulateETagChange();

            await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(2, server.HeaderLog.Count);
            Assert.Equal(originalETag, server.HeaderLog[1].IfRange);
        }
    }

    [Fact(DisplayName = "A subsequent response without ETag is not treated as an ETag mismatch")]
    public async Task MissingResponseETag_DoesNotTriggerMismatch()
    {
        using var server = new StubZipServer(FileBytes);
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            var initialETag = file.ETag;
            server.ExposeETag = false;

            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal(initialETag, server.HeaderLog[1].IfRange);
        }
    }

    [Fact(DisplayName = "Last-Modified is used as If-Range when the initial response has no ETag")]
    public async Task LastModified_UsedAsFallback()
    {
        var lastModified = new DateTimeOffset(2025, 2, 3, 4, 5, 6, TimeSpan.Zero);
        using var server = new StubZipServer(FileBytes)
        {
            ExposeETag = false,
            LastModified = lastModified
        };
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            Assert.Null(file.ETag);
            Assert.Equal(lastModified, file.LastModified);

            Assert.Equal(4, await stream.ReadAsync(new byte[4]));

            Assert.Null(server.HeaderLog[0].IfRange);
            Assert.Equal(
                new RangeConditionHeaderValue(lastModified).ToString(),
                server.HeaderLog[1].IfRange);
        }
    }

    [Fact(DisplayName = "Last-Modified comparison ignores sub-second differences")]
    public async Task LastModified_ComparedWithSecondPrecision()
    {
        var initial = new DateTimeOffset(2025, 2, 3, 4, 5, 6, 100, TimeSpan.Zero);
        using var server = new StubZipServer(FileBytes)
        {
            ExposeETag = false,
            LastModified = initial
        };
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            Assert.Null(file.ETag);
            server.LastModified = initial.AddMilliseconds(700);

            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal(2, server.HeaderLog.Count);
            Assert.Equal(
                new RangeConditionHeaderValue(initial).ToString(),
                server.HeaderLog[1].IfRange);
        }
    }

    [Fact(DisplayName = "No ETag or Last-Modified means no If-Range header and no validator check")]
    public async Task NoETagOnServer_NoIfRangeSent()
    {
        using var server = new StubZipServer(FileBytes)
        {
            ExposeETag = false
        };
        using var client = new HttpClient(server);

        var (stream, file) = await CreateStreamAsync(client);
        await using (stream)
        {
            Assert.Null(file.ETag);
            Assert.Null(file.LastModified);

            var buffer = new byte[4];
            var read = await stream.ReadAsync(buffer);

            Assert.Equal(4, read);
            Assert.Equal(FileBytes[..4], buffer);
            Assert.Equal(2, server.HeaderLog.Count);
            Assert.All(server.HeaderLog, request => Assert.Null(request.IfRange));
        }
    }

    private static Task<(HttpRangeStream Stream, IRemoteFile File)> CreateStreamAsync(HttpClient client) =>
        HttpRangeStream.CreateAsync(
            client,
            FileUri,
            new RemoteZipOptions
            {
                TailSize = 4,
                MaxRetries = 0
            });
}
