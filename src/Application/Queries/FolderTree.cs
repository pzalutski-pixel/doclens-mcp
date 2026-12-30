namespace DocLensMcp.Application.Queries;

/// <summary>
/// A folder with documents under it: the path their ids start with, empty for the corpus, how many documents lie under it
/// and how many of those directly in it, how many pieces they are cut into, when one was last saved, and its own folders, in
/// order. A folder that holds one folder and nothing else is not one of the tree's: the folder at the end of such a chain
/// stands for it.
/// </summary>
internal sealed record FolderTree(string Path, int Documents, int Direct, int Pieces, string Saved, IReadOnlyList<FolderTree> Folders)
{
    /// <summary>How many folders the tree has, itself included.</summary>
    public int Count { get; } = 1 + Folders.Sum(f => f.Count);

    /// <summary>
    /// The tree of the folder at <paramref name="path"/>, whose documents are all of <paramref name="documents"/>, each cut
    /// into as many pieces as <paramref name="pieces"/> says, or none.
    /// </summary>
    public static FolderTree Of(string path, IReadOnlyList<SourceRow> documents, IReadOnlyDictionary<string, int> pieces)
    {
        var start = path.Length == 0 ? 0 : path.Length + 1;
        // Each document by the folder in this one that holds it, or by an empty path when it lies in this one directly.
        var inside = documents.ToLookup(d => d.Id[..Math.Max(d.Id.IndexOf('/', start), 0)], StringComparer.Ordinal);
        var folders = inside.Where(f => f.Key.Length > 0).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => Of(f.Key, f.ToList(), pieces)).ToList();
        var direct = inside[""].Count();
        if (direct == 0 && folders.Count == 1)
            return folders[0];
        return new FolderTree(path, documents.Count, direct, documents.Sum(d => pieces.GetValueOrDefault(d.Id)),
            documents.Select(d => d.SignalTime).Append("").Max(StringComparer.Ordinal)!, folders);
    }

    /// <summary>
    /// The folders a page of <paramref name="room"/> characters lists, each before its own: this one opened, then the
    /// folders under it level by level, in each level the ones that hold the most documents first, each opened when the
    /// lines of its folders still fit. So the page tells of every folder near the top before any deep one, and goes deeper
    /// where there is more to tell. When not even this one's folders fit, they are listed all the same, to be paged.
    /// </summary>
    public IReadOnlyList<FolderTree> Opened(int room, Func<FolderTree, int> size)
    {
        var opened = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new PriorityQueue<FolderTree, (int Level, int Fewer, int Order)>();
        waiting.Enqueue(this, default);
        var used = size(this);
        var order = 0;
        while (waiting.TryDequeue(out var folder, out var place))
        {
            var lines = folder.Folders.Sum(size);
            if (place.Level > 0 && used + lines > room)
                continue;
            used += lines;
            opened.Add(folder.Path);
            foreach (var inside in folder.Folders)
                waiting.Enqueue(inside, (place.Level + 1, -inside.Documents, order++));
        }
        return Listed(this).ToList();

        IEnumerable<FolderTree> Listed(FolderTree folder) =>
            opened.Contains(folder.Path) ? folder.Folders.SelectMany(Listed).Prepend(folder) : new[] { folder };
    }
}
