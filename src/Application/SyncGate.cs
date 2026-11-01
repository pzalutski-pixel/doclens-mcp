using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Application;

/// <summary>
/// The gate every tool call passes through. A call first takes the corpus turn, so it never interleaves with
/// another call or a load; then, in strict mode, it verifies the corpus against its sources, and a failure
/// surfaces as VERIFICATION_FAILED, never as an unverified answer; in manual mode a call only checks that a
/// corpus is loaded.
/// </summary>
internal sealed class SyncGate
{
    private readonly ICorpusContextProvider _corpus;
    private readonly CorpusTurn _turn;
    private readonly EmbeddingWorker _embeddings;
    private readonly DocLensConfig _config;

    public SyncGate(ICorpusContextProvider corpus, CorpusTurn turn, EmbeddingWorker embeddings, DocLensConfig config)
    {
        _corpus = corpus;
        _turn = turn;
        _embeddings = embeddings;
        _config = config;
    }

    /// <summary>Takes the corpus turn for one tool call, until the call's token ends the wait; disposing the result lets it go.</summary>
    public Task<IDisposable> TakeTurnAsync(CancellationToken cancellationToken) => _turn.TakeAsync(cancellationToken);

    /// <summary>
    /// The report of the last verification that finished, for the answer contract and health_check; null
    /// until one has. A verification that fails part way leaves it unchanged, so a failed load that keeps
    /// the previous corpus open keeps that corpus's report.
    /// </summary>
    public SyncReport? LastSyncReport { get; private set; }

    /// <summary>
    /// Verifies before a query unless the sync mode is manual, and returns whether it did. The budget
    /// widens to a load's when the work is a load's: re-reading most of the corpus or more than a call's
    /// share of documents. A piece the sync left without a vector is embedded in the background; a load
    /// starts its own run once it is open.
    /// </summary>
    public async Task<bool> VerifyAsync(CallBudget budget)
    {
        var pipeline = Pipeline();
        if (_config.Sync == SyncMode.Manual)
            return false;
        await RunAsync(pipeline, budget, force: false);
        _embeddings.Start();
        return true;
    }

    /// <summary>
    /// The full verification a load runs in either sync mode, since a load is when doclens is told to read
    /// the sources. Its budget is a load's already, so nothing widens it.
    /// </summary>
    public Task VerifyLoadedAsync(bool force, CallBudget budget) => RunAsync(Pipeline(), budget, force);

    /// <summary>The loaded corpus's pipeline. An opened corpus always has one, so the only failure is no corpus.</summary>
    private IngestionPipeline Pipeline() =>
        (_corpus.Current ?? throw new CorpusNotLoadedException()).Pipeline;

    /// <summary>
    /// One verification under <paramref name="budget"/>, which widens to a load's bound, naming the rule,
    /// when the sync turns out to be a load's work.
    /// </summary>
    private async Task RunAsync(IngestionPipeline pipeline, CallBudget budget, bool force)
    {
        var cancellationToken = budget.Token;
        try
        {
            // A sync that must read or remove most of the corpus, or more than a call's share of
            // documents, is a load's work and widens the budget. Whether the budget ran out, rather than
            // the server stopping, decides whether a source the whole call went to is recorded as such.
            LastSyncReport = await pipeline.SyncAsync(cancellationToken, force, loadsWork: budget.WidenToLoad,
                ranOut: () => budget.RanOut);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's timeout or shutdown, not the sources: it stays a cancellation.
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && IsSourceVerificationFailure(ex))
        {
            // A read that failed after the call's time ran out failed because of the timeout, not the
            // sources, so it is a timeout, never VERIFICATION_FAILED.
            throw new OperationCanceledException("the call was cancelled while the corpus was verified", ex, cancellationToken);
        }
        catch (VerificationFailedException)
        {
            // Already stated; re-wrapping would bury the original message.
            throw;
        }
        catch (Exception ex) when (IsSourceVerificationFailure(ex))
        {
            throw new VerificationFailedException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Whether an exception means the sources could not be verified: a source problem as
    /// <see cref="SourceFailure.IsSourceProblem"/> defines it, or a failed index write. A single unreadable
    /// source never reaches here, and anything else is a defect in doclens, left to propagate as INTERNAL_ERROR.
    /// </summary>
    private static bool IsSourceVerificationFailure(Exception ex) =>
        SourceFailure.IsSourceProblem(ex) || ex is SqliteException;
}
