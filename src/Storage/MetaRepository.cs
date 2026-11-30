using System.Globalization;

namespace DocLensMcp.Storage;

/// <summary>
/// The <c>meta</c> key/value table behind names, so no caller anywhere else
/// spells a meta key as a bare string.
/// </summary>
internal sealed class MetaRepository : Repository
{
    public MetaRepository(CorpusStore store) : base(store) { }

    public string? CorpusId
    {
        get => Store.GetMeta("corpus_id");
        set => Store.SetMeta("corpus_id", value);
    }

    public string? CorpusPath
    {
        get => Store.GetMeta("corpus_path");
        set => Store.SetMeta("corpus_path", value);
    }

    public string? Connector
    {
        get => Store.GetMeta("connector");
        set => Store.SetMeta("connector", value);
    }

    public string? LastVerifiedAt
    {
        get => Store.GetMeta("last_verified_at");
        set => Store.SetMeta("last_verified_at", value);
    }

    /// <summary>
    /// Which full-text index this is and how many writes it has taken, each counted in the same transaction as the write,
    /// so what is read from the index, such as its vocabulary or its pieces' texts, is current for as long as the version
    /// is unchanged, whichever process wrote it. The count starts again when the file is emptied and built again, and the
    /// generation then changes, so a version never repeats. Both are read in one statement, from one snapshot.
    /// </summary>
    public TextVersion TextVersion
    {
        get
        {
            var (generation, count) = Store.GetMeta(CorpusStore.GenerationKey, "text_writes");
            return new TextVersion(generation ?? "",
                long.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var writes) ? writes : 0);
        }
    }

    /// <summary>Counts one write to the full-text index.</summary>
    public void CountTextWrite() =>
        Store.Execute("INSERT INTO meta(key, value) VALUES ('text_writes', 1) ON CONFLICT(key) DO UPDATE SET value = value + 1");
}

/// <summary>A version of an index's full text: the generation of the file's schema, and the writes counted since it was built.</summary>
internal sealed record TextVersion(string Generation, long Writes);
