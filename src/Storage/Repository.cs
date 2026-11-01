namespace DocLensMcp.Storage;

/// <summary>
/// The shared base of every repository: the open store and the parameterised IN list a table group's reads
/// need. SQL lives here and in the repositories, nowhere else in the source.
/// </summary>
internal abstract class Repository
{
    protected Repository(CorpusStore store)
    {
        Store = store;
    }

    protected CorpusStore Store { get; }

    /// <summary>A parameterised IN list: ("$p0, $p1", [("$p0", a), ("$p1", b)]).</summary>
    protected static (string Clause, (string, object?)[] Args) InList(string prefix, IReadOnlyList<string> values)
    {
        var names = values.Select((_, i) => $"{prefix}{i}").ToArray();
        var args = values.Select((v, i) => (names[i], (object?)v)).ToArray();
        return (string.Join(", ", names), args);
    }
}
