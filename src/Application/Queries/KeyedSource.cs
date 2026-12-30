using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>Finds the document a key names among those the corpus holds.</summary>
internal static class KeyedSource
{
    /// <summary>
    /// The first reading of <paramref name="key"/> whose source id names a document of <paramref name="corpus"/>, with that
    /// document; null when none does. A source id written as a full path inside the corpus is read as its relative id.
    /// </summary>
    public static (SourceKey Key, SourceRow Source)? Find(string key, ICorpusContext corpus)
    {
        foreach (var reading in SourceKey.Readings(key, corpus.Keys.Relativize))
        {
            if (corpus.Sources.Find(reading.SourceId) is { } source)
                return (reading, source);
        }
        return null;
    }
}
