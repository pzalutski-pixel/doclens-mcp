using System.Globalization;
using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Where a corpus and its index live, resolved from a caller's arguments and the settings before anything
/// is opened: the documents in <see cref="CorpusPath"/>, as the caller wrote it, and the index in the corpus's own folder of
/// the data directory, named for the folder the path really leads to. Every refusal is returned as an error a client reads,
/// never thrown.
/// </summary>
internal sealed record CorpusLocation(string CorpusPath, string CorpusId, string DataDir, bool IsLocal)
{
    /// <summary>The corpus's own folder in the data directory, which holds its index and vector caches.</summary>
    public string Folder => DataDirectory.CorpusFolder(DataDir, CorpusId);

    /// <summary>
    /// What the corpus's index holds under <paramref name="config"/>, with its pieces cut as <paramref name="cut"/> says,
    /// which is known once the load has its embedding plan.
    /// </summary>
    public IndexIdentity Index(DocLensConfig config, string cut) =>
        new(config.Build, cut, IsLocal ? RealPath.Of(CorpusPath) : CorpusPath, Listing(config));

    /// <summary>Which files of the folder are documents under <paramref name="config"/>, whatever order its globs are written in.</summary>
    private static string Listing(DocLensConfig config) => string.Create(CultureInfo.InvariantCulture,
        $"include {GlobMatcher.SetOf(config.IncludeGlobs)}\nexclude {GlobMatcher.SetOf(config.ExcludeGlobs)}\nat most {config.MaxFileBytes} bytes");

    /// <summary>A tag of <see cref="Listing"/>, which servers that list the same files share.</summary>
    public static string ListingTag(DocLensConfig config) => DataDirectory.Tag(Listing(config));

    /// <summary>Resolves where the corpus <paramref name="corpusPath"/> names lives, and its folder in the data directory.</summary>
    public static (CorpusLocation? Location, DocLensError? Error) Resolve(string corpusPath, string? corpusId, string? configuredDataDir)
    {
        string full;
        string id;
        string dataDir;
        bool local;
        try
        {
            // The source spec decides what corpusPath is: scheme "file" is a local directory, anything else
            // is for a connector. A string the parser or the platform refuses is an invalid argument, not an
            // internal error.
            var spec = SourceSpecParser.Parse(corpusPath);
            local = string.Equals(spec.Scheme, "file", StringComparison.Ordinal);
            // A URL's userinfo and secret query values do not identify the corpus, and are never stored or shown.
            full = local ? spec.Location : EndpointPolicy.WithoutCredentials(spec.Location);
            var name = string.IsNullOrWhiteSpace(corpusId) ? null : corpusId.Trim();
            id = local ? DataDirectory.CorpusIdFor(full, name) : DataDirectory.CorpusIdForRemote(full, name);
            if (name != null && RefusedName(name, id) is { } refused)
                return (null, refused);
            dataDir = DataDirectory.Resolve(configuredDataDir);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            // The connector registry says what a corpus path may be; the catalog adds that hint.
            return (null, Problem(ErrorCodes.InvalidParameter, ex.Message, null));
        }

        if (local && !Directory.Exists(full))
            return (null, NoDirectory(corpusPath.Trim(), full));

        // The index must live outside the corpus: inside it, the index file would be listed as a source,
        // indexed into itself, and rewritten by every query that reads it.
        if (local && DataDirectory.IsInside(dataDir, full))
        {
            return (null, Problem(ErrorCodes.InvalidParameter,
                $"The data directory must not be inside the corpus: {Slashes(dataDir)} is inside {Slashes(full)}",
                "Set DOCLENS_DATA_DIR to a directory outside the corpus, or leave it unset to use the per-OS application data directory."));
        }

        // Whatever the id, the corpus's folder is the one entry of that name in the data directory's corpora folder, so its
        // index, named by tags of hex digits, lies in it and nowhere else.
        var corpora = Path.Combine(dataDir, DataDirectory.CorporaFolderName);
        var folder = DataDirectory.CorpusFolder(dataDir, id);
        if (!string.Equals(Path.GetDirectoryName(folder), corpora, StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(folder), id, StringComparison.Ordinal))
        {
            return (null, Problem(ErrorCodes.InvalidParameter,
                $"The index of corpus '{QuotedText.Of(id)}' would not lie in its folder of the data directory {Slashes(dataDir)}", null));
        }

        return (new CorpusLocation(full, id, dataDir, local), null);
    }

