using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>The part of the corpus a path argument names, or the error of one that names none.</summary>
internal sealed record ResolvedScope(Scope Scope, DocLensError? Error);

/// <summary>
/// Reads the path argument of a tool against the documents the open corpus holds: a folder or a document of it, or the
/// whole corpus when no path is given. A path that names neither is an error, made here for every tool that takes one.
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
            : new ResolvedScope(Scope.Corpus, Unknown(path ?? ""));

    private static DocLensError Unknown(string path) => new()
    {
        Code = ErrorCodes.SourceNotFound,
        Message = $"No folder or document '{QuotedText.Of(path)}' in the corpus",
        Hint = "path is a source id as map lists it, or the folders one starts with, such as docs/design; leave it out for the whole corpus."
    };
}
