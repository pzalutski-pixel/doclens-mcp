namespace DocLensMcp.Ingestion;

/// <summary>
/// A file the walk offers: the path it is listed under, and the file its version (size and time) is read from, which
/// for a symbolic link is the file at the end of its chain, since the link's own entry describes the link.
/// </summary>
internal readonly record struct ListedFile(string Path, FileInfo Version);

/// <summary>
/// The walk under a corpus root: every directory under it, which files it offers and what it refuses.
/// The exclude globs decide what a corpus leaves out, and a junction or symlink is judged by the real
/// path it resolves to. Every early stop is stated rather than swallowed and stops that entry alone (an
/// unreadable directory is skipped while the rest of its level is enumerated), except at the root: a
/// root that is gone or cannot be listed fails the listing. Nothing here opens a file: size, time and
/// whether an entry is a link come from its directory entry, and only reparse points and symlinks are
/// resolved, a file link's size and time then read from its target, so listing a thousand documents
/// opens none of them.
/// </summary>
internal sealed class FileSystemWalk
{
    private readonly string _root;
    private readonly ConnectorSettings _settings;
    private readonly ILog _log;
    private readonly List<string> _warnings = new();

    /// <summary>
    /// The files no include glob claims, by id: every one until the walk finds a document, then those of a document type no
    /// format reads.
    /// </summary>
    private readonly List<string> _unclaimed = new();

    /// <summary>Whether the walk has found a document.</summary>
    private bool _found;

    public FileSystemWalk(string root, ConnectorSettings settings)
    {
        _root = root;
        _settings = settings;
        _log = settings.Log;
    }

    /// <summary>What the last walk refused to enumerate, one line each.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// True when a directory could not be enumerated during the last walk. A
    /// file under it is missing from the listing because the walk is short, not
    /// because the file is gone, so nothing may be removed on the strength of
    /// that listing.
    /// </summary>
    public bool Incomplete { get; private set; }

    /// <summary>How many entries the last walk left out because the exclude globs claimed them: documents, and folders whole.</summary>
    public int Excluded { get; private set; }

    /// <summary>
    /// The files the last walk left out because no include glob claims them, counted by extension, in lower case with its dot
    /// or empty for none, the most common first: all of them when it found no document, else those of a document type no
    /// format reads. A file the exclude globs claim is not counted, since the include globs alone do not decide it.
    /// </summary>
    public IReadOnlyList<(string Extension, int Files)> LeftOut { get; private set; } = Array.Empty<(string, int)>();

