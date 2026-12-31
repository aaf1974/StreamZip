using System.Globalization;
using System.Text.Json;
using ZipStream.Testing;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.Integration;

[Trait(TestTraits.Category, TestTraits.Integration)]
public sealed class ParserKestrelIntegrationTests
{
    [Theory(DisplayName = "ZIP parsers read ordinary archives and match manifest.json")]
    [InlineData("ordinary-stored.zip")]
    [InlineData("ordinary-deflate.zip")]
    [InlineData("comment-64k.zip")]
    public async Task ParseAsync_ReturnsExpectedValues_WhenArchiveIsValid(
        string fixtureName)
    {
        // Arrange
        var manifest = GetArchiveManifest(fixtureName);
        var archive = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName));

        await using var server = await KestrelZipServer.StartAsync(archive);
        using var client = new HttpClient();

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            new RemoteZipOptions { MaxRetries = 0 });

        await using (stream)
        {
            // Act
            var tail = stream.InitialRangeCache;
            var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(
                tail.Span);

            Assert.True(eocdOffset >= 0, "EOCD was not found.");

            var eocd = ZipEndOfCentralDirectory.Parse(
                tail.Span[eocdOffset..]);

            var entries = await CentralDirectoryReader.ReadAsync(
                stream,
                eocd.OffsetOfCD,
                eocd.SizeOfCD,
                eocd.DiskNumber,
                eocd.EntriesOnDisk,
                eocd.EntriesTotal);

            // Assert
            Assert.Equal(manifest.ArchiveSize, archive.LongLength);
            Assert.Equal(manifest.OffsetOfCD, eocd.OffsetOfCD);
            Assert.Equal(manifest.SizeOfCD, eocd.SizeOfCD);
            Assert.Equal(manifest.CommentLength, eocd.CommentLength);
            Assert.Equal(manifest.Entries.Count, entries.Count);

            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var expected = manifest.Entries[index];

                var header = await LocalFileHeaderReader.ReadAsync(
                    stream,
                    entry);

                Assert.Equal(expected.Name, entry.DecodeFileName());
                Assert.Equal(expected.Method, entry.Method);
                Assert.Equal(expected.Crc32, entry.Crc32);
                Assert.Equal(expected.CompressedSize, entry.CompressedSize);
                Assert.Equal(expected.UncompressedSize, entry.UncompressedSize);
                Assert.Equal(expected.LocalHeaderOffset, entry.LocalHeaderOffset);

                Assert.Equal(expected.DataOffset, header.DataOffset);
                Assert.Equal(expected.Crc32, header.Crc32);
                Assert.Equal(expected.CompressedSize, header.CompressedSize);
                Assert.Equal(expected.UncompressedSize, header.UncompressedSize);
            }
        }
    }

    [Fact(DisplayName = "ZIP64 parser resolves ZIP64 extra field values through Kestrel")]
    public async Task ParseAsync_ReturnsExpectedZip64Values_WhenArchiveIsValid()
    {
        // Arrange
        const string fixtureName = "zip64-synthetic.zip";

        var manifest = GetArchiveManifest(fixtureName);
        var archive = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName));

        await using var server = await KestrelZipServer.StartAsync(archive);
        using var client = new HttpClient();

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            new RemoteZipOptions { MaxRetries = 0 });

        await using (stream)
        {
            // Act
            var tail = stream.InitialRangeCache;
            var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(tail.Span);

            Assert.True(eocdOffset >= 0, "EOCD was not found.");

            var locatorOffset = eocdOffset - 20;
            Assert.True(locatorOffset >= 0, "ZIP64 EOCD Locator is missing.");

            var locator = Zip64EndOfCentralDirectoryLocator.Parse(tail.Span.Slice(locatorOffset, 20));

            Assert.True(stream.InitialRangeStart >= 0,
                "Content-Range must be exposed so InitialRangeStart is known.");

            var initialRangeStart = (ulong)stream.InitialRangeStart;
            Assert.True(locator.Zip64EocdOffset >= initialRangeStart,
                "ZIP64 EOCD offset precedes the initial suffix range.");

            var zip64Offset = checked((int)(locator.Zip64EocdOffset - initialRangeStart));

            var zip64Eocd = Zip64EndOfCentralDirectory.Parse(tail.Span[zip64Offset..]);

            var entries = await CentralDirectoryReader.ReadAsync(
                stream,
                zip64Eocd.OffsetOfCD,
                zip64Eocd.SizeOfCD,
                zip64Eocd.DiskNumber,
                zip64Eocd.EntriesOnDisk,
                zip64Eocd.EntriesTotal);

            var entry = Assert.Single(entries);
            var zip64Extra = Zip64ExtraField.Parse(entry);

            // Assert
            Assert.Equal(manifest.ArchiveSize, archive.LongLength);
            Assert.Equal(manifest.Zip64EndOfCentralDirectoryOffset, locator.Zip64EocdOffset);
            Assert.Equal(manifest.OffsetOfCD, zip64Eocd.OffsetOfCD);
            Assert.Equal(manifest.SizeOfCD, zip64Eocd.SizeOfCD);

            var expected = Assert.Single(manifest.Entries);

            Assert.Equal(expected.Name, entry.DecodeFileName());
            Assert.Equal(expected.UncompressedSize, checked((long)zip64Extra.UncompressedSize));
            Assert.Equal(expected.CompressedSize, checked((long)zip64Extra.CompressedSize));
            Assert.Equal(expected.LocalHeaderOffset, checked((long)zip64Extra.LocalHeaderOffset));
        }
    }

    [Fact(DisplayName = "ZIP64 parser resolves ZIP64 extra field values through Kestrel when Content-Range is hidden (CORS)")]
    public async Task ParseAsync_ReturnsExpectedZip64Values_WhenContentRangeIsHidden()
    {
        // Arrange
        const string fixtureName = "zip64-synthetic.zip";

        var manifest = GetArchiveManifest(fixtureName);
        var archive = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName));

        await using var server = await KestrelZipServer.StartAsync(archive);
        server.ExposeContentRange = false;

        using var client = new HttpClient();
        var options = new RemoteZipOptions { MaxRetries = 0 };

        // Act
        var tail = await AdaptiveTailReader.ReadAsync(
            client,
            server.Address,
            options);

        var eocdOffset = EndOfCentralDirectoryLocator.FindEocdSignature(tail);
        Assert.True(eocdOffset >= 0, "EOCD was not found.");

        var locatorOffset = eocdOffset - 20;
        Assert.True(locatorOffset >= 0, "ZIP64 EOCD Locator is missing.");

        var locator = Zip64EndOfCentralDirectoryLocator.Parse(
            tail.AsSpan(locatorOffset, 20));

        // In CORS mode (no Content-Range), locate the ZIP64 EOCD inside the returned tail buffer.
        var zip64Offset = checked((int)(tail.Length - (archive.LongLength - (long)locator.Zip64EocdOffset)));
        var zip64Eocd = Zip64EndOfCentralDirectory.Parse(
            tail.AsSpan(zip64Offset));

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            server.Address,
            options);

        await using (stream)
        {
            Assert.Equal(-1L, stream.InitialRangeStart);

            var entries = await CentralDirectoryReader.ReadAsync(
                stream,
                zip64Eocd.OffsetOfCD,
                zip64Eocd.SizeOfCD,
                zip64Eocd.DiskNumber,
                zip64Eocd.EntriesOnDisk,
                zip64Eocd.EntriesTotal);

            var entry = Assert.Single(entries);
            var zip64Extra = Zip64ExtraField.Parse(entry);

            // Assert
            Assert.Equal(manifest.Zip64EndOfCentralDirectoryOffset, locator.Zip64EocdOffset);
            Assert.Equal(manifest.OffsetOfCD, zip64Eocd.OffsetOfCD);
            Assert.Equal(manifest.SizeOfCD, zip64Eocd.SizeOfCD);

            var expected = Assert.Single(manifest.Entries);

            Assert.Equal(expected.Name, entry.DecodeFileName());
            Assert.Equal(expected.UncompressedSize, checked((long)zip64Extra.UncompressedSize));
            Assert.Equal(expected.CompressedSize, checked((long)zip64Extra.CompressedSize));
            Assert.Equal(expected.LocalHeaderOffset, checked((long)zip64Extra.LocalHeaderOffset));
        }
    }


    private static readonly Lazy<IReadOnlyDictionary<string, ArchiveManifest>> CachedManifests =
        new(LoadManifests);

    private static IReadOnlyDictionary<string, ArchiveManifest> LoadManifests()
    {
        var manifestPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "manifest.json");

        using var document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));

        return document.RootElement
            .GetProperty("archives")
            .EnumerateArray()
            .ToDictionary(
                archive => archive.GetProperty("file").GetString()!,
                archive =>
                {
                    var entries = archive.GetProperty("entries")
                        .EnumerateArray()
                        .Select(entry => new EntryManifest(
                            Name: entry.GetProperty("name").GetString()!,
                            Method: GetCompressionMethodCode(
                                entry.GetProperty("method").GetString()!),
                            DataOffset: entry.GetProperty("DataOffset").GetInt64(),
                            CompressedSize: entry.GetProperty("CompressedSize").GetInt64(),
                            UncompressedSize: entry.GetProperty("UncompressedSize").GetInt64(),
                            Crc32: ParseCrc32(entry.GetProperty("Crc32").GetString()!),
                            LocalHeaderOffset: entry.GetProperty("LocalHeaderOffset").GetInt64()))
                        .ToArray();

                    return new ArchiveManifest(
                        ArchiveSize: archive.GetProperty("archive_size").GetInt64(),
                        OffsetOfCD: archive.GetProperty("OffsetOfCD").GetUInt32(),
                        SizeOfCD: archive.GetProperty("SizeOfCD").GetUInt32(),
                        CommentLength: archive.TryGetProperty(
                            "comment_length",
                            out var commentLength)
                                ? commentLength.GetUInt16()
                                : (ushort)0,
                        Zip64EndOfCentralDirectoryOffset: archive.TryGetProperty(
                            "Zip64EndOfCentralDirectoryOffset",
                            out var zip64Offset)
                                ? zip64Offset.GetUInt64()
                                : null,
                        Entries: entries);
                },
                StringComparer.Ordinal);
    }

    private static ArchiveManifest GetArchiveManifest(string fixtureName) => CachedManifests.Value[fixtureName];

    private static ushort GetCompressionMethodCode(string method) => method switch
    {
        "Stored" => 0,
        "Deflate" => 8,
        _ => throw new InvalidDataException(
            $"Unsupported compression method in manifest: '{method}'.")
    };

    private static uint ParseCrc32(string value)
    {
        var hexValue = value.Trim();

        if (hexValue.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hexValue = hexValue[2..];

        return uint.Parse(hexValue, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private sealed record ArchiveManifest(
        long ArchiveSize,
        uint OffsetOfCD,
        uint SizeOfCD,
        ushort CommentLength,
        ulong? Zip64EndOfCentralDirectoryOffset,
        IReadOnlyList<EntryManifest> Entries);

    private sealed record EntryManifest(
        string Name,
        ushort Method,
        long DataOffset,
        long CompressedSize,
        long UncompressedSize,
        uint Crc32,
        long LocalHeaderOffset);
}
