using DocLensMcp.Contracts;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// The one slot holding the loaded corpus. Only <see cref="CorpusCatalog"/> fills and empties it; it is
/// separate from the catalog so that everything reading the corpus through
/// <see cref="ICorpusContextProvider"/> cannot open, close or switch one.
/// </summary>
internal sealed class CorpusContextHolder : ICorpusContextProvider
{
    public OpenedCorpus? Current { get; private set; }

    public string? AutoLoadProblem { get; private set; }

    public ICorpusContext Require() => Current ?? throw new CorpusNotLoadedException();

    /// <summary>Publishes a freshly opened corpus; the previous one is the caller's to dispose.</summary>
    public void Open(OpenedCorpus opened) => Current = opened;

    /// <summary>Empties the slot; nothing is open until the next load.</summary>
    public void Close() => Current = null;

    /// <summary>Puts back the corpus a failed load was replacing, or nothing when none was open.</summary>
    public void Restore(OpenedCorpus? previous) => Current = previous;

    /// <summary>Records why the startup auto-load left no corpus open.</summary>
    public void Failed(string problem) => AutoLoadProblem = problem;
}
