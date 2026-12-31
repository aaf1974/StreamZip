namespace ZipStream;

/// <summary>Configures HTTP transport behavior and bounded fallback buffering.</summary>
/// <remarks>
/// Option values are validated when <see cref="HttpRangeStream.CreateAsync"/> is called;
/// constructing or initializing this object does not perform validation.
/// </remarks>
public sealed class RemoteZipOptions
{
    internal const int DefaultTailSize = 131_072;

    /// <summary>Gets the requested suffix range size. Defaults to 128 KiB.</summary>
    public int TailSize { get; init; } = DefaultTailSize;

    /// <summary>Gets the timeout applied to each network operation. Defaults to 30 seconds.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets the maximum number of retries. Defaults to three. Retry delays are 200 ms,
    /// 500 ms, and 1 s; for retry attempts beyond the third, the 1 s delay is reused.
    /// </summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>Gets the maximum permitted fallback buffer size (greater than zero and no greater than <see cref="int.MaxValue"/>). Defaults to 1 GiB.</summary>
    public long MaxBufferLength { get; init; } = 1_073_741_824;

    /// <summary>
    /// Creates a copy of the current options with <see cref="TailSize"/> set to <paramref name="tailSize"/>.
    /// </summary>
    /// <remarks>
    /// Preserves all other options (<see cref="ReadTimeout"/>, <see cref="MaxRetries"/>,
    /// <see cref="MaxBufferLength"/>); only <see cref="TailSize"/> is overridden.
    /// </remarks>
    internal RemoteZipOptions WithTailSize(int tailSize) => new()
    {
        TailSize = tailSize,
        ReadTimeout = ReadTimeout,
        MaxRetries = MaxRetries,
        MaxBufferLength = MaxBufferLength
    };

    /// <summary>Gets a shared default instance of <see cref="RemoteZipOptions"/>.</summary>
    internal static RemoteZipOptions Default { get; } = new();
}
