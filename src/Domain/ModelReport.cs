namespace DocLensMcp.Domain;

/// <summary>
/// What health_check says about one model: how it is configured (<c>local</c>, <c>endpoint</c> or <c>off</c>), the
/// profile or the endpoint's model, the identity its vectors are kept under, how many dimensions they have, its
/// state (one of <see cref="ModelStates"/>), where it is (its file, or the endpoint), how much of the file is on
/// disk, and why it is not ready, or null when it is. Property order is the wire order.
/// </summary>
internal sealed record ModelReport(
    string Mode,
    string? Model,
    string? Identity,
    int? Dimensions,
    string State,
    string? Location,
    long? Bytes,
    long? TotalBytes,
    string? Problem);

/// <summary>The states of a model, as health_check spells them.</summary>
internal static class ModelStates
{
    /// <summary>Turned off, or configured in a way that cannot run; the problem says which.</summary>
    public const string Off = "off";

    /// <summary>Answered by the configured endpoint; nothing is on disk.</summary>
    public const string Endpoint = "endpoint";

    /// <summary>The file is not on disk.</summary>
    public const string Missing = "missing";

    /// <summary>Part of the file is on disk from a download that stopped; the next download resumes it.</summary>
    public const string Partial = "partial";

    /// <summary>The file is being downloaded, by this process or another.</summary>
    public const string Downloading = "downloading";

    /// <summary>The file is on disk; its SHA-256 is checked before it is first loaded.</summary>
    public const string Present = "present";

    /// <summary>The file is on disk and this process checked its SHA-256.</summary>
    public const string Verified = "verified";

    /// <summary>The model is loaded and answering.</summary>
    public const string Loaded = "loaded";

    /// <summary>Checking or loading the file failed; the problem says why.</summary>
    public const string Failed = "failed";
}
