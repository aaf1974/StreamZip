namespace ZipStream.Tests.TestInfrastructure.Streams;

internal sealed class InterruptedReadStream(byte[] firstChunk) : Stream
{
    private int _readCount;
    private int _position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => firstChunk.Length;
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_readCount++ == 0)
        {
            firstChunk.AsMemory().CopyTo(buffer);
            _position = firstChunk.Length;
            return ValueTask.FromResult(firstChunk.Length);
        }

        return ValueTask.FromException<int>(new IOException("Simulated connection interruption."));
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
