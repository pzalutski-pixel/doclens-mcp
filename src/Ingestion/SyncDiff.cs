using DocLensMcp.Storage;

namespace DocLensMcp.Ingestion;

/// <summary>What the diff decided: what to read and what is gone, with how many live pieces each source holds.</summary>
internal sealed record SyncPlan(List<SourceItem> Fetch, List<string> Gone, Dictionary<string, int> LiveUnits);

/// <summary>
/// Step 2 of a synchronization: the listing's signals against the stored ones. A source whose signal
/// has not moved is not read; only its verification time is touched and its units are counted as
/// skipped. A stored source the listing does not name is gone. This is where the saving comes from, so it
/// is planned here, apart from the loop in <see cref="IngestionPipeline"/> that acts on it.
/// </summary>
internal static class SyncDiff
{
    /// <summary>The most documents a sync reads or removes and is still a call's work, however large the corpus.</summary>
    public const int CallsWork = 500;

    /// <summary>
    /// Whether a sync that must read or remove <paramref name="changed"/> of the
    /// <paramref name="listed"/> documents is a load's work, bounded as a load is, and by which rule;
    /// null when it is a call's. The rules: more than half of what the listing names, or more than
    /// <see cref="CallsWork"/> documents whatever the corpus's size, since each read costs the same
    /// however many stay unread.
    /// </summary>
    public static LoadsWork? LoadsWorkOf(int changed, int listed) =>
        2 * changed > listed ? LoadsWork.MostOfTheListing
        : changed > CallsWork ? LoadsWork.MoreThanACallsShare
        : null;

    /// <summary>
    /// The plan for one synchronization. <paramref name="force"/> treats every
    /// listed source as changed, so nothing is taken on the signal's word.
    /// </summary>
    public static SyncPlan Plan(ICorpusContext context, IReadOnlyList<SourceItem> listed, string now,
        SyncCounters counters, bool force)
    {
        var known = context.Sources.SignalsById();
        var liveUnits = context.Units.LiveCountsBySource();
        var fetch = new List<SourceItem>();
        var unchanged = new List<string>();

        foreach (var item in listed)
        {
            // A source the last attempt could not read is read again whatever its signal says, so a
            // read that works clears its failure. A document that could not be parsed is not: the
            // same text fails the same way, so it waits for its signal to move.
            if (!force && known.TryGetValue(item.Id, out var stored) && !stored.Removed
                && (stored.Failed ? stored.FailedSignal == item.Signal : stored.Signal == item.Signal))
            {
                unchanged.Add(item.Id);
                counters.SourcesSkipped++;
                counters.Skipped += liveUnits.GetValueOrDefault(item.Id);
                continue;
            }
            fetch.Add(item);
        }

        if (unchanged.Count > 0)
        {
            // One transaction for every touch, so a thousand unchanged files do not cost a thousand commits.
            using var tx = context.BeginImmediate();
            foreach (var id in unchanged)
                context.Sources.TouchVerified(id, now);
            tx.Commit();
        }

        var listedIds = listed.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var gone = known.Where(s => !s.Value.Removed && !listedIds.Contains(s.Key)).Select(s => s.Key).ToList();
        return new SyncPlan(fetch, gone, liveUnits);
    }
}
