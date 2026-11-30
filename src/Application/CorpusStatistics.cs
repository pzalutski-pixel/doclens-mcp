using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>The corpus totals load_corpus, map and health_check report.</summary>
internal sealed class CorpusStatistics
{
    private readonly ICorpusContextProvider _corpus;

    public CorpusStatistics(ICorpusContextProvider corpus)
    {
        _corpus = corpus;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    public CorpusCounts Counts() => new(
        Corpus.Sources.CountLive(),
        Corpus.Units.CountLive(),
        Corpus.Sources.CountLiveWithWarnings());
}