    /// <summary>
    /// The refusal of a path no directory is at, naming what is there or why a path as <paramref name="written"/> leads to
    /// <paramref name="full"/>; the connector registry's sentence is the hint when neither explains it.
    /// </summary>
    private static DocLensError NoDirectory(string written, string full)
    {
        if (File.Exists(full))
        {
            return Problem(ErrorCodes.CorpusPathNotFound, $"The corpus path is a file, not a directory: {full}",
                "Name the folder the file is in; DOCLENS_INCLUDE says which of its files are read.");
        }
        string? hint = null;
        if (written.StartsWith('~'))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            hint = "Only a shell reads '~' as the home folder, and none read this path: write the folder's full path"
                + (written.Length == 1 || written[1] is '/' or '\\' ? $", {Slashes(home + written[1..])}." : ".");
        }
        else if (!Path.IsPathFullyQualified(written))
        {
            hint = $"'{QuotedText.Of(written)}' is relative, and was looked for in the folder the server was started in: write the folder's full path.";
        }
        return Problem(ErrorCodes.CorpusPathNotFound, $"Corpus directory not found: {full}", hint);
    }

    /// <summary>
    /// The refusal of the corpusId <paramref name="name"/>, which makes the id <paramref name="id"/>, or null. It names a
    /// folder in the data directory, so it must be a file-name slug, and it is no Windows device name, which opens the device
    /// whatever extension follows it. Both are refused on every platform, so an id is accepted or refused alike wherever the
    /// server runs.
    /// </summary>
    private static DocLensError? RefusedName(string name, string id)
    {
        const string Hint = "Leave corpusId out and one is derived from the corpus path.";
        // Measured with its hash, so the id an answer gives is a corpusId too.
        if (!IsSlug(name) || id.Length > MaxNameLength + DataDirectory.IdHashLength)
        {
            return Problem(ErrorCodes.InvalidParameter,
                $"corpusId must be 1 to {MaxNameLength} letters, digits, '.', '_' or '-', beginning with a letter or digit, not ending "
                + $"in '.' and holding no '..' (got '{QuotedText.Of(name)}')", Hint);
        }
        return IsReservedDeviceName(name)
            ? Problem(ErrorCodes.InvalidParameter,
                $"corpusId '{QuotedText.Of(name)}' is a name Windows reserves for a device: CON, PRN, AUX, NUL, COM1 to COM9 and LPT1 to LPT9, "
                + "in any case, with or without an extension", Hint)
            : null;
    }

    /// <summary>The longest name load_corpus accepts as a corpusId; a longer one is not a name anybody chose.</summary>
    public const int MaxNameLength = 100;

    /// <summary>
    /// Whether an id is a file-name slug: ASCII letters, digits, '.', '_' and '-', a letter or digit first, no '.' last,
    /// and no '..'.
    /// </summary>
    private static bool IsSlug(string id) =>
        id.Length > 0 && char.IsAsciiLetterOrDigit(id[0]) && id[^1] != '.'
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') && !id.Contains("..", StringComparison.Ordinal);

    /// <summary>Whether a slug's name before its first dot is CON, PRN, AUX, NUL, COM1 to COM9 or LPT1 to LPT9, in any case.</summary>
    private static bool IsReservedDeviceName(string id)
    {
        var dot = id.IndexOf('.', StringComparison.Ordinal);
        var name = (dot < 0 ? id : id[..dot]).ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
                && name[3] is >= '1' and <= '9');
    }

    /// <summary>The path with forward slashes, the one spelling doclens answers with on every platform.</summary>
    internal static string Slashes(string path) => path.Replace('\\', '/');

    private static DocLensError Problem(string code, string message, string? hint) =>
        new() { Code = code, Message = message, Hint = hint };
}
