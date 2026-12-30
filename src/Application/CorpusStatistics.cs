using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>The totals load_corpus, map and health_check report: of the corpus, or of a part of it.</summary>
internal sealed class CorpusStatistics
{
    private readonly ICorpusContextProvider _corpus;

    public CorpusStatistics(ICorpusContextProvider corpus)
    {
        _corpus = corpus;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    public CorpusCounts Counts(Scope scope) => new(
        Corpus.Sources.Count(scope),
        Corpus.Units.Count(scope),
        Corpus.Sources.CountWithWarnings(scope));
}
