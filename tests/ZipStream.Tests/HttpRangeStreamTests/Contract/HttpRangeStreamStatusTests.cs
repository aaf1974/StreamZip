using ZipStream.Testing;
using ZipStream.Tests.TestData;

namespace ZipStream.Tests.HttpRangeStreamTests.Contract;

public sealed class HttpRangeStreamStatusTests
{
    [Fact]
    public async Task FirstRequest_200_OK_TransitionsToFallback()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);

            var actual = new byte[TestFiles.FileBytes.Length];
            var firstRead = await stream.ReadAsync(actual.AsMemory(0, 5));
            var secondRead = await stream.ReadAsync(actual.AsMemory(5));
            var eofRead = await stream.ReadAsync(new byte[1]);

            Assert.Equal(5, firstRead);
            Assert.Equal(TestFiles.FileBytes.Length - 5, secondRead);
            Assert.Equal(0, eofRead);
            Assert.Equal(TestFiles.FileBytes, actual);
            Assert.Equal(1, server.Requests);
        }
    }

    [Fact]
    public async Task MidSession_200_OK_ThrowsRemoteFileChangedException()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxRetries = 1 });

        await using (stream)
        {
            Assert.False(file.DownloadedWholeFile);
            server.SimulateFileChange();

            _ = await Assert.ThrowsAsync<RemoteFileChangedException>(async () =>
                await stream.ReadAsync(new byte[4]));

            Assert.Equal(2, server.Requests);
        }
    }

    [Fact]
    public async Task MidSession_206_OK_Continues()
    {
        using var server = new StubZipServer(TestFiles.FileBytes);
        using var client = new HttpClient(server);
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4 });

        await using (stream)
        {
            Assert.False(file.DownloadedWholeFile);

            var actual = new byte[4];
            var read = await stream.ReadAsync(actual);

            Assert.Equal(4, read);
            Assert.Equal(TestFiles.FileBytes[..4], actual);
            Assert.Equal(2, server.Requests);
            Assert.Equal("bytes=0-3", server.HeaderLog[1].Range);
        }
    }

    [Fact]
    public async Task Fallback_DownloadedWholeFile_IsTrue()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(TestFiles.FileBytes.Length, file.Length);
        }
    }

    [Fact]
    public async Task Fallback_NoAdditionalHttpRequests()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length });

        await using (stream)
        {
            var buffer = new byte[3];
            var totalRead = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    break;

                totalRead += read;
            }

            Assert.Equal(TestFiles.FileBytes.Length, totalRead);
            Assert.Equal(1, server.Requests);
        }
    }

    [Fact]
    public async Task Fallback_RejectsBodyLargerThanMaxBufferLength()
    {
        using var server = new StubZipServer(TestFiles.FileBytes) { SupportRanges = false };
        using var client = new HttpClient(server);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeStream.CreateAsync(
                client,
                TestFiles.FileUri,
                new RemoteZipOptions { TailSize = 4, MaxBufferLength = TestFiles.FileBytes.Length - 1 }));

        Assert.Contains("MaxBufferLength", exception.Message);
        Assert.Equal(1, server.Requests);
    }
}
