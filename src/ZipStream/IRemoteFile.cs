namespace ZipStream;

/// <summary>Provides metadata for the remote file opened by <see cref="HttpRangeStream"/>.</summary>
public interface IRemoteFile
{
    /// <summary>Gets the remote file length in bytes, when known.</summary>
    long? Length { get; }

    /// <summary>Gets the remote entity tag, when supplied by the server.</summary>
    string? ETag { get; }

    /// <summary>Gets the remote last-modified timestamp, when supplied by the server.</summary>
    DateTimeOffset? LastModified { get; }

    /// <summary>Gets whether the initial request required downloading the whole file.</summary>
    bool DownloadedWholeFile { get; }
}
