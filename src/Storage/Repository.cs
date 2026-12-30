namespace DocLensMcp.Storage;

/// <summary>
/// The shared base of every repository: the open store, the parameterised IN list a table group's reads need, and the
/// condition that keeps them to a scope. SQL lives here and in the repositories, nowhere else in the source.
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

    /// <summary>
    /// The condition that the source id in <paramref name="column"/> lies in <paramref name="scope"/>, whose path is
    /// the parameter <c>$scope</c>. A folder's documents are the ids from its path and a / up to its path and a 0, the
    /// character that sorts next, so the path is compared as it is, no character of it a pattern's, and an index on the
    /// column serves.
    /// </summary>
    protected static string In(Scope scope, string column) =>
        scope.IsCorpus ? "true" : $"({column} = $scope OR ({column} > $scope || '/' AND {column} < $scope || '0'))";
}
