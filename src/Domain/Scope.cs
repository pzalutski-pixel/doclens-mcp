namespace DocLensMcp.Domain;

/// <summary>
/// The part of a corpus a question is asked of: a document, whose id is <paramref name="Path"/>; a folder, whose
/// documents' ids start with it and a /; or the whole corpus, whose path is empty.
/// </summary>
internal sealed record Scope(string Path)
{
    public static readonly Scope Corpus = new("");

    public bool IsCorpus => Path.Length == 0;

    /// <summary>
    /// The scope a caller's path names, read as a source id is: relative or in full, which
    /// <paramref name="relativize"/> makes relative, with any slash, one at the end or none. An empty path and <c>.</c>
    /// are the whole corpus; a path with a <c>..</c> segment is none.
    /// </summary>
    public static Scope? Of(string path, Func<string, string> relativize) => SourceKey.Normalized(path, relativize) is { } id
        ? new Scope(string.Join('/', id.Split('/').Where(part => part is not ("" or "."))))
        : null;
}
