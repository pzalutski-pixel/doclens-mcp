using System.Diagnostics;
using System.Text.Json;
using DocLensMcp.Storage;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Query-time synchronization of the corpus with its sources, in seven steps: list, diff on the
/// signal (<see cref="SyncDiff"/> decides, this class acts), fetch only what the signal says changed,
/// parse and cut into pieces, hash, reconcile the units, and remove what is gone. The diff makes a call cost the size of
/// the change, not the corpus: an unchanged source is never read. Each source gets one immediate
/// transaction, every read and write goes through a repository, and a source that cannot be read
/// degrades only itself; only a failed listing fails the sync.
/// </summary>
internal sealed class IngestionPipeline
{
    private readonly ISourceConnector _connector;
    private readonly FormatRegistry _formats;
    private readonly DocumentParser _parser;
    private readonly ICorpusContext _context;
    private readonly UnitReconciler _units;
    private readonly PieceCutter _cutter;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILog _log;
    private readonly SyncReporter _reporter;
    private readonly FailedSourceRecorder _failed;

    /// <summary>The source and version a call's time last ran out on while it was the first its sync read, until it is recorded.</summary>
    private string? _ranOutOn;

    /// <summary>Pieces are cut as <paramref name="sizing"/> says, which the index records it was cut by.</summary>
    public IngestionPipeline(ISourceConnector connector, FormatRegistry formats, ICorpusContext context, PieceSizing sizing,
        Func<DateTimeOffset> clock, ILog log)
    {
        _connector = connector;
        _formats = formats;
        _parser = new DocumentParser(formats);
        _context = context;
        _cutter = new PieceCutter(sizing);
        _units = new UnitReconciler(context);
        _clock = clock;
        _log = log;
        _reporter = new SyncReporter(clock, log);
        _failed = new FailedSourceRecorder(context, connector.Name, log);
    }

    /// <summary>
    /// The one thing a short listing costs: everything it did not name stays.
    /// Removing a source deletes its pieces, and a permission change is not a reason to do that.
    /// </summary>
    public const string IncompleteListingReason = "the source listing was incomplete; removals were not applied";

    /// <summary>
    /// One synchronization. <paramref name="force"/> makes the diff treat every listed source as
    /// changed, so each is read whatever its signal says and the content hash still decides whether
    /// any unit is re-ingested: the way past an edit that keeps size and modified time.
    /// <paramref name="loadsWork"/> is told, once the diff is known and before anything is read, when
    /// what the sync must read or remove is a load's work, and by which rule (<see cref="SyncDiff.LoadsWorkOf"/>).
    /// <paramref name="ranOut"/> says whether the call's own time is what cancelled <paramref name="cancellationToken"/>,
    /// which decides what a source the call ran out on while it was the first the sync read becomes (<see cref="RanOutOn"/>);
    /// one the call ran out on later stays first for the next call, which so goes on from it.
    /// </summary>
    public async Task<SyncReport> SyncAsync(CancellationToken cancellationToken, bool force, Action<LoadsWork> loadsWork,
        Func<bool> ranOut)
    {
        var sw = Stopwatch.StartNew();
        var now = Timestamps.Format(_clock());
        var counters = new SyncCounters();
        var listing = await _connector.ListAsync(cancellationToken); // step 1: what is there, nothing read
        var plan = SyncDiff.Plan(_context, listing.Items, now, counters, force);
        if (SyncDiff.LoadsWorkOf(plan.Fetch.Count + plan.Gone.Count, listing.Items.Count) is { } rule)
            loadsWork(rule);
        var fetched = 0;
        var first = true;

        foreach (var item in plan.Fetch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await ApplyAsync(item, now, plan, counters, force, cancellationToken))
                    fetched++;
            }
            catch (Exception ex) when (SourceFailure.IsSourceProblem(ex) && !cancellationToken.IsCancellationRequested)
            {
                // Its transaction never committed: the index holds what the last good read left.
                _failed.Record(item, ex, now);
                counters.SourcesFailed++;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested
                                       && (ex is OperationCanceledException || SourceFailure.IsSourceProblem(ex)))
            {
                // The call was cancelled while the source was read, parsed, cut or stored, so what the read
                // threw is the cancellation's doing, not the source's.
                if (first && ranOut())
                    RanOutOn(item, now);
                throw new OperationCanceledException($"the call was cancelled while {item.Id} was read", ex, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The store's problem or doclens's, not the source's: the sync stops, naming the source.
                _log.Error($"sync: failed {item.Id} ({ex.GetType().Name})");
                throw;
            }
            first = false;
        }

