using System.Globalization;

namespace DocLensMcp.Ingestion;

/// <summary>
/// What a synchronization says about itself: the report a tool answers with, and the lines a reader
/// watching stderr sees. The pipeline counts what happened; this class says it.
/// </summary>
internal sealed class SyncReporter
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILog _log;

    public SyncReporter(Func<DateTimeOffset> clock, ILog log)
    {
        _clock = clock;
        _log = log;
    }

    /// <summary>The totals, and the one line that says what the whole run did.</summary>
    public SyncReport Build(SourceListing listing, int fetched, SyncCounters c, TimeSpan elapsed, IReadOnlyList<string> reasons)
    {
        var report = new SyncReport(Timestamps.Format(_clock()), listing.Items.Count, c.SourcesAdded, c.SourcesChanged,
            c.SourcesRemoved, c.Added, c.Changed, c.Renamed, c.Removed, c.Revived, c.Skipped,
            Math.Round(elapsed.TotalMilliseconds, 1), c.SourcesSkipped, c.SourcesReadUnchanged, fetched, reasons, c.SourcesFailed,
            listing.Warnings, listing.Excluded);
        if (!_log.IsEnabled(LogLevel.Information))
            return report;
        _log.Info($"sync: {report.SourcesChecked} sources checked, {fetched} fetched, "
            + $"{report.SourcesSkipped} skipped, {report.SourcesReadUnchanged} unchanged; "
            + $"{report.SourcesAdded} added, {report.SourcesChanged} changed, {report.SourcesRemoved} removed; "
            + $"units: {report.UnitsAdded} added, {report.UnitsChanged} changed, {report.UnitsRenamed} renamed, "
            + $"{report.UnitsRemoved} removed, {report.UnitsRevived} revived, {report.UnitsSkipped} skipped; "
            + $"{report.DurationMs.ToString("0.0", CultureInfo.InvariantCulture)} ms");
        return report;
    }

    /// <summary>One line for a source whose state changed, with what it did to the units.</summary>
    public void Source(string outcome, string sourceId, SyncCounters before, SyncCounters after)
    {
        if (_log.IsEnabled(LogLevel.Information))
            _log.Info($"sync: {outcome} {sourceId} ({after.Since(before)})");
    }
}
