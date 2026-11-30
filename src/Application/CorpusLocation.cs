using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Where a corpus and its index live, resolved from a caller's arguments and the settings before anything
/// is opened: the index in the corpus's own folder of the data directory. Every refusal is returned as an
/// error a client reads, never thrown.
/// </summary>
internal sealed record CorpusLocation(string CorpusPath, string CorpusId, string DataDir, bool IsLocal)
{
    /// <summary>The corpus's own folder in the data directory, which holds its index and vector caches.</summary>
    public string Folder => DataDirectory.CorpusFolder(DataDir, CorpusId);

    /// <summary>
    /// The corpus's index for <paramref name="build"/> with its pieces cut as <paramref name="cut"/> says, in its folder;
    /// the cut is known once the load has its embedding plan.
    /// </summary>
    public string IndexFile(string build, string cut) => DataDirectory.IndexFile(DataDir, CorpusId, build, cut);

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
            id = string.IsNullOrWhiteSpace(corpusId)
                ? (local ? DataDirectory.CorpusIdFor(full) : DataDirectory.CorpusIdForRemote(full))
                : corpusId.Trim();
            dataDir = DataDirectory.Resolve(configuredDataDir);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            // The connector registry says what a corpus path may be; the catalog adds that hint.
            return (null, Problem(ErrorCodes.InvalidParameter, ex.Message, null));
        }

        // A corpus id names a folder and files in the data directory, so it must be a file-name slug. Windows drops a
        // folder name's last dot, so an id ending in one would share the folder of the id without it.
        if (!string.IsNullOrWhiteSpace(corpusId) && !IsSlug(id))
        {
            return (null, Problem(ErrorCodes.InvalidParameter,
                $"corpusId must be 1 to {MaxIdLength} letters, digits, '.', '_' or '-', beginning with a letter or digit, not ending "
                + $"in '.' and holding no '..' (got '{QuotedText.Of(id)}')",
                "Leave corpusId out and one is derived from the corpus path."));
        }
        // Nor a Windows device name, which opens the device whatever extension follows it. It is refused
        // on every platform, so an id is accepted or refused alike wherever the server runs.
        if (!string.IsNullOrWhiteSpace(corpusId) && IsReservedDeviceName(id))
        {
            return (null, Problem(ErrorCodes.InvalidParameter,
                $"corpusId '{QuotedText.Of(id)}' is a name Windows reserves for a device: CON, PRN, AUX, NUL, COM1 to COM9 and LPT1 to LPT9, "
                + "in any case, with or without an extension",
                "Leave corpusId out and one is derived from the corpus path."));
        }

        if (local && !Directory.Exists(full))
        {
            return (null, Problem(ErrorCodes.CorpusPathNotFound, $"Corpus directory not found: {full}", null));
        }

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

    /// <summary>The longest corpus id load_corpus accepts; a longer one is not a name anybody chose.</summary>
    public const int MaxIdLength = 100;

    /// <summary>
    /// Whether an id is a file-name slug: ASCII letters, digits, '.', '_' and '-', a letter or digit first, no '.' last,
    /// and no '..'.
    /// </summary>
    private static bool IsSlug(string id) =>
        id.Length is >= 1 and <= MaxIdLength && char.IsAsciiLetterOrDigit(id[0]) && id[^1] != '.'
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