    /// <summary>Every file under the root that the include globs claim and the exclude globs do not.</summary>
    public List<ListedFile> Enumerate(CancellationToken cancellationToken)
    {
        _warnings.Clear();
        Incomplete = false;
        Excluded = 0;
        _unclaimed.Clear();
        _found = false;
        // The corpus is its root: a root that is gone verifies nothing, and the call fails saying so.
        if (!Directory.Exists(_root))
            throw new DirectoryNotFoundException($"the corpus root {_root} does not exist");
        // The root counts as visited before the walk starts: a link inside it that points back at it
        // is a second way into a directory already being listed.
        var root = new DirectoryInfo(_root);
        var real = RealPath(root);
        var visited = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal) { real };
        var found = Walk(root, real, visited, cancellationToken, isRoot: true);
        LeftOut = _unclaimed.Where(id => (!_found || DocumentExtensions.IsUnread(id)) && !GlobMatcher.MatchesAny(_settings.ExcludeGlobs, id))
            .GroupBy(id => Path.GetExtension(id).ToLowerInvariant(), StringComparer.Ordinal)
            .Select(files => (Extension: files.Key, Files: files.Count()))
            .OrderByDescending(e => e.Files).ThenBy(e => e.Extension, StringComparer.Ordinal).ToList();
        return found;
    }

    public string ToSourceId(string fullPath) => Path.GetRelativePath(_root, fullPath).Replace('\\', '/');

    /// <summary>
    /// The file whose size and time are the version of the file at <paramref name="path"/>, as the listing reads them:
    /// the file at the end of its link chain when it is a symbolic link, else the file itself, each read fresh.
    /// </summary>
    public static FileInfo VersionOf(string path)
    {
        var file = new FileInfo(path);
        return Link(file) is { IsLink: true, Real: { } real } ? new FileInfo(real) : file;
    }

    // Compared with a trailing separator, so a neighbouring directory whose name
    // merely begins with the root's ("corpus-evil" next to "corpus") is outside
    // it. Case matters on every file system but Windows's.
    public bool IsInsideRoot(string fullPath)
    {
        var root = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    /// <summary>
    /// One directory, reached by <paramref name="dir"/> and really at
    /// <paramref name="realDirectory"/>: its entries as the directory lists
    /// them, each carrying its size, times and attributes, so nothing is asked
    /// of a file itself.
    /// </summary>
    private List<ListedFile> Walk(DirectoryInfo dir, string realDirectory, HashSet<string> visited, CancellationToken cancellationToken,
        bool isRoot = false)
    {
        var entries = new List<ListedFile>();
        List<FileSystemInfo> listed;
        try
        {
            listed = dir.EnumerateFileSystemInfos().ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // A root that cannot be listed is no listing at all, and fails the call; a directory under it is one warning.
            if (isRoot)
                throw new IOException($"the corpus root {_root} {(ex is DirectoryNotFoundException ? "does not exist" : "could not be listed")}", ex);
            Incomplete = true;
            _warnings.Add($"{ToSourceId(dir.FullName)}: directory could not be read, skipped");
            _log.Warn($"filesystem: skipped unreadable directory {dir.FullName} ({ex.GetType().Name})");
            return entries;
        }

        foreach (var entry in listed.OfType<FileInfo>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = entry.FullName;
            // A file no include glob claims is not a document of the corpus, and is told of when it is one of a type no
            // format reads, or when nothing is one. A file the include list claims and the exclude list takes back is a
            // document the user chose to leave out, and those are counted.
            var id = ToSourceId(file);
            if (!GlobMatcher.MatchesAny(_settings.IncludeGlobs, id))
            {
                if (!_found || DocumentExtensions.IsUnread(id))
                    _unclaimed.Add(id);
                continue;
            }
            if (GlobMatcher.MatchesAny(_settings.ExcludeGlobs, id))
            {
                Excluded++;
                continue;
            }
            var link = Link(entry);
            if (LeavesTheCorpus(entry, link) || IsTooLong(id, file))
                continue;
            // A link's own entry describes the link, its size and time the link's; the version of the file it leads
            // to is the size and time of the file at the end of its chain.
            var version = link is { IsLink: true, Real: { } real } ? new FileInfo(real) : entry;
            if (IsTooLarge(file, version))
                continue;
            entries.Add(new ListedFile(file, version));
            _found = true;
        }

        foreach (var directory in listed.OfType<DirectoryInfo>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Only the exclude list leaves things out. A folder one of its globs covers whole, as the default list
            // does a node_modules, is not entered: it may hold more files than the corpus, on every call.
            if (GlobMatcher.MatchesAllUnder(_settings.ExcludeGlobs, ToSourceId(directory.FullName)))
            {
                Excluded++;
                continue;
            }
            var link = Link(directory);
            var real = link.Real ?? Path.Combine(realDirectory, directory.Name);
            if (LeavesTheCorpus(directory, link) || !FirstVisit(directory, real, visited))
                continue;
            entries.AddRange(Walk(directory, real, visited, cancellationToken));
        }

        return entries;
    }

    /// <summary>
    /// What an entry is as a link: not one unless its directory entry says it is a reparse point or a
    /// symlink, and then where its chain ends, or nowhere when the chain is broken. A reparse point that
    /// is no link (a cloud placeholder, a deduplicated file) is read as the file it is.
    /// </summary>
    private static (bool IsLink, bool Broken, string? Real) Link(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
            return (false, false, null);
        try
        {
            if (entry.LinkTarget == null)
                return (false, false, null);
            var target = entry.ResolveLinkTarget(returnFinalTarget: true);
            return target == null ? (true, true, null) : (true, false, Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName)));
        }
        catch (IOException)
        {
            return (true, true, null);
        }
    }

    /// <summary>
    /// Whether this directory has not been walked already, judged by its real path. A junction or
    /// symlink to an ancestor stays inside the corpus, so <see cref="LeavesTheCorpus"/> lets it through,
    /// but following it would walk the same subtree again until the path length or the stack gives out.
    /// Every directory entered is remembered by its real path, so a second way in is skipped and the
    /// listing says so.
    /// </summary>
    private bool FirstVisit(DirectoryInfo directory, string real, HashSet<string> visited)
    {
        if (visited.Add(real))
            return true;
        _warnings.Add($"{ToSourceId(directory.FullName)}: directory already listed under another path, skipped");
        _log.Warn($"filesystem: skipped {directory.FullName}; it resolves to {real}, which was already listed");
        return false;
    }

    /// <summary>The corpus root's real path: the end of its link chain when it is a link, or the path itself, with no trailing separator.</summary>
    private static string RealPath(DirectoryInfo directory) =>
        Link(directory).Real ?? Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory.FullName));

    /// <summary>Whether this file's source id is longer than a source id may be; the skip is recorded, never silent.</summary>
    private bool IsTooLong(string id, string file)
    {
        if (Identifiers.SourceIdRefusal(id) is not { } refusal)
            return false;
        _warnings.Add(refusal);
        _log.Warn($"filesystem: skipped a file whose source id is {id.Length} characters: {LogText.Clip(file)}");
        return true;
    }

    /// <summary>
    /// Whether the file listed at <paramref name="path"/> is past the size cap, by the size <paramref name="version"/>
    /// states; the skip is recorded, never silent.
    /// </summary>
    private bool IsTooLarge(string path, FileInfo version)
    {
        long length;
        try
        {
            length = version.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file went away or cannot be stat'ed; the read reports that.
            return false;
        }
        if (length <= _settings.MaxFileBytes)
            return false;
        // Stated in bytes, as the cap is set: rounding to mebibytes would say "0 MiB" for any cap below one.
        _warnings.Add($"{ToSourceId(path)}: {length} bytes is over the "
            + $"{_settings.MaxFileBytes} byte DOCLENS_MAX_FILE_BYTES limit, skipped");
        _log.Warn($"filesystem: skipped {path}; {length} bytes is over the file limit");
        return true;
    }

    /// <summary>
    /// Whether this entry is a link whose real target is outside the corpus. Following one would index
    /// a neighbouring repository, or /etc, under a source id that looks local, and <c>get</c> would hand
    /// that text back. The target is resolved once, by <see cref="Link"/>, to the end of the chain,
    /// because a link to a link to outside is still outside.
    /// </summary>
    private bool LeavesTheCorpus(FileSystemInfo entry, (bool IsLink, bool Broken, string? Real) link)
    {
        if (!link.IsLink)
            return false;
        if (link.Broken)
        {
            // A broken or cyclic link resolves to nothing there is a source for.
            _warnings.Add($"{ToSourceId(entry.FullName)}: link target could not be resolved, skipped");
            _log.Warn($"filesystem: skipped unresolvable link {entry.FullName}");
            return true;
        }

        if (link.Real != null && IsInsideRoot(link.Real))
            return false;

        _warnings.Add($"{ToSourceId(entry.FullName)}: link target outside the corpus, skipped");
        _log.Warn($"filesystem: skipped link {entry.FullName} pointing outside the corpus root");
        return true;
    }
}
