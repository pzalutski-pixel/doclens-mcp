namespace DocLensMcp.Ingestion;

/// <summary>
/// What one synchronization did, counted as it goes. The pipeline keeps one of
/// these for the whole run and takes a snapshot around each source, so a
/// source's own share is the difference between two of them.
/// </summary>
internal sealed class SyncCounters
{
    public int SourcesAdded, SourcesChanged, SourcesRemoved, SourcesSkipped, SourcesReadUnchanged, SourcesFailed;
    public int Added, Changed, Renamed, Removed, Revived, Skipped;

    /// <summary>The counters as they stand, so one source's own share can be read back out of the running totals.</summary>
    public SyncCounters Snapshot() => (SyncCounters)MemberwiseClone();

    public string Since(SyncCounters before) =>
        $"units: {Added - before.Added} added, {Changed - before.Changed} changed, "
        + $"{Renamed - before.Renamed} renamed, {Removed - before.Removed} removed, "
        + $"{Revived - before.Revived} revived";
}
