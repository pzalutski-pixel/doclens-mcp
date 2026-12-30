using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>The part of the corpus a path argument names, or the error of one that names none.</summary>
internal sealed record ResolvedScope(Scope Scope, DocLensError? Error);

/// <summary>
/// Reads the path argument of a tool against the documents the open corpus holds: a folder or a document of it, or the
/// whole corpus when no path is given. A key names its document. A path that names none of these is an error that gives the
/// folders and documents closest to it, made here for every tool that takes one.
/// </summary>
internal sealed class ScopeResolver
{
    private readonly ICorpusContextProvider _corpus;

    public ScopeResolver(ICorpusContextProvider corpus)
    {
        _corpus = corpus;
    }

    /// <summary>The loaded corpus, read on every call because load_corpus can replace it.</summary>
    private ICorpusContext Corpus => _corpus.Require();

    public ResolvedScope Resolve(string? path) =>
        Scope.Of(path ?? "", Corpus.Keys.Relativize) is { } scope && (scope.IsCorpus || Corpus.Sources.AnyIn(scope))
            ? new ResolvedScope(scope, null)
            : KeyedSource.Find(path ?? "", Corpus) is var (_, source) ? new ResolvedScope(new Scope(source.Id), null)
            : new ResolvedScope(Scope.Corpus, Unknown(path ?? ""));

    private DocLensError Unknown(string path)
    {
        var ids = Corpus.Sources.Ids();
        var foldersToo = ids.Concat(ids.SelectMany(FoldersOf).Distinct(StringComparer.Ordinal));
        return new DocLensError
        {
            Code = ErrorCodes.SourceNotFound,
            Message = $"No folder or document '{QuotedText.Of(path)}' in the corpus",
            Hint = "path is a source id as map lists it, or the folders one starts with, such as docs/design; leave it out for the whole corpus.",
            // What a key names is before its first #, unless that is in the name itself.
            Context = new[] { path.Split('#')[0], path }.Distinct(StringComparer.Ordinal)
                .Select(asked => ClosestIds.To(Scope.Of(asked, Corpus.Keys.Relativize)?.Path ?? asked, foldersToo, Corpus.Keys))
                .FirstOrDefault(closest => closest != null)
        };
    }

    /// <summary>Every folder the document at <paramref name="id"/> lies in.</summary>
    private static IEnumerable<string> FoldersOf(string id)
    {
        for (var slash = id.IndexOf('/'); slash >= 0; slash = id.IndexOf('/', slash + 1))
            yield return id[..slash];
    }
}
