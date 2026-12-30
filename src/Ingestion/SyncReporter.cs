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

    /// <summary>The most extensions named of the files a listing left out.</summary>
    private const int MostExtensions = 5;

    /// <summary>
    /// The totals, and the one line that says what the whole run did; <paramref name="reasons"/>, what it could not do, with
    /// why there is nothing to answer from when the listing found no document.
    /// </summary>
    public SyncReport Build(SourceListing listing, int fetched, SyncCounters c, TimeSpan elapsed, IReadOnlyList<string> reasons)
    {
        var report = new SyncReport(Timestamps.Format(_clock()), listing.Items.Count, c.SourcesAdded, c.SourcesChanged,
            c.SourcesRemoved, c.Added, c.Changed, c.Removed, c.Skipped,
            Math.Round(elapsed.TotalMilliseconds, 1), c.SourcesSkipped, c.SourcesReadUnchanged, fetched,
            NoDocuments(listing) is { } none ? reasons.Append(none).ToList() : reasons, c.SourcesFailed,
            listing.Warnings, listing.Excluded, UnreadTypes(listing));
        if (!_log.IsEnabled(LogLevel.Information))
            return report;
        _log.Info($"sync: {report.SourcesChecked} sources checked, {fetched} fetched, "
            + $"{report.SourcesSkipped} skipped, {report.SourcesReadUnchanged} unchanged; "
            + $"{report.SourcesAdded} added, {report.SourcesChanged} changed, {report.SourcesRemoved} removed; "
            + $"units: {report.UnitsAdded} added, {report.UnitsChanged} changed, "
            + $"{report.UnitsRemoved} removed, {report.UnitsSkipped} skipped; "
            + $"{report.DurationMs.ToString("0.0", CultureInfo.InvariantCulture)} ms");
        return report;
    }

    /// <summary>
    /// What a folder without documents holds instead, and which setting leaves it out; null for a listing that found a
    /// document, or that could not see everything.
    /// </summary>
    private static string? NoDocuments(SourceListing listing)
    {
        if (listing.Items.Count > 0 || listing.Incomplete)
            return null;
        var left = new List<string>();
        var files = listing.LeftOut.Sum(e => e.Files);
        if (files > 0)
            left.Add($"DOCLENS_INCLUDE leaves out {(files == 1 ? "1 file" : $"{files} files")} ({Kinds(listing.LeftOut)})");
        if (listing.Excluded > 0)
            left.Add($"DOCLENS_EXCLUDE leaves out {(listing.Excluded == 1 ? "1 file or folder" : $"{listing.Excluded} files or folders")}");
        return "the folder holds no documents" + (left.Count == 0 ? "" : ": " + string.Join("; ", left));
    }

    /// <summary>
    /// What lies beside the documents that is a document too, of a type no format reads; null when nothing does, or there is
    /// no document.
    /// </summary>
    private static string? UnreadTypes(SourceListing listing)
    {
        var files = listing.LeftOut.Sum(e => e.Files);
        return listing.Items.Count == 0 || files == 0 ? null
            : (files == 1 ? "1 file beside the documents is" : $"{files} files beside the documents are")
              + $" of document types doclens does not read: {Kinds(listing.LeftOut)}";
    }

    /// <summary>The files a listing left out by extension, the most common <see cref="MostExtensions"/> by name: <c>3 .rst, 1 .pdf</c>.</summary>
    private static string Kinds(IReadOnlyList<(string Extension, int Files)> leftOut)
    {
        var named = leftOut.Take(MostExtensions).ToList();
        var kinds = named.Select(e => $"{e.Files} {(e.Extension.Length == 0 ? "with no extension" : QuotedText.Of(e.Extension))}").ToList();
        if (leftOut.Count > named.Count)
            kinds.Add($"{leftOut.Skip(named.Count).Sum(e => e.Files)} of other kinds");
        return string.Join(", ", kinds);
    }

    /// <summary>One line for a source whose state changed, with what it did to the units.</summary>
    public void Source(string outcome, string sourceId, SyncCounters before, SyncCounters after)
    {
        if (_log.IsEnabled(LogLevel.Information))
            _log.Info($"sync: {outcome} {sourceId} ({after.Since(before)})");
    }
}
