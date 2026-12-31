namespace ZipStream.Tests.TestInfrastructure;

/// <summary>
/// Defines standardized xUnit trait names and category values for filtering test runs.
/// </summary>
public static class TestTraits
{
    public const string Category = "Category";

    /// <summary>Tests that incur deliberate delays (e.g., retry backoff or timeout simulations).</summary>
    public const string Slow = "Slow";

    /// <summary>Tests asserting wall-clock elapsed durations that may be sensitive to CI load.</summary>
    public const string TimingSensitive = "TimingSensitive";

    public const string Integration = "Integration";


    public const string Area = "Area";

    public const string EocdLocator = "EocdLocator";

    public const string Parsing = "Parsing";

    public const string EocdParser = "EocdParser";

    public const string Zip64EocdParser = "Zip64EocdParser";

    public const string Zip64EocdLocatorParser = "Zip64EocdLocatorParser";

    public const string CentralDirectoryReader = "CentralDirectoryReader";

    public const string LocalFileHeaderReader = "LocalFileHeaderReader";

    public const string Zip64ExtraFieldParser = "Zip64ExtraFieldParser";
}
