using System.Text.Json;
using Xunit.Abstractions;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.Integration;

[Trait(TestTraits.Category, TestTraits.Integration)]
[Trait(TestTraits.Area, TestTraits.EocfLocator)]
public sealed class EndOfCentralDirectoryLocatorIntegrationTests(ITestOutputHelper output)
{
    [Theory(DisplayName = "LocateAsync extracts EOCD values from MVP ZIP fixtures")]
    [InlineData("ordinary-stored.zip")]
    [InlineData("ordinary-deflate.zip")]
    [InlineData("comment-64k.zip")]
    public async Task LocateAsync_ReturnsEocdValuesFromFixture(string fixtureName)
    {
        // Arrange
        var fixturesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");

        var manifestPath = Path.Combine(fixturesDirectory, "manifest.json");

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));

        var archiveManifest = manifest.RootElement
            .GetProperty("archives")
            .EnumerateArray()
            .Single(archive =>
                archive.GetProperty("file").GetString() == fixtureName);

        var expectedOffsetOfCD = archiveManifest
            .GetProperty("OffsetOfCD")
            .GetUInt32();

        var expectedSizeOfCD = archiveManifest
            .GetProperty("SizeOfCD")
            .GetUInt32();

        var expectedCommentLength = archiveManifest
            .GetProperty("comment_length")
            .GetUInt16();

        var fixturePath = Path.Combine(fixturesDirectory, fixtureName);

        var archiveBytes = await File.ReadAllBytesAsync(fixturePath);

        using var server = new StubZipServer(archiveBytes);
        using var client = new HttpClient(server);

        // Act
        var result = await EndOfCentralDirectoryLocator.LocateAsync(client, TestFiles.FileUri);

        // Assert
        Assert.Equal(expectedOffsetOfCD, result.OffsetOfCD);
        Assert.Equal(expectedSizeOfCD, result.SizeOfCD);
        Assert.Equal(expectedCommentLength, result.CommentLength);

        Assert.Equal(1, server.Requests);
        Assert.Equal("bytes=-131072", server.HeaderLog[0].Range);
    }

    [Fact(DisplayName = "Should locate EOCD in full buffer when server does not support Range")]
    public async Task LocateAsync_ReturnsEocdValues_WhenServerDoesNotSupportRanges()
    {
        // Arrange
        var fixturesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");

        var manifestPath = Path.Combine(fixturesDirectory, "manifest.json");

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));

        var archiveManifest = manifest.RootElement
            .GetProperty("archives")
            .EnumerateArray()
            .Single(archive =>
                archive.GetProperty("file").GetString() == "ordinary-stored.zip");

        var expectedOffsetOfCD = archiveManifest
            .GetProperty("OffsetOfCD")
            .GetUInt32();

        var expectedSizeOfCD = archiveManifest
            .GetProperty("SizeOfCD")
            .GetUInt32();

        var expectedCommentLength = archiveManifest
            .GetProperty("comment_length")
            .GetUInt16();

        var fixturePath = Path.Combine(
            fixturesDirectory,
            "ordinary-stored.zip");

        var archiveBytes = await File.ReadAllBytesAsync(fixturePath);

        using var server = new StubZipServer(archiveBytes)
        {
            SupportRanges = false
        };

        using var client = new HttpClient(server);

        var options = new RemoteZipOptions
        {
            TailSize = 128 * 1024
        };

        // Act
        var (stream, file) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            options);

        await using (stream)
        {
            var result = EndOfCentralDirectoryLocator.Locate(
                stream.FallbackCache.Span);

            // Assert
            Assert.True(file.DownloadedWholeFile);
            Assert.Equal(expectedOffsetOfCD, result.OffsetOfCD);
            Assert.Equal(expectedSizeOfCD, result.SizeOfCD);
            Assert.Equal(expectedCommentLength, result.CommentLength);
        }
    }

    [Fact(DisplayName = "Should locate EOCD when Content-Range is hidden (CORS mode)")]
    public async Task LocateAsync_ReturnsEocdValues_WhenContentRangeIsHidden()
    {
        // Arrange
        var fixturesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");

        var manifestPath = Path.Combine(fixturesDirectory, "manifest.json");

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));

        var archiveManifest = manifest.RootElement
            .GetProperty("archives")
            .EnumerateArray()
            .Single(archive =>
                archive.GetProperty("file").GetString() == "ordinary-stored.zip");

        var expectedOffsetOfCD = archiveManifest
            .GetProperty("OffsetOfCD")
            .GetUInt32();

        var expectedSizeOfCD = archiveManifest
            .GetProperty("SizeOfCD")
            .GetUInt32();

        var fixturePath = Path.Combine(
            fixturesDirectory,
            "ordinary-stored.zip");

        var archiveBytes = await File.ReadAllBytesAsync(fixturePath);

        using var server = new StubZipServer(archiveBytes)
        {
            ExposeContentRange = false
        };

        using var client = new HttpClient(server);

        var options = new RemoteZipOptions
        {
            TailSize = 128 * 1024
        };

        // Act
        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            options);

        await using (stream)
        {
            var result = EndOfCentralDirectoryLocator.Locate(stream.InitialRangeCache.Span);

            // Assert
            Assert.Equal(-1, stream.InitialRangeStart);
            Assert.Equal(expectedOffsetOfCD, result.OffsetOfCD);
            Assert.Equal(expectedSizeOfCD, result.SizeOfCD);

            output.WriteLine("EOCD found");
            output.WriteLine($"OffsetOfCD: {result.OffsetOfCD}");
            output.WriteLine($"SizeOfCD: {result.SizeOfCD}");
            output.WriteLine($"CommentLength: {result.CommentLength}");
        }
    }
}
