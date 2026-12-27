namespace ZipStream;

/// <summary>
/// Thrown when the remote resource changes while it is being read.
/// </summary>
/// <remarks>
/// This exception does not support .NET formatter-based serialization.
/// </remarks>
public sealed class RemoteFileChangedException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="RemoteFileChangedException"/> class.</summary>
    public RemoteFileChangedException()
        : base("The remote file changed while it was being read.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RemoteFileChangedException"/> class.</summary>
    public RemoteFileChangedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RemoteFileChangedException"/> class.</summary>
    public RemoteFileChangedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