        var reasons = Remove(plan, listing.Incomplete, counters, cancellationToken);
        _context.Meta.LastVerifiedAt = now;
        // The tables already answer without the text this sync deleted, so a file it could not leave yet fails no answer.
        if (_context.Erasure.Erase() is { } problem)
            _log.Warn($"index: text deleted from the documents is not yet erased from the index's file ({problem}); the next sync tries again");
        sw.Stop();
        return _reporter.Build(listing, fetched, counters, sw.Elapsed, reasons);
    }

    /// <summary>
    /// A source a call's time ran out on while it was the first the sync read, so the whole call went to it. Once is no
    /// evidence, since the time may have gone to something else, so it is read again by the next call. The second time
    /// in a row at the same version, every call after would spend its time the same way, so it is recorded as such
    /// (<see cref="FailedSourceRecorder.RecordOutOfTime"/>) and the calls after it go on past it.
    /// </summary>
    private void RanOutOn(SourceItem item, string now)
    {
        var version = item.Id + "\n" + item.Signal;
        if (_ranOutOn != version)
        {
            _ranOutOn = version;
            return;
        }
        _ranOutOn = null;
        _failed.RecordOutOfTime(item, now);
    }

    /// <summary>
    /// A source's text as it is now, read for an answer rather than the index: fetched through the connector and decoded
    /// by its format as a sync decodes it, with when the source says the version read was made. Null when no format
    /// reads its content type.
    /// </summary>
    public async Task<(string Text, DateTimeOffset? Made)?> ReadTextAsync(string id, CancellationToken cancellationToken)
    {
        var payload = await _connector.FetchAsync(id, cancellationToken);
        if (!_formats.Supports(payload.ContentType))
            return null;
        return (_formats.For(payload.ContentType).Decode(payload.Content).Text, payload.SignalTime);
    }

    /// <summary>
    /// Steps 3 to 6 for one source the diff asked for: fetch, parse, hash and, when the text moved,
    /// the units, in one transaction. Returns whether the source was read into the corpus.
    /// </summary>
    private async Task<bool> ApplyAsync(SourceItem item, string now, SyncPlan plan, SyncCounters counters, bool force,
        CancellationToken cancellationToken)
    {
        if (!_formats.Supports(item.ContentType))
        {
            StoreUnread(item, now, counters, cancellationToken);
            return false;
        }
        var payload = await _connector.FetchAsync(item.Id, cancellationToken);
        var warnings = new List<string>();
        var document = await _parser.ParseAsync(payload, warnings, cancellationToken);
        var title = document?.Title ?? FailedSourceRecorder.DefaultTitle(payload.Id);
        var pieces = document == null ? new List<Piece>() : _cutter.Cut(document, title, cancellationToken);
        using var tx = _context.BeginImmediate();
        var current = _context.Sources.Find(payload.Id);
        if (!force && current is { Failure: null } && current.Version == payload.Signal)
        {
            // Another session applied this version between our list and our lock. The read was paid
            // for, but nothing was read into the corpus, so it counts as an unchanged source, as the
            // hash step counts one, and not as a fetch.
            counters.SourcesReadUnchanged++;
            counters.Skipped += plan.UnitCounts.GetValueOrDefault(payload.Id);
            tx.Commit();
            return false;
        }
        if (Hash(payload, document, current, now, plan, counters))
        {
            tx.Commit();
            return true;
        }
        var before = counters.Snapshot();
        ApplyUnits(payload, document, title, pieces, warnings, current?.Title, now, counters, cancellationToken);
        Commit(tx, payload.Id, current, before, counters);
        return true;
    }

    /// <summary>
    /// Stores a source of a type this build has no format for, with the warning that says so, without
    /// opening it: opening could only fail (it may be locked, huge, or both), and its content could not
    /// become pieces anyway. Any pieces the index holds for it are removed.
    /// </summary>
    private void StoreUnread(SourceItem item, string now, SyncCounters counters, CancellationToken cancellationToken)
    {
        using var tx = _context.BeginImmediate();
        var current = _context.Sources.Find(item.Id);
        var before = counters.Snapshot();
        _context.Sources.Upsert(item.Id, _connector.Name, item.Uri, FailedSourceRecorder.DefaultTitle(item.Id), item.Signal, "",
            ContentHash.Of(""), item.ContentType, "{}", null, null, null,
            JsonSerializer.Serialize(new[] { DocumentParser.Unsupported(item.Id, item.ContentType) }), now);
        _units.Reconcile(item.Id, "", Array.Empty<Piece>(), counters, cancellationToken);
        Commit(tx, item.Id, current, before, counters);
    }

    /// <summary>
    /// Counts and commits a source just written into the index: a new one, or one in place of what
    /// <paramref name="stored"/> held, whose text is then due to be erased.
    /// </summary>
    private void Commit(CorpusTransaction tx, string id, SourceRow? stored, SyncCounters before, SyncCounters counters)
    {
        var isNew = stored == null || stored.NeverRead;
        if (isNew)
            counters.SourcesAdded++;
        else
            counters.SourcesChanged++;
        if (stored != null)
            _context.Erasure.MarkDue();
        tx.Commit();
        _reporter.Source(isNew ? "added" : "changed", id, before, counters);
    }

    /// <summary>The time of a document's version: when its source says this version was made.</summary>
    private static string TimeOf(DocumentPayload payload) =>
        payload.SignalTime is { } at ? Timestamps.Format(at) : "";

    /// <summary>
    /// Step 5: the bytes against the stored hash. A source whose signal moved but whose bytes did not
    /// costs one read and no unit work: the signal, its time and the fields stated about the document
    /// are rewritten from what was just read, and the units stay as they are.
    /// </summary>
    private bool Hash(DocumentPayload payload, StructuredDocument? document, SourceRow? current,
        string now, SyncPlan plan, SyncCounters counters)
    {
        if (document == null || current == null || current.ContentHash != ContentHash.Of(payload.Content.Span))
            return false;
        _context.Sources.TouchSignal(payload.Id, payload.Signal, TimeOf(payload), payload.Uri, payload.ContentType,
            SourceFields.Metadata(document), SourceFields.Status(document), SourceFields.Date(document), now);
        counters.SourcesReadUnchanged++;
        counters.Skipped += plan.UnitCounts.GetValueOrDefault(payload.Id);
        return true;
    }

    /// <summary>
    /// Step 6: the source row, then its pieces against the units already stored for it. A piece's full-text row holds its
    /// document's title, so a title other than <paramref name="storedTitle"/> rewrites the rows of the pieces it already
    /// has, and the reconcile gives each the key of the text it is now embedded from.
    /// </summary>
    private void ApplyUnits(DocumentPayload payload, StructuredDocument? document, string title, IReadOnlyList<Piece> pieces,
        List<string> warnings, string? storedTitle, string now, SyncCounters counters, CancellationToken cancellationToken)
    {
        // A format's own warnings are the source's: an HTML file whose comment never ends held text
        // this build could not read, and the answer says so.
        if (document != null)
            warnings.AddRange(document.Warnings);
        _context.Sources.Upsert(payload.Id, _connector.Name, payload.Uri, title, payload.Signal, TimeOf(payload),
            ContentHash.Of(payload.Content.Span), payload.ContentType, SourceFields.Metadata(document),
            SourceFields.Status(document), SourceFields.Date(document), SourceFields.Lines(document),
            warnings.Count == 0 ? null : JsonSerializer.Serialize(warnings), now);
        if (storedTitle != null && storedTitle != title)
            _context.Units.Retitle(payload.Id);
        _units.Reconcile(payload.Id, title, pieces, counters, cancellationToken);
    }

    /// <summary>
    /// Step 7: the stored sources the listing does not name, one transaction each —
    /// unless the listing could not see everything, in which case "not named"
    /// is not evidence of anything and the whole step is skipped and said so.
    /// A gone document's pieces go with it.
    /// </summary>
    private IReadOnlyList<string> Remove(SyncPlan plan, bool incomplete, SyncCounters counters, CancellationToken cancellationToken)
    {
        if (incomplete)
        {
            if (plan.Gone.Count > 0)
                _log.Warn($"sync: {plan.Gone.Count} source(s) were not listed, but the listing was incomplete; nothing was removed");
            return new[] { IncompleteListingReason };
        }

        foreach (var id in plan.Gone)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var tx = _context.BeginImmediate();
            if (_context.Sources.Find(id) == null)
                continue; // Another session deleted it between our list and our lock.
            var before = counters.Snapshot();
            _units.RemoveAll(id, counters);
            _context.Sources.Delete(id);
            _context.Erasure.MarkDue();
            counters.SourcesRemoved++;
            tx.Commit();
            _reporter.Source("removed", id, before, counters);
        }
        return Array.Empty<string>();
    }
}
