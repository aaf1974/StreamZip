using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZipStream.Tests;

public sealed class MvpFixtureManifestTests
{
    private const uint LocalFileHeaderSignature = 0x04034B50;
    private const uint CentralDirectoryHeaderSignature = 0x02014B50;
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const uint Zip64EndOfCentralDirectorySignature = 0x06064B50;
    private const uint Zip64EndOfCentralDirectoryLocatorSignature = 0x07064B50;
    private const ushort Zip64ExtraFieldId = 0x0001;

    [Fact(DisplayName = "All MVP ZIP fixtures match the values declared in manifest.json")]
    public void Manifest_AllFourFixtures_MatchManifestValues()
    {
        // Arrange
        var fixturesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var manifestPath = Path.Combine(fixturesDirectory, "manifest.json");
        var manifestJson = File.ReadAllText(manifestPath);
        var manifest = JsonSerializer.Deserialize<FixtureManifest>(manifestJson)
            ?? throw new InvalidDataException("The MVP fixture manifest is empty or invalid.");

        // Act
        var actualArchives = new List<ArchiveCheckResult>();

        foreach (var archiveManifest in manifest.Archives)
        {
            var archivePath = Path.Combine(fixturesDirectory, archiveManifest.File);
            var archiveBytes = File.ReadAllBytes(archivePath);
            var archiveMetadata = ReadArchiveMetadata(archiveBytes, archiveManifest);
            var actualEntries = new List<EntryCheckResult>();

            foreach (var entryManifest in archiveManifest.Entries)
            {
                var entryMetadata = ReadEntryMetadata(archiveBytes, archiveManifest.OffsetOfCD, entryManifest.Name);
                var actualPayload = ReadUncompressedPayload(archiveBytes, entryMetadata);

                actualEntries.Add(new EntryCheckResult(
                    entryMetadata,
                    actualPayload.LongLength,
                    CalculateCrc32(actualPayload)));
            }

            actualArchives.Add(new ArchiveCheckResult(
                archiveManifest,
                archiveBytes.LongLength,
                archiveMetadata,
                actualEntries));
        }

        // Assert
        Assert.Equal(4, manifest.Archives.Count);
        Assert.Equal(manifest.Archives.Count, actualArchives.Count);
        
        foreach (var actualArchive in actualArchives)
        {
            var archiveManifest = actualArchive.Manifest;
            var archiveMetadata = actualArchive.Metadata;

            Assert.Equal(archiveManifest.ArchiveSize, actualArchive.ArchiveSize);
            Assert.Equal(archiveManifest.OffsetOfCD, archiveMetadata.CentralDirectoryOffset);
            Assert.Equal(archiveManifest.SizeOfCD, archiveMetadata.CentralDirectorySize);

            if (archiveManifest.CommentLength is int expectedCommentLength)
            {
                Assert.Equal(expectedCommentLength, archiveMetadata.CommentLength);
            }

            if (archiveManifest.Zip64EndOfCentralDirectoryOffset is long expectedZip64Offset)
            {
                Assert.Equal(expectedZip64Offset, archiveMetadata.Zip64EndOfCentralDirectoryOffset);
            }

            Assert.NotEmpty(archiveManifest.Entries);
            Assert.Equal(archiveManifest.Entries.Count, actualArchive.Entries.Count);

            for (var index = 0; index < archiveManifest.Entries.Count; index++)
            {
                var entryManifest = archiveManifest.Entries[index];
                var actualEntry = actualArchive.Entries[index];
                var entryMetadata = actualEntry.Metadata;
                var expectedCrc32 = ParseCrc32(entryManifest.Crc32);
                var expectedPayloadLength = entryManifest.ActualPayloadLength ?? entryManifest.UncompressedSize;

                if (entryManifest.ActualPayloadLength is not null)
                {
                    Assert.True(
                        entryMetadata.UncompressedSize > uint.MaxValue,
                        $"Expected ZIP64 entry '{entryManifest.Name}' in '{archiveManifest.File}' to declare UncompressedSize > 4 GiB, but got {entryMetadata.UncompressedSize}.");
                }

                Assert.Equal(entryMetadata.CdFileNameLength, entryMetadata.LocalNameLength);
                Assert.Equal(entryManifest.LocalHeaderOffset, entryMetadata.LocalHeaderOffset);
                Assert.Equal(entryManifest.DataOffset, entryMetadata.DataOffset);
                Assert.Equal(entryManifest.CompressedSize, entryMetadata.CompressedSize);
                Assert.Equal(entryManifest.UncompressedSize, entryMetadata.UncompressedSize);
                Assert.Equal(expectedCrc32, entryMetadata.Crc32);
                Assert.Equal(GetCompressionMethodCode(entryManifest.Method), entryMetadata.CompressionMethod);
                Assert.Equal(expectedPayloadLength, actualEntry.PayloadLength);
                Assert.Equal(expectedCrc32, actualEntry.PayloadCrc32);
            }
        }
    }

