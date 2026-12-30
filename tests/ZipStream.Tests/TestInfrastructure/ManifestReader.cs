using System.Text.Json;

namespace ZipStream.Tests.TestInfrastructure;

internal static class ManifestReader
{
    internal static async Task<(uint OffsetOfCD, uint SizeOfCD, ushort CommentLength, string FixturePath)> ReadManifestEntry(string fixtureName)
    {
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

        var fixturePath = Path.Combine(
            fixturesDirectory,
            fixtureName);

        var expectedCommentLength = archiveManifest
            .GetProperty("comment_length")
            .GetUInt16();

        return (expectedOffsetOfCD, expectedSizeOfCD, expectedCommentLength, fixturePath);
    }
}
