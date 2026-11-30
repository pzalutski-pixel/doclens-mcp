using DocLensMcp.Contracts;

namespace DocLensMcp.Application;

/// <summary>
/// Stamps the open corpus's index, each time it is opened, with its corpus, its path and the connector
/// that reads it. Keeping it here leaves opening and swapping corpora as the catalog's whole job.
/// </summary>
internal sealed class IndexMetaStamp
{
    private readonly ICorpusContextProvider _corpus;

    public IndexMetaStamp(ICorpusContextProvider corpus)
    {
        _corpus = corpus;
    }

    public void Stamp()
    {
        var corpus = _corpus.Current ?? throw new CorpusNotLoadedException();
        corpus.Meta.CorpusId = corpus.CorpusId;
        corpus.Meta.CorpusPath = CorpusLocation.Slashes(corpus.CorpusPath);
        corpus.Meta.Connector = corpus.Connector.Name;
    }
}
