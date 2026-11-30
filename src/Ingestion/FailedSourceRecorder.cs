using DocLensMcp.Storage;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Records a listed source that could not be fetched or parsed: the exception's type and a message
/// with the corpus's paths reduced to source ids. The source keeps its units and stored version,
/// and every answer says so. A source that could not be read is read again by the next sync;
/// one that could not be parsed is not, since the failure is a property of its text, so it stores the
/// signal it was listed with and waits until that moves or <c>load_corpus</c> forces a read, as does
/// one that took the whole of two calls' time in a row (<see cref="RecordOutOfTime"/>). The signal names no build, since another build rebuilds the index and so reads it again. A parse
/// failure is logged at Error with its stack, since the format may be at fault, a read failure at
/// Warning, and a repeat of the same failure only at Debug.
/// </summary>
internal sealed class FailedSourceRecorder
{
    private readonly ICorpusContext _context;
    private readonly string _connector;
    private readonly ILog _log;

    /// <summary>Records failures of <paramref name="connector"/>'s sources.</summary>
    public FailedSourceRecorder(ICorpusContext context, string connector, ILog log)
    {
        _context = context;
        _connector = connector;
        _log = log;
    }

    public void Record(SourceItem item, Exception ex, string now)
    {
        var failure = SourceFailure.Describe(ex, item.Id, item.Uri, _context.CorpusPath);
        var parse = ex is DocumentParseException;
        var again = _context.Sources.FailureOf(item.Id) == failure;
        using (var tx = _context.BeginImmediate())
        {
            _context.Sources.MarkFailed(item.Id, _connector, item.Uri, DefaultTitle(item.Id), item.ContentType, failure,
                parse ? item.Signal : null, now);
            tx.Commit();
        }
        if (parse && !again)
            _log.Error($"sync: could not parse {item.Id}: {ex.InnerException}");
        else if (parse)
            _log.Debug($"sync: could not parse {item.Id} again, as before ({ex.InnerException?.GetType().Name})");
        else if (!again)
            _log.Warn($"sync: could not read {item.Id} ({ex.GetType().Name}); what the index holds for it is kept, and it is read again on the next sync");
        else
            _log.Debug($"sync: could not read {item.Id} again, as before ({ex.GetType().Name})");
    }

    /// <summary>
    /// Records a source that two calls in a row spent their whole time on, each reading it first and running out, so the
    /// next would spend its time the same way. Like one that could not be parsed, it keeps what the index holds for it,
    /// stores the signal it was listed with and waits until that moves or <c>load_corpus</c> forces a read, which has a
    /// load's bound; every answer says so.
    /// </summary>
    public void RecordOutOfTime(SourceItem item, string now)
    {
        var failure = SourceFailure.Describe(new TimeoutException(
                $"two calls in a row ran out of time while {item.Id} was read and cut into pieces; it is read again once "
                + "it changes, or by load_corpus with force"),
            item.Id, item.Uri, _context.CorpusPath);
        using (var tx = _context.BeginImmediate())
        {
            _context.Sources.MarkFailed(item.Id, _connector, item.Uri, DefaultTitle(item.Id), item.ContentType, failure,
                item.Signal, now);
            tx.Commit();
        }
        _log.Warn($"sync: two calls in a row ran out of time while {item.Id} was read; what the index holds for it is kept until it changes or load_corpus forces a read");
    }

    /// <summary>What a document with no title of its own is called: the last part of its id, without the extension.</summary>
    public static string DefaultTitle(string sourceId)
    {
        var name = sourceId[(sourceId.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}
