using System.Text.Json;
using ZipStream.Testing;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.Integration;

[Trait(TestTraits.Category, TestTraits.Integration)]
[Trait(TestTraits.Area, TestTraits.EocfLocator)]
public sealed class EndOfCentralDirectoryLocatorKestrelIntegrationTests
{
    [Theory(DisplayName = "Should locate EOCD and return OffsetOfCD/SizeOfCD")]
    [InlineData("ordinary-stored.zip")]
    [InlineData("ordinary-deflate.zip")]
    [InlineData("comment-64k.zip")]
    public async Task LocateAsync_ReturnsExpectedEocdValues(string fixtureName)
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

        var expectedCommentLength = archiveManifest.TryGetProperty(
            "comment_length",
            out var commentLengthElement)
                ? commentLengthElement.GetUInt16()
                : (ushort)0;

        var fixturePath = Path.Combine(fixturesDirectory, fixtureName);
        var archiveBytes = await File.ReadAllBytesAsync(fixturePath);

        await using var server = await KestrelZipServer.StartAsync(archiveBytes);
        using var client = new HttpClient();

        // Act
        var result = await EndOfCentralDirectoryLocator.LocateAsync(
            client,
            server.Address);

        // Assert
        Assert.Equal(expectedOffsetOfCD, result.OffsetOfCD);
        Assert.Equal(expectedSizeOfCD, result.SizeOfCD);
        Assert.Equal(expectedCommentLength, result.CommentLength);
        Assert.Equal(1, server.Requests);
    }
}
