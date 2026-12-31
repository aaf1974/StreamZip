using System.Text;

namespace ZipStream.Tests;

public sealed class CentralDirectoryEntryTests
{
    [Theory(DisplayName = "DecodeFileName decodes non-ASCII names as UTF-8 regardless of the UTF-8 flag")]
    [InlineData(0x0000)]
    [InlineData(0x0800)]
    public void FileName_ReturnsUtf8Name_RegardlessOfUtf8Flag(ushort flags)
    {
        // Arrange
        const string expectedName = "Привет.txt";
        var fileNameBytes = Encoding.UTF8.GetBytes(expectedName);

        var entry = new CentralDirectoryEntry(
            versionMadeBy: 20,
            versionNeeded: 20,
            flags: flags,
            method: 0,
            modTime: 0,
            modDate: 0,
            crc32: 0,
            compressedSize: 0,
            uncompressedSize: 0,
            fileNameLength: checked((ushort)fileNameBytes.Length),
            extraFieldLength: 0,
            commentLength: 0,
            diskStart: 0,
            internalAttrs: 0,
            externalAttrs: 0,
            localHeaderOffset: 0,
            fileNameBytes: fileNameBytes,
            extraField: Array.Empty<byte>(),
            comment: Array.Empty<byte>());

        // Act
        var actualName = entry.DecodeFileName();

        // Assert
        Assert.Equal(expectedName, actualName);
    }
}
