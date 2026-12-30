using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// Takes the text a sync deleted or replaced out of the index's files as well as its tables. The store overwrites a row
/// where it deletes it, but the text is still in three places: the full-text index, which marks a piece's words deleted
/// and drops them when it merges its segments; the log, which keeps a page as each commit wrote it; and the unused middle
/// of a page, where SQLite can leave a copy of a row it moved to another page. Merging the full-text index and emptying
/// the log clear the first two; writing the file again from its rows clears the third, gives back the space, and costs
/// twice as much. So an index of at most <see cref="RewrittenAtOnce"/> is written again by the sync that deleted the text,
/// and a larger one by the next load. Each change is counted in the transaction that makes it, so what one server
/// could not erase, because it ended or another kept the file in use, is erased by the next sync or load.
/// </summary>
internal sealed class TextErasure : Repository
{
    /// <summary>The largest index, in bytes, a sync writes again whole: about a seventh of a second's work.</summary>
    public const long RewrittenAtOnce = 8 * 1024 * 1024;

    /// <summary>How many changes deleted or replaced text, and up to which of them the file has been written again.</summary>
    private const string DeletedKey = "text_deleted", ErasedKey = "text_erased";

    /// <summary>The change up to which this connection has emptied the log.</summary>
    private string? _emptied;

    /// <summary>Whether this connection has erased what was due once: the first time is the load's, whatever the index's size.</summary>
    private bool _loaded;

    public TextErasure(CorpusStore store) : base(store) { }

    /// <summary>Counts, in the caller's transaction, a document whose stored text it deletes or replaces.</summary>
    public void MarkDue() => MarkDue(Store);

    /// <summary>Counts the text of a whole index <paramref name="store"/> discards.</summary>
    internal static void MarkDue(CorpusStore store) =>
        store.Execute($"INSERT INTO meta(key, value) VALUES ('{DeletedKey}', 1) ON CONFLICT(key) DO UPDATE SET value = value + 1");

    /// <summary>
    /// At the end of a sync, erases what has been counted and not erased yet. Returns why it could not, and the next call
    /// tries again; null when nothing is left for now.
    /// </summary>
    public string? Erase()
    {
        var (deleted, erased) = Store.GetMeta(DeletedKey, ErasedKey);
        if (deleted != erased)
        {
            var whole = !_loaded || Store.Bytes <= RewrittenAtOnce;
            if (!whole && deleted == _emptied)
                return null;
            try
            {
                Store.Execute("INSERT INTO units_fts(units_fts) VALUES ('optimize')");
                if (whole)
                    Store.Execute("VACUUM");
                if (!Store.EmptyLog())
                    return "another server kept its log in use";
                if (whole)
                    Store.SetMeta(ErasedKey, deleted);
            }
            catch (SqliteException ex)
            {
                return ex.Message;
            }
        }
        (_loaded, _emptied) = (true, deleted);
        return null;
    }
}
