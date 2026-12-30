using ZipStream.Testing;
using ZipStream.Tests.TestData;
using ZipStream.Tests.TestInfrastructure;

namespace ZipStream.Tests.HttpRangeStreamTests;

/// <summary>
/// Property-based tests for the fundamental transport invariant:
/// a sequence of ReadAsync calls (with arbitrary buffer sizes and in arbitrary modes)
/// produces exactly the same bytes as reading the local source array.
/// </summary>
[Trait(TestTraits.Category, TestTraits.Integration)]
public sealed class HttpRangeStreamPropertyTests
{
    private const int BaseSeed = 0x5EED_2026;
    private const int CaseCount = 64;

    public static IEnumerable<object[]> CaseIndices() =>
        Enumerable.Range(0, CaseCount).Select(i => new object[] { i });

    [Theory(DisplayName = "Sequence of ReadAsync calls produces the same bytes as the local source")]
    [MemberData(nameof(CaseIndices))]
    public async Task ReadAsync_Sequence_MatchesLocalSource(int caseIndex)
    {
        var rng = new Random(BaseSeed + caseIndex);

        var length = rng.Next(1, 64 * 1024 + 1);
        var content = new byte[length];
        rng.NextBytes(content);

        var readCount = rng.Next(3, 12);
        var bufferSizes = new int[readCount];
        for (var j = 0; j < readCount; j++)
        {
            bufferSizes[j] = rng.Next(1, Math.Min(4096, length + 1));
        }
        bufferSizes[^1] = Math.Min(4096, length + 1);

        var supportRanges = rng.Next(2) == 0;

        var exposeContentRange = true;
        var tailSize = rng.Next(1, Math.Min(4096, length + 1));
        var maxRetries = rng.Next(0, 3);

        using var server = new StubZipServer(content)
        {
            SupportRanges = supportRanges,
            ExposeContentRange = exposeContentRange
        };
        using var client = new HttpClient(server);
        var options = new RemoteZipOptions
        {
            TailSize = tailSize,
            MaxRetries = maxRetries,
            MaxBufferLength = Math.Max(content.Length, 1)
        };

        var (stream, _) = await HttpRangeStream.CreateAsync(client, TestFiles.FileUri, options);
        await using (stream)
        {
            var collected = new List<byte>(content.Length);

            foreach (var requested in bufferSizes)
            {
                var buffer = new byte[requested];
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    break;

                collected.AddRange(buffer.AsSpan(0, read));
            }

            while (collected.Count < content.Length)
            {
                var buffer = new byte[Math.Min(4096, content.Length - collected.Count)];
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    break;

                collected.AddRange(buffer.AsSpan(0, read));
            }

            var eofRead = await stream.ReadAsync(new byte[16]);

            Assert.Equal(content.Length, collected.Count);
            Assert.Equal(content, collected);
            Assert.Equal(0, eofRead);
        }
    }
}
