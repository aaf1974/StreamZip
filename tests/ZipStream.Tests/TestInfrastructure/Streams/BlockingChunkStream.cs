namespace ZipStream.Tests.TestInfrastructure.Streams;

/// <summary>
/// Test helper. Synchronous Read is implemented via a blocking Task wait
/// to satisfy the Stream contract in tests. Do not use in production code.
/// </summary>
internal sealed class BlockingChunkStream(byte[] firstChunk, Task unblockTask) : Stream
{
    private int _offset;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_offset < firstChunk.Length)
        {
            var toCopy = Math.Min(buffer.Length, firstChunk.Length - _offset);
            firstChunk.AsMemory(_offset, toCopy).CopyTo(buffer);
            _offset += toCopy;
            return toCopy;
        }

        // Block further reads until signaled by the test or canceled on Dispose.
        await unblockTask.WaitAsync(cancellationToken);
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_offset < firstChunk.Length)
        {
            var toCopy = Math.Min(count, firstChunk.Length - _offset);
            firstChunk.AsSpan(_offset, toCopy).CopyTo(buffer.AsSpan(offset, toCopy));
            _offset += toCopy;
            return toCopy;
        }

        // The synchronous path does not delegate to ReadAsync.
        if (!unblockTask.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("Timed out waiting for unblockTask after 5 seconds.");
        }
        return 0;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