    private static ArchiveMetadata ReadArchiveMetadata(byte[] archiveBytes, ArchiveManifest manifest)
    {
        var endOfCentralDirectoryOffset = FindSignatureFromEnd(archiveBytes, EndOfCentralDirectorySignature);
        var commentLength = ReadUInt16(archiveBytes, endOfCentralDirectoryOffset + 20);
        var expectedEndOffset = checked(endOfCentralDirectoryOffset + 22 + commentLength);

        if (expectedEndOffset != archiveBytes.Length)
        {
            throw new InvalidDataException($"The EOCD record in '{manifest.File}' does not end at the archive boundary.");
        }

        if (manifest.Zip64EndOfCentralDirectoryOffset is long)
        {
            var locatorOffset = endOfCentralDirectoryOffset - 20;
            EnsureSignature(archiveBytes, locatorOffset, Zip64EndOfCentralDirectoryLocatorSignature);

            var zip64Offset = checked((int)ReadUInt64(archiveBytes, locatorOffset + 8));
            EnsureSignature(archiveBytes, zip64Offset, Zip64EndOfCentralDirectorySignature);

            var centralDirectorySize = checked((long)ReadUInt64(archiveBytes, zip64Offset + 40));
            var centralDirectoryOffset = checked((long)ReadUInt64(archiveBytes, zip64Offset + 48));

            return new ArchiveMetadata(centralDirectoryOffset, centralDirectorySize, commentLength, zip64Offset);
        }

        var classicCentralDirectorySize = ReadUInt32(archiveBytes, endOfCentralDirectoryOffset + 12);
        var classicCentralDirectoryOffset = ReadUInt32(archiveBytes, endOfCentralDirectoryOffset + 16);

        return new ArchiveMetadata(classicCentralDirectoryOffset, classicCentralDirectorySize, commentLength, null);
    }

