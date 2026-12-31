using System.Buffers.Binary;
using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests;

[Trait(TestTraits.Category, TestTraits.Slow)]
[Trait(TestTraits.Area, TestTraits.Parsing)]
public sealed class ParserFuzzTests
{
    private const int Seed = 0x5EED123;
    private const int Iterations = 1_000;
    private const int MaximumBufferSize = 1024 * 1024;

    public static IEnumerable<object[]> FuzzSeeds()
    {
        yield return new object[] { Seed };
    }

    [Theory(DisplayName = "All ZIP parsers and remote readers handle deterministic fuzz input without unhandled exceptions")]
    [MemberData(nameof(FuzzSeeds))]
    public async Task Parsers_DoNotThrowUnhandledExceptions_WhenProcessingFuzzInput(int seed)
    {
        // Arrange
        var random = new Random(seed);

        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var buffer = CreateFuzzBuffer(random);

            // Act / Assert
            AssertParsersHandleBuffer(buffer);

            if (iteration % 10 == 0)
            {
                var exposeContentRange = (iteration / 10) % 2 == 0;
                await AssertRemoteParsersHandleBufferAsync(
                    buffer,
                    random,
                    exposeContentRange);
            }
        }
    }

    private static byte[] CreateFuzzBuffer(Random random)
    {
        var length = random.Next(1, MaximumBufferSize + 1);
        var buffer = new byte[length];

        random.NextBytes(buffer);

        // Randomly inject known ZIP signatures to exercise deeper parsing paths.
        if (buffer.Length >= 4 && random.Next(2) == 0)
        {
            var offset = random.Next(buffer.Length - 3);

            var signatures = new uint[]
            {
                0x06054B50, // EOCD
                0x07064B50, // ZIP64 EOCD Locator
                0x06064B50, // ZIP64 EOCD
                0x02014B50, // Central Directory
                0x04034B50  // Local File Header
            };

            BinaryPrimitives.WriteUInt32LittleEndian(
                buffer.AsSpan(offset, 4),
                signatures[random.Next(signatures.Length)]);
        }

        // Periodically place a plausible ZIP64 Locator + EOCD at the tail so
        // AdaptiveTailReader exercises both Content-Range and CORS heuristic scans.
        if (buffer.Length >= 42 && random.Next(3) == 0)
        {
            var eocdOffset = buffer.Length - 22;
            var locatorOffset = eocdOffset - 20;

            BinaryPrimitives.WriteUInt32LittleEndian(
                buffer.AsSpan(locatorOffset, 4),
                0x07064B50);

            BinaryPrimitives.WriteUInt32LittleEndian(
                buffer.AsSpan(eocdOffset, 4),
                0x06054B50);

            // Comment length = 0 so FindEocdSignature accepts the tail candidate.
            BinaryPrimitives.WriteUInt16LittleEndian(
                buffer.AsSpan(eocdOffset + 20, 2),
                0);
        }

        // Periodically place a plausible ZIP64 structure at the tail so AdaptiveTailReader
        // exercises both expansion paths and deeper ZIP64 EOCD validation in Content-Range and CORS modes.
        if (buffer.Length >= 98 && random.Next(3) == 0)
        {
            var eocdOffset = buffer.Length - 22;
            var locatorOffset = eocdOffset - 20;
            var zip64EocdOffset = locatorOffset - 56;

            // 1. Valid ZIP64 EOCD header at zip64EocdOffset (56 bytes, extensibleDataLength = 0).
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(zip64EocdOffset, 4), 0x06064B50);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(zip64EocdOffset + 4, 8), 44);
            // Leave disk numbers / entry counts / CD offsets randomized in ~50% of cases to fuzz validation,
            // and set valid single-disk values in the other ~50% to reach IsZip64EocdComplete == true.
            if (random.Next(2) == 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(zip64EocdOffset + 16, 4), 0); // DiskNumber
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(zip64EocdOffset + 20, 4), 0); // CdStartDisk
                BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(zip64EocdOffset + 24, 8), 0); // EntriesOnDisk
                BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(zip64EocdOffset + 32, 8), 0); // EntriesTotal
                BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(zip64EocdOffset + 40, 8), 0); // SizeOfCD
                BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(zip64EocdOffset + 48, 8), 0); // OffsetOfCD
            }

            // 2. ZIP64 EOCD Locator at locatorOffset (20 bytes).
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(locatorOffset, 4), 0x07064B50);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(locatorOffset + 4, 4), 0); // DiskWithZip64Eocd
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(locatorOffset + 8, 8), (ulong)zip64EocdOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(locatorOffset + 16, 4), 1); // TotalDisks

            // 3. EOCD at eocdOffset (22 bytes, commentLength = 0).
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(eocdOffset, 4), 0x06054B50);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(eocdOffset + 20, 2), 0);
        }

        return buffer;
    }

    private static void AssertParsersHandleBuffer(byte[] buffer)
    {
        // EOCD
        try
        {
            _ = ZipEndOfCentralDirectory.Parse(buffer);
        }
        catch (InvalidDataException)
        {
            // Expected for malformed input.
        }

        // ZIP64 EOCD Locator
        try
        {
            _ = Zip64EndOfCentralDirectoryLocator.Parse(buffer);
        }
        catch (InvalidDataException)
        {
            // Expected for malformed input.
        }

        // ZIP64 EOCD
        try
        {
            _ = Zip64EndOfCentralDirectory.Parse(buffer);
        }
        catch (InvalidDataException)
        {
            // Expected for malformed input.
        }

        // EOCD locator
        try
        {
            _ = EndOfCentralDirectoryLocator.Locate(buffer);
        }
        catch (InvalidDataException)
        {
            // Expected when no valid EOCD is found.
        }

        // Central Directory buffer parser
        try
        {
            _ = CentralDirectoryReader.ParseBuffer(buffer);
        }
        catch (InvalidDataException)
        {
            // Expected for malformed records.
        }

        // ZIP64 Extra Field
        var extraFieldLength = Math.Min(
            buffer.Length,
            ushort.MaxValue);

        var entry = CreateEntry(
            buffer.AsSpan(0, extraFieldLength).ToArray(),
            randomizeOverflowMarkers: true);

        try
        {
            _ = Zip64ExtraField.Parse(entry);
        }
        catch (InvalidDataException)
        {
        }
    }

    private static async Task AssertRemoteParsersHandleBufferAsync(
        byte[] buffer,
        Random random,
        bool exposeContentRange)
    {
        using var server = new StubZipServer(buffer)
        {
            ExposeContentRange = exposeContentRange
        };
        using var client = new HttpClient(server);

        try
        {
            _ = await AdaptiveTailReader.ReadAsync(
                client,
                TestFiles.FileUri,
                new RemoteZipOptions
                {
                    TailSize = 32 * 1024,
                    MaxRetries = 0
                });
        }
        catch (InvalidDataException)
        {
            // Expected when no valid EOCD/ZIP64 EOCD fits within MaximumTailSize.
        }

        var (stream, _) = await HttpRangeStream.CreateAsync(
            client,
            TestFiles.FileUri,
            new RemoteZipOptions
            {
                TailSize = 128 * 1024,
                MaxRetries = 0
            });

        await using (stream)
        {
            // Random ReadRangeAsync slices (both in-bounds and intentionally out-of-bounds).
            var from = random.Next(0, buffer.Length + 16);
            var readLength = random.Next(0, Math.Min(buffer.Length + 16, 64 * 1024));
            var slice = new byte[readLength];

            try
            {
                await stream.ReadRangeAsync(from, slice);
            }
            catch (InvalidDataException)
            {
                // Expected when range extends beyond buffer.Length.
            }
            catch (IOException exception) when (exception is RemoteFileChangedException)
            {
                // Expected when Content-Range is hidden (CORS, KnownLength is null) and an
                // out-of-bounds range causes StubZipServer to fall back to 200 OK mid-session.
            }

            // Central Directory reader.
            var offset = (ulong)(buffer.Length / 2);
            var size = (ulong)(buffer.Length - (int)offset);

            try
            {
                _ = await CentralDirectoryReader.ReadAsync(
                    stream,
                    offset,
                    size,
                    diskNumber: 0,
                    entriesOnDisk: size == 0 ? 0UL : 1UL,
                    entriesTotal: size == 0 ? 0UL : 1UL);
            }
            catch (InvalidDataException)
            {
            }

            // Explicitly exercise offset arithmetic overflow validation.
            try
            {
                _ = await CentralDirectoryReader.ReadAsync(
                    stream,
                    ulong.MaxValue,
                    ulong.MaxValue,
                    diskNumber: 0,
                    entriesOnDisk: 0,
                    entriesTotal: 0);
            }
            catch (InvalidDataException)
            {
            }

            // Local File Header reader.
            var entry = CreateEntry(
                Array.Empty<byte>(),
                randomizeOverflowMarkers: false);

            try
            {
                _ = await LocalFileHeaderReader.ReadAsync(
                    stream,
                    entry);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static CentralDirectoryEntry CreateEntry(
        byte[] extraField,
        bool randomizeOverflowMarkers)
    {
        return new CentralDirectoryEntry(
            versionMadeBy: 45,
            versionNeeded: 45,
            flags: 0,
            method: 0,
            modTime: 0,
            modDate: 0,
            crc32: 0,
            compressedSize: randomizeOverflowMarkers
                ? uint.MaxValue
                : 0,
            uncompressedSize: randomizeOverflowMarkers
                ? uint.MaxValue
                : 0,
            fileNameLength: 0,
            extraFieldLength: checked((ushort)extraField.Length),
            commentLength: 0,
            diskStart: randomizeOverflowMarkers
                ? ushort.MaxValue
                : (ushort)0,
            internalAttrs: 0,
            externalAttrs: 0,
            localHeaderOffset: randomizeOverflowMarkers
                ? uint.MaxValue
                : 0,
            fileNameBytes: Array.Empty<byte>(),
            extraField: extraField,
            comment: Array.Empty<byte>());
    }
}
