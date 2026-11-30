using System.Runtime.InteropServices;

namespace DocLensMcp.Storage;

/// <summary>
/// Where index files live, never inside the source tree: the per-OS convention unless DOCLENS_DATA_DIR overrides it.
/// Each corpus keeps its files in a folder of its own under <see cref="CorporaFolderName"/>: one index file per build of
/// doclens and way of cutting pieces, and one vector cache per model profile. The models folder beside it is shared by
/// every corpus.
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
    /// A stable corpus id for a directory: a slug of its name plus a short hash
    /// of its full path, so two corpora with the same folder name never share
    /// an index and the same corpus gets the same id across sessions. On
    /// Windows the path is case-folded before hashing because the file system
    /// treats casings as the same directory.
    /// </summary>
    public static string CorpusIdFor(string corpusPath)
    {
        var full = Path.GetFullPath(corpusPath).Replace('\\', '/').TrimEnd('/');
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            full = full.ToLowerInvariant();
        var name = full.Split('/').LastOrDefault(s => s.Length > 0) ?? "corpus";
        return Slug(name, "corpus") + "-" + ContentHash.Of(full)[..8];
    }

    /// <summary>A stable corpus id for a remote corpus URL: host and path slug plus a short hash of the whole URL.</summary>
    public static string CorpusIdForRemote(string url)
    {
        var uri = new Uri(url);
        var raw = uri.Host + uri.AbsolutePath;
        return Slug(raw, "remote") + "-" + ContentHash.Of(url.Trim().ToLowerInvariant())[..8];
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
    /// Where a path really leads, links resolved, so containment is decided on the directory rather than its spelling: a
    /// junction or symbolic link named as the data directory but pointing into the corpus is inside the corpus. A path
    /// not yet created resolves through its nearest existing ancestor; a link that leads nowhere or in a circle leaves the path as written.
    /// </summary>
    internal static string ResolveLinks(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var tail = new Stack<string>();
        var current = full;
        while (true)
        {
            try
            {
                if (Directory.Exists(current))
                    return Rejoin(Directory.ResolveLinkTarget(current, returnFinalTarget: true)?.FullName ?? current, tail);
                if (File.Exists(current))
                    return Rejoin(File.ResolveLinkTarget(current, returnFinalTarget: true)?.FullName ?? current, tail);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return full;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
                return full;
            tail.Push(Path.GetFileName(current));
            current = parent;
        }
    }

    /// <summary>The resolved ancestor with the segments that did not exist yet put back on, outermost first.</summary>
    private static string Rejoin(string resolved, Stack<string> tail) =>
        tail.Count == 0 ? resolved : Path.Combine(new[] { resolved }.Concat(tail).ToArray());

    /// <summary>
    /// Whether a path lies inside a directory, the directory itself counting, with both resolved through any link. An
    /// index file under the corpus would be listed and indexed into itself, and every write to it would change the corpus
    /// it describes. Case matters on every file system but Windows's.
    /// </summary>
    public static bool IsInside(string path, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(ResolveLinks(directory));
        var full = Path.TrimEndingDirectorySeparator(ResolveLinks(path));
        var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(full, root, comparison)
            || full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>
    /// The index file of a corpus for one build of doclens and one way of cutting its pieces, in the corpus's folder and
    /// named by a tag of each, so two builds reading one corpus, or two servers cutting its pieces by different token
    /// counters, each keep their own index and neither discards the other's.
    /// </summary>
    public static string IndexFile(string dataDir, string corpusId, string build, string cut) =>
        Path.Combine(CorpusFolder(dataDir, corpusId), IndexFileName(build, cut));

    /// <summary>The name of a corpus's index file for one build and one cut, in the corpus's folder, whose name is the corpus id.</summary>
    public static string IndexFileName(string build, string cut) => $"{BuildIndexPrefix(build)}{CutSegment}{Tag(cut)}.db";

    /// <summary>What the name of every index file of <paramref name="build"/> begins with, whatever its cut.</summary>
    public static string BuildIndexPrefix(string build) => $"{IndexStem}{BuildSegment}{BuildTag(build)}";

    /// <summary>What the name of every index file in a corpus's folder begins with, before its build segment.</summary>
    public const string IndexStem = "index";

    /// <summary>
    /// The folder of one corpus in the data directory, named by its id and holding every file doclens keeps for it and none
    /// of any other corpus: its index of each build and cut with their companions, and its vector caches. The names inside do not
    /// repeat the id, so a path stays well within what every file system and SQLite open.
    /// </summary>
    public static string CorpusFolder(string dataDir, string corpusId) => Path.Combine(dataDir, CorporaFolderName, corpusId);

    /// <summary>The data directory's folder that holds one folder per corpus.</summary>
    public const string CorporaFolderName = "corpora";

    /// <summary>The folder model files are downloaded into, which every build and every corpus shares.</summary>
    public static string ModelsFolder(string dataDir) => Path.Combine(dataDir, "models");

    /// <summary>What an index file's name says its build is: the first twelve hex digits of the build identity's hash.</summary>
    public static string BuildTag(string build) => Tag(build);

    /// <summary>The first twelve hex digits of a name's hash, as an index file's name gives its build and its cut.</summary>
    private static string Tag(string name) => ContentHash.Of(name)[..BuildTagLength];

    /// <summary>The part of an index file's name that introduces its build's tag.</summary>
    public const string BuildSegment = ".build-";

    /// <summary>The part of an index file's name, after its build's tag, that introduces the tag of how its pieces are cut.</summary>
    public const string CutSegment = ".cut-";

    public const int BuildTagLength = 12;

    /// <summary>
    /// The vector cache of a corpus for one model profile, in this build's format, in the corpus's folder: named by the
    /// first twelve hex digits of the profile's identity and the format's version, so builds of one format share it, a
    /// build never opens a cache of another, and two profiles never share one.
    /// </summary>
    public static string VectorCacheFile(string dataDir, string corpusId, string profileIdentity) =>
        Path.Combine(CorpusFolder(dataDir, corpusId), VectorCacheFileName(profileIdentity));

    /// <summary>The name of a corpus's vector cache for one model profile, in this build's format, in the corpus's folder.</summary>
    public static string VectorCacheFileName(string profileIdentity) =>
        $"{VectorCacheStem}{profileIdentity[..BuildTagLength]}-v{VectorCache.Version}.db";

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
        var version = rest.Length > BuildTagLength ? rest[BuildTagLength..] : "";
        if (!rest[..Math.Min(rest.Length, BuildTagLength)].All(char.IsAsciiHexDigitLower) || rest.Length <= BuildTagLength + 2
            || !version.StartsWith("-v", StringComparison.Ordinal) || !version[2..].All(char.IsAsciiDigit))
            return null;
        return version[2..] == VectorCache.Version;
    }
}