    private static EntryMetadata ReadEntryMetadata(byte[] archiveBytes, long centralDirectoryOffset, string expectedName)
    {
        var centralOffset = checked((int)centralDirectoryOffset);
        EnsureSignature(archiveBytes, centralOffset, CentralDirectoryHeaderSignature);

        var compressionMethod = ReadUInt16(archiveBytes, centralOffset + 10);
        var crc32 = ReadUInt32(archiveBytes, centralOffset + 16);
        var compressedSize32 = ReadUInt32(archiveBytes, centralOffset + 20);
        var uncompressedSize32 = ReadUInt32(archiveBytes, centralOffset + 24);
        var nameLength = ReadUInt16(archiveBytes, centralOffset + 28);
        var extraLength = ReadUInt16(archiveBytes, centralOffset + 30);
        var localHeaderOffset32 = ReadUInt32(archiveBytes, centralOffset + 42);

        var nameOffset = centralOffset + 46;
        var actualName = Encoding.UTF8.GetString(archiveBytes, nameOffset, nameLength);
        if (!string.Equals(actualName, expectedName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Expected central directory entry '{expectedName}', but found '{actualName}'.");
        }

        var extraOffset = nameOffset + nameLength;
        var extraFields = ReadExtraFields(archiveBytes, extraOffset, extraLength);
        var zip64Values = ReadZip64Values(archiveBytes, extraFields, uncompressedSize32, compressedSize32, localHeaderOffset32);

        var compressedSize = compressedSize32 == uint.MaxValue
            ? checked((long)zip64Values.CompressedSize)
            : compressedSize32;
        var uncompressedSize = uncompressedSize32 == uint.MaxValue
            ? checked((long)zip64Values.UncompressedSize)
            : uncompressedSize32;
        var localHeaderOffset = localHeaderOffset32 == uint.MaxValue
            ? checked((long)zip64Values.LocalHeaderOffset)
            : localHeaderOffset32;

        var localOffset = checked((int)localHeaderOffset);
        EnsureSignature(archiveBytes, localOffset, LocalFileHeaderSignature);

        var localNameLength = ReadUInt16(archiveBytes, localOffset + 26);
        var localExtraLength = ReadUInt16(archiveBytes, localOffset + 28);
        var dataOffset = checked((long)localOffset + 30 + localNameLength + localExtraLength);

        return new EntryMetadata(
            compressionMethod,
            crc32,
            compressedSize,
            uncompressedSize,
            localHeaderOffset,
            dataOffset,
            nameLength,
            localNameLength);
    }

    private static IReadOnlyList<ExtraField> ReadExtraFields(byte[] bytes, int offset, int length)
    {
        var fields = new List<ExtraField>();
        var end = checked(offset + length);

        while (offset < end)
        {
            var id = ReadUInt16(bytes, offset);
            var fieldLength = ReadUInt16(bytes, offset + 2);
            var dataOffset = offset + 4;

            if (dataOffset + fieldLength > end)
            {
                throw new InvalidDataException("A ZIP extra field extends beyond its containing header.");
            }

            fields.Add(new ExtraField(id, dataOffset, fieldLength));
            offset = dataOffset + fieldLength;
        }

        return fields;
    }

    private static Zip64Values ReadZip64Values(
        byte[] archiveBytes,
        IReadOnlyList<ExtraField> extraFields,
        uint uncompressedSize32,
        uint compressedSize32,
        uint localHeaderOffset32)
    {
        if (uncompressedSize32 != uint.MaxValue &&
            compressedSize32 != uint.MaxValue &&
            localHeaderOffset32 != uint.MaxValue)
        {
            return new Zip64Values(0, 0, 0);
        }

        var zip64Field = extraFields.SingleOrDefault(field => field.Id == Zip64ExtraFieldId)
            ?? throw new InvalidDataException("A ZIP64 sentinel value has no ZIP64 extra field.");

        var offset = zip64Field.DataOffset;
        var end = checked(offset + zip64Field.Length);
        ulong uncompressedSize = 0;
        ulong compressedSize = 0;
        ulong localHeaderOffset = 0;

        if (uncompressedSize32 == uint.MaxValue)
        {
            uncompressedSize = ReadUInt64Within(archiveBytes, ref offset, end);
        }

        if (compressedSize32 == uint.MaxValue)
        {
            compressedSize = ReadUInt64Within(archiveBytes, ref offset, end);
        }

        if (localHeaderOffset32 == uint.MaxValue)
        {
            localHeaderOffset = ReadUInt64Within(archiveBytes, ref offset, end);
        }

        return new Zip64Values(uncompressedSize, compressedSize, localHeaderOffset);
    }

    private static ulong ReadUInt64Within(byte[] bytes, ref int offset, int end)
    {
        if (offset + sizeof(ulong) > end)
        {
            throw new InvalidDataException("The ZIP64 extra field is shorter than its declared values.");
        }

        var value = ReadUInt64(bytes, offset);
        offset += sizeof(ulong);
        return value;
    }

    private static byte[] ReadUncompressedPayload(byte[] archiveBytes, EntryMetadata entry)
    {
        var compressedPayload = archiveBytes.AsSpan(
            checked((int)entry.DataOffset),
            checked((int)entry.CompressedSize)).ToArray();

        if (entry.CompressionMethod == 0)
        {
            return compressedPayload;
        }

        if (entry.CompressionMethod != 8)
        {
            throw new InvalidDataException($"Unsupported fixture compression method: {entry.CompressionMethod}.");
        }

        using var compressedStream = new MemoryStream(compressedPayload);
        using var deflateStream = new DeflateStream(compressedStream, CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflateStream.CopyTo(output);
        return output.ToArray();
    }

    // Implemented manually using only the .NET 8 BCL to avoid adding an external
    // NuGet dependency on System.IO.Hashing solely for test fixture verification.
    private static uint CalculateCrc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;

        foreach (var value in bytes)
        {
            crc ^= value;

            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0
                    ? (crc >> 1) ^ 0xEDB88320
                    : crc >> 1;
            }
        }

        return ~crc;
    }

