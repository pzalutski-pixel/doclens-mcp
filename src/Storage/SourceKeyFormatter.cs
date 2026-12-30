namespace DocLensMcp.Storage;

/// <summary>
/// Turns stored source ids into the addresses an agent sees, and caller
/// addresses back into stored ids. Source ids are relative by default to save
/// tokens; DOCLENS_ABSOLUTE_PATHS prefixes the corpus root.
/// </summary>
internal sealed class SourceKeyFormatter
{
    private readonly bool _absolutePaths;
    private readonly string? _corpusPath;
    private readonly bool _local;

    /// <summary>
    /// <paramref name="local"/> says whether the corpus is files on this machine, the only case where an absolute path
    /// means anything. The source spec decides it; this class never guesses it from the path's spelling.
    /// </summary>
    public SourceKeyFormatter(bool absolutePaths, string? corpusPath, bool local)
    {
        _absolutePaths = absolutePaths;
        _corpusPath = corpusPath;
        _local = local;
    }

    public string SourceId(string sourceId)
    {
        if (!_absolutePaths || _corpusPath == null || !_local)
            return sourceId;
        return Path.GetFullPath(Path.Combine(_corpusPath, sourceId)).Replace('\\', '/');
    }

    /// <summary>The key of one piece: its document, its heading path and its position under that path.</summary>
    public string PieceKey(string sourceId, string headingPath, int position) =>
        new SourceKey(SourceId(sourceId), headingPath) { Position = position }.Format();

    /// <summary>The key of one section: its document and its heading path.</summary>
    public string SectionKey(string sourceId, string headingPath) =>
        new SourceKey(SourceId(sourceId), headingPath).Format();

    /// <summary>
    /// Accepts an absolute path inside the corpus as well as the relative id. A path outside it is given back as written, as is
    /// one on another drive, where <c>/docs</c> stands when the server was started on another drive than the corpus's, and one
    /// this machine cannot form.
    /// </summary>
    public string Relativize(string id)
    {
        if (_corpusPath == null || !Path.IsPathRooted(id))
            return id;
        try
        {
            var rel = Path.GetRelativePath(_corpusPath, id).Replace('\\', '/');
            return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? id : rel;
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
        {
            return id;
        }
    }
}
