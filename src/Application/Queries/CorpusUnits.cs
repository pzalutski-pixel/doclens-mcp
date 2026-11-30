using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>One stored piece: its key, exactly as search and get name it, and the text the index holds for it.</summary>
internal sealed record StoredUnit(string Key, string Text);

/// <summary>
/// The pieces the index holds for one document, in document order, which the eval finds its gold quotes
/// in. It only reads.
/// </summary>
internal sealed class CorpusUnits
{
    private readonly ICorpusContextProvider _corpus;

    public CorpusUnits(ICorpusContextProvider corpus)
    {
        _corpus = corpus;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    /// <summary>The live pieces of <paramref name="sourceId"/>, or null when the corpus holds no such document.</summary>
    public IReadOnlyList<StoredUnit>? InDocument(string sourceId)
    {
        if (Corpus.Sources.FindLive(sourceId) == null)
            return null;
        return Corpus.Units.LiveInSource(sourceId)
            .Select(u => new StoredUnit(Corpus.Keys.PieceKey(u.SourceId, u.HeadingPath, u.Position), u.Text))
            .ToList();
    }
}