    private static uint ParseCrc32(string value)
    {
        var trimmed = value.Trim();
        var hexValue = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? trimmed[2..]
            : trimmed;

        return uint.Parse(hexValue, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static ushort GetCompressionMethodCode(string method) => method switch
    {
        "Stored" => 0,
        "Deflate" => 8,
        _ => throw new InvalidDataException($"Unsupported compression method in manifest: '{method}'.")
    };

    private static int FindSignatureFromEnd(byte[] bytes, uint signature)
    {
        for (var offset = bytes.Length - 22; offset >= 0; offset--)
        {
            if (ReadUInt32(bytes, offset) == signature)
            {
                return offset;
            }
        }

        throw new InvalidDataException("The ZIP end-of-central-directory record was not found.");
    }

    private static void EnsureSignature(byte[] bytes, long offset, uint expectedSignature)
    {
        var actualSignature = ReadUInt32(bytes, checked((int)offset));
        if (actualSignature != expectedSignature)
        {
            throw new InvalidDataException(
                $"Unexpected ZIP signature at offset {offset}: 0x{actualSignature:X8}.");
        }
    }

    private static ushort ReadUInt16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, sizeof(ushort)));

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, sizeof(uint)));

    private static ulong ReadUInt64(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset, sizeof(ulong)));

    private sealed class FixtureManifest
    {
        [JsonPropertyName("archives")]
        public List<ArchiveManifest> Archives { get; init; } = [];
    }

    private sealed class ArchiveManifest
    {
        [JsonPropertyName("file")]
        public string File { get; init; } = string.Empty;

        [JsonPropertyName("archive_size")]
        public long ArchiveSize { get; init; }

        [JsonPropertyName("entries")]
        public List<EntryManifest> Entries { get; init; } = [];

        [JsonPropertyName("OffsetOfCD")]
        public long OffsetOfCD { get; init; }

        [JsonPropertyName("SizeOfCD")]
        public long SizeOfCD { get; init; }

        [JsonPropertyName("comment_length")]
        public int? CommentLength { get; init; }

        [JsonPropertyName("Zip64EndOfCentralDirectoryOffset")]
        public long? Zip64EndOfCentralDirectoryOffset { get; init; }
    }

    private sealed class EntryManifest
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        [JsonPropertyName("method")]
        public string Method { get; init; } = string.Empty;

        [JsonPropertyName("DataOffset")]
        public long DataOffset { get; init; }

        [JsonPropertyName("CompressedSize")]
        public long CompressedSize { get; init; }

        [JsonPropertyName("UncompressedSize")]
        public long UncompressedSize { get; init; }

        [JsonPropertyName("ActualPayloadLength")]
        public long? ActualPayloadLength { get; init; }

        [JsonPropertyName("Crc32")]
        public string Crc32 { get; init; } = string.Empty;

        [JsonPropertyName("LocalHeaderOffset")]
        public long LocalHeaderOffset { get; init; }
    }

    private sealed record ArchiveMetadata(
        long CentralDirectoryOffset,
        long CentralDirectorySize,
        int CommentLength,
        long? Zip64EndOfCentralDirectoryOffset);

    private sealed record ArchiveCheckResult(
        ArchiveManifest Manifest,
        long ArchiveSize,
        ArchiveMetadata Metadata,
        IReadOnlyList<EntryCheckResult> Entries);

    private sealed record EntryCheckResult(
        EntryMetadata Metadata,
        long PayloadLength,
        uint PayloadCrc32);

    private sealed record EntryMetadata(
        ushort CompressionMethod,
        uint Crc32,
        long CompressedSize,
        long UncompressedSize,
        long LocalHeaderOffset,
        long DataOffset,
        ushort CdFileNameLength,
        ushort LocalNameLength);

    private sealed record ExtraField(ushort Id, int DataOffset, int Length);

    private sealed record Zip64Values(
        ulong UncompressedSize,
        ulong CompressedSize,
        ulong LocalHeaderOffset);
}
