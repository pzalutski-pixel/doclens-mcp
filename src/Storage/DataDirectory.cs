using System.Runtime.InteropServices;

namespace DocLensMcp.Storage;

/// <summary>
/// Where index files live, never inside the source tree: the per-OS convention unless DOCLENS_DATA_DIR overrides it.
/// Each corpus keeps its files in a folder of its own under <see cref="CorporaFolderName"/>: one index file per
/// <see cref="IndexIdentity"/>, and one vector cache per model profile. The models folder beside it is shared by every corpus.
/// </summary>
internal static class DataDirectory
{
    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured);
        return Path.Combine(PlatformBase(), "doclens");
    }

    internal static string PlatformBase()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
                return local;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support");
        }
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return xdg;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".local", "share");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".doclens");
    }

    /// <summary>
    /// The id of the corpus in the folder <paramref name="corpusPath"/> names, however it is written: a name and a short hash
    /// of the folder's real path (<see cref="RealPath"/>), so each folder has an id of its own and keeps it across sessions.
    /// The name is <paramref name="name"/>, which may be an id given before, or else the folder's own.
    /// </summary>
    public static string CorpusIdFor(string corpusPath, string? name = null)
    {
        var real = RealPath.Of(corpusPath).Replace('\\', '/');
        return Id(name, () => Slug(real.Split('/').LastOrDefault(s => s.Length > 0) ?? "", "corpus"), real);
    }

    /// <summary>The id of a corpus at a URL: its host and path, or <paramref name="name"/>, and a short hash of the whole URL.</summary>
    public static string CorpusIdForRemote(string url, string? name = null)
    {
        var uri = new Uri(url);
        return Id(name, () => Slug(uri.Host + uri.AbsolutePath, "remote"), url.Trim().ToLowerInvariant());
    }

    /// <summary>The characters a corpus id ends in after its name: a dash and eight hex digits.</summary>
    public const int IdHashLength = 9;

    private static string Id(string? name, Func<string> own, string location)
    {
        var hash = "-" + ContentHash.Of(location)[..(IdHashLength - 1)];
        return name == null ? own() + hash : name.EndsWith(hash, StringComparison.Ordinal) ? name : name + hash;
    }

    // The name part of a corpus id: lowercase letters and digits, one dash per run of anything else, and short enough
    // that the hash stays readable beside it.
    private static string Slug(string text, string fallback)
    {
        var slug = WordRuns.Dashed(text.ToLowerInvariant()).Trim('-');
        if (slug.Length == 0)
            slug = fallback;
        return slug.Length > 40 ? slug[..40] : slug;
    }

    /// <summary>
    /// Whether a path lies inside a directory, the directory itself counting, by their real paths. An
    /// index file under the corpus would be listed and indexed into itself, and every write to it would change the corpus
    /// it describes. Case matters on every file system but Windows's.
    /// </summary>
    public static bool IsInside(string path, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(RealPath.Of(directory));
        var full = Path.TrimEndingDirectorySeparator(RealPath.Of(path));
        var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(full, root, comparison)
            || full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>What the name of every index file in a corpus's folder begins with, before its tag.</summary>
    public const string IndexStem = "index.";

    /// <summary>
    /// The folder of one corpus in the data directory, named by its id and holding every file doclens keeps for it and none
    /// of any other corpus: its indexes with their companions, its vector caches and its servers' records. The names inside do
    /// not repeat the id, so a path stays well within what every file system and SQLite open.
    /// </summary>
    public static string CorpusFolder(string dataDir, string corpusId) => Path.Combine(dataDir, CorporaFolderName, corpusId);

    /// <summary>The data directory's folder that holds one folder per corpus.</summary>
    public const string CorporaFolderName = "corpora";

    /// <summary>The folder model files are downloaded into, which every build and every corpus shares.</summary>
    public static string ModelsFolder(string dataDir) => Path.Combine(dataDir, "models");

    /// <summary>The first <see cref="TagLength"/> hex digits of a text's hash, which name a file by what decides its content.</summary>
    public static string Tag(string text) => ContentHash.Of(text)[..TagLength];

    public const int TagLength = 12;

    /// <summary>
    /// The vector cache of a corpus for one model profile, in this build's format, in the corpus's folder: named by the
    /// first twelve hex digits of the profile's identity and the format's version, so builds of one format share it, a
    /// build never opens a cache of another, and two profiles never share one.
    /// </summary>
    public static string VectorCacheFile(string dataDir, string corpusId, string profileIdentity) =>
        Path.Combine(CorpusFolder(dataDir, corpusId), VectorCacheFileName(profileIdentity));

    /// <summary>The name of a corpus's vector cache for one model profile, in this build's format, in the corpus's folder.</summary>
    public static string VectorCacheFileName(string profileIdentity) =>
        $"{VectorCacheStem}{profileIdentity[..TagLength]}-v{VectorCacheStore.Version}.db";

    /// <summary>What the name of every vector cache in a corpus's folder begins with, before its profile's tag.</summary>
    public const string VectorCacheStem = "vectors-";

    /// <summary>
    /// Whether a name in a corpus's folder is a vector cache's: true for this build's format, false for another's, and null
    /// for any other name, an index's among them.
    /// </summary>
    public static bool? VectorCacheFormat(string fileName) =>
        fileName.StartsWith(VectorCacheStem, StringComparison.Ordinal) ? FormatOf(fileName[VectorCacheStem.Length..]) : null;

    /// <summary>
    /// Whether the end of a vector cache's name, <c>&lt;profile&gt;-v&lt;version&gt;.db</c> with the profile's twelve
    /// lowercase hex digits, is this build's format; null when it is no such end.
    /// </summary>
    private static bool? FormatOf(string end)
    {
        if (!end.EndsWith(".db", StringComparison.Ordinal))
            return null;
        var rest = end[..^".db".Length];
        var version = rest.Length > TagLength ? rest[TagLength..] : "";
        if (!rest[..Math.Min(rest.Length, TagLength)].All(char.IsAsciiHexDigitLower) || rest.Length <= TagLength + 2
            || !version.StartsWith("-v", StringComparison.Ordinal) || !version[2..].All(char.IsAsciiDigit))
            return null;
        return version[2..] == VectorCacheStore.Version;
    }
}
