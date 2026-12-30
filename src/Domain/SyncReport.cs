namespace DocLensMcp.Domain;

/// <summary>What one synchronization did, in exact counts.</summary>
internal sealed record SyncReport(
    string VerifiedAt,
    int SourcesChecked,
    int SourcesAdded,
    int SourcesChanged,
    int SourcesRemoved,
    int UnitsAdded,
    int UnitsChanged,
    int UnitsRemoved,
    int UnitsSkipped,
    double DurationMs,
    // Sources never read because their version signal had not moved, and sources read and found unchanged.
    int SourcesSkipped = 0,
    int SourcesReadUnchanged = 0,
    // Sources this run read: with SourcesSkipped, what a verification cost, and what load_corpus(force: true) changes.
    int SourcesFetched = 0,
    // What this synchronization could not do, and that it found no document when it did not, as an answer
    // states it. A listing that could not see everything removes nothing, because an entry missing from it
    // does not mean the source is gone.
    IReadOnlyList<string>? Reasons = null,
    // Sources this run could not read; each keeps what its last good read stored and is read again next run.
    int SourcesFailed = 0,
    // What the listing refused to enumerate, one line each, and how many entries the exclude globs
    // removed. They are recorded here because a listing is a value the sync is handed, not connector state.
    IReadOnlyList<string>? ListingWarnings = null,
    int ExcludedEntries = 0,
    // How many files of document types no format reads lie beside the documents, by extension, as an answer
    // about the whole corpus states it; null when there are none, or no document.
    string? UnreadTypes = null)
{
    /// <summary>What this synchronization could not do or did not find; never null.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = Reasons ?? Array.Empty<string>();

    /// <summary>What the listing refused to enumerate; never null.</summary>
    public IReadOnlyList<string> ListingWarnings { get; init; } = ListingWarnings ?? Array.Empty<string>();
}
