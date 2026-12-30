using DocLensMcp.Application;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>
/// The five operations, in tools/list order, the catalog whose corpus they answer from, the guard that says when the server
/// should stop, and the models the composition made for them. It holds the list and closes the corpus, the guard and the
/// models; building the operations is the composition root's job.
/// </summary>
internal sealed class ToolSet : IDisposable
{
    private readonly CorpusCatalog _catalog;
    private readonly ServerGuard _guard;
    private readonly IDisposable _models;

    public ToolSet(IReadOnlyList<IToolOperation> operations, CorpusCatalog catalog, ServerGuard guard, IDisposable models)
    {
        Operations = operations;
        _catalog = catalog;
        _guard = guard;
        _models = models;
    }

    public IReadOnlyList<IToolOperation> Operations { get; }

    /// <summary>
    /// Cancelled once the server should shut down: a newer server of its corpus for the same client asked it to, or the
    /// process that started it has ended. Exposed here, as <see cref="Watch"/> is, because Protocol may not reference the guard.
    /// </summary>
    public CancellationToken Stopping => _guard.Stopping;

    /// <summary>Starts looking, while the server serves, for a stop request left for it and for the process that started it.</summary>
    public void Watch() => _guard.Watch();

    /// <summary>
    /// Starts the startup auto-load, exposed here because Protocol may not reference the catalog. It holds the corpus turn
    /// from before this returns, so every tool call waits for it; the task completes with the reason the corpus is not
    /// open, or null.
    /// </summary>
    public Task<string?> AutoLoadAsync(CancellationToken cancellationToken) => _catalog.AutoLoadAsync(cancellationToken);

    /// <summary>Whether the startup auto-load is still running, so a call that ran out of time waiting can say why.</summary>
    public bool LoadingAtStart => _catalog.LoadingAtStart;

    /// <summary>Why no corpus is open and what to do, once a load the server made by itself has failed; null before.</summary>
    public DocLensError? NotLoaded => _catalog.NotLoaded;

    /// <summary>Whether a call has met damage in the open corpus's index, which <see cref="CatchUpAsync"/> builds again.</summary>
    public bool IndexDamaged => _catalog.IndexDamaged;

    /// <summary>
    /// Before a call that verifies the corpus, under its budget: opens the corpus again when its index was found damaged since
    /// it was opened, or with its embedding model when the model's file has arrived since it was opened without it.
    /// </summary>
    public Task CatchUpAsync(CallBudget budget) => _catalog.CatchUpAsync(budget);

    public void Dispose()
    {
        _catalog.Dispose();
        _guard.Dispose();
        _models.Dispose();
    }
}
