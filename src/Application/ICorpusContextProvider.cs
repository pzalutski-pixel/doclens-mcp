using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Supplies the loaded corpus on every call rather than once. Queries are built at startup and
/// <c>load_corpus</c> can replace the corpus while the server runs, so a query asks each time
/// instead of capturing an <see cref="ICorpusContext"/>.
/// </summary>
internal interface ICorpusContextProvider
{
    /// <summary>The loaded corpus, or null when none is loaded.</summary>
    OpenedCorpus? Current { get; }

    /// <summary>
    /// The loaded corpus. Throws <see cref="CorpusNotLoadedException"/> when none is loaded, which the
    /// protocol layer reports to the client.
    /// </summary>
    ICorpusContext Require();

    /// <summary>Why the startup auto-load left no corpus open; null when it loaded one, or when none was configured.</summary>
    string? AutoLoadProblem { get; }
}
