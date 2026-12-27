namespace ZipStream;

/// <summary>Configures HTTP transport behavior and bounded fallback buffering.</summary>
public sealed class RemoteZipOptions
{
    /// <summary>Gets the requested suffix range size. Defaults to 128 KiB.</summary>
    public int TailSize { get; init; } = 131_072;

    /// <summary>Gets the timeout applied to each network operation. Defaults to 30 seconds.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets the maximum number of retries. Defaults to three.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>Gets the maximum permitted fallback buffer size. Defaults to 1 GiB.</summary>
    public long MaxBufferLength { get; init; } = 1_073_741_824;
}
