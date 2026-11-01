namespace DocLensMcp.Ingestion;

/// <summary>
/// Everything a connector may know about the configuration, in one record so a new setting reaches
/// connectors without another constructor parameter. The globs say which files are documents and the
/// cap how large one may be; the log says what a listing skipped.
/// </summary>
internal sealed record ConnectorSettings(
    IReadOnlyList<string> IncludeGlobs,
    IReadOnlyList<string> ExcludeGlobs,
    long MaxFileBytes,
    ILog Log)
{
    /// <summary>
    /// The most one source file may be when nobody said otherwise
    /// (<c>DOCLENS_MAX_FILE_BYTES</c>); see
    /// <see cref="DocLensConfig.DefaultMaxFileBytes"/>. A file past the cap is
    /// left out of the listing, and the listing says which one.
    /// </summary>
    public const long DefaultMaxFileBytes = DocLensConfig.DefaultMaxFileBytes;

    /// <summary>What a corpus holds when nobody said otherwise; see <see cref="DocLensConfig.DefaultIncludeGlobs"/>.</summary>
    public static IReadOnlyList<string> DefaultIncludeGlobs => DocLensConfig.DefaultIncludeGlobs;

    /// <summary>What a corpus leaves out when nobody said otherwise; see <see cref="DocLensConfig.DefaultExcludeGlobs"/>.</summary>
    public static IReadOnlyList<string> DefaultExcludeGlobs => DocLensConfig.DefaultExcludeGlobs;

    /// <summary>The settings a connector gets from a configuration, plus the log it cannot read from one.</summary>
    public static ConnectorSettings From(DocLensConfig config, ILog log) =>
        new(config.IncludeGlobs, config.ExcludeGlobs, config.MaxFileBytes, log);
}
