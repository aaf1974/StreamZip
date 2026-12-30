using System.Text.Json;
using Xunit.Abstractions;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.Integration;

[Trait(TestTraits.Area, TestTraits.EocdLocator)]
public sealed class EndOfCentralDirectoryLocatorIntegrationTests(ITestOutputHelper output)
{
    [Theory(DisplayName = "LocateAsync extracts EOCD values from MVP ZIP fixtures")]
    [InlineData("ordinary-stored.zip")]
    [InlineData("ordinary-deflate.zip")]
    [InlineData("comment-64k.zip")]
    public async Task LocateAsync_ReturnsEocdValuesFromFixture(string fixtureName)
    {
        // Arrange
        var (expectedOffsetOfCD, expectedSizeOfCD, expectedCommentLength, fixturePath) = await ManifestReader.ReadManifestEntry(fixtureName);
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
        var (expectedOffsetOfCD, expectedSizeOfCD, expectedCommentLength, fixturePath) = await ManifestReader.ReadManifestEntry("ordinary-stored.zip");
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
        var (expectedOffsetOfCD, expectedSizeOfCD, _, fixturePath) = await ManifestReader.ReadManifestEntry("ordinary-stored.zip");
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
