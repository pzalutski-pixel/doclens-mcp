namespace DocLensMcp.Domain;

// Typed views of the store's rows. Domain depends on nothing, so these records know neither the
// driver nor the columns; Storage's RowReaders maps them.

internal sealed record SourceRow(string Id, string Connector, string? Uri, string Title,
    // Version is the connector's version signal (a file's modification time and size), which the sync
    // compares before reading anything. ContentHash hashes the bytes read. Status, Date and Metadata, a JSON
    // object, are the fields the document states about itself in its front matter. Failure is why the
    // last read failed, or null. A source listed but never read has an empty version and content hash.
    string Version, string ContentHash, string? Status, string? Warnings, string LastVerifiedAt,
    string ContentType, string Metadata, string? Failure,
    // When the source says the version read was saved (a file's modification time), or empty when it says nothing.
    string SignalTime, string? Date,
    // How many lines the file has; null when its text could not be read.
    int? Lines)
{
    /// <summary>Listed, never read: there is nothing stored for it to keep.</summary>
    public bool NeverRead => ContentHash.Length == 0;
}

/// <summary>
/// Where one piece sits in its document: its index among the document's pieces (<paramref name="Ordinal"/>),
/// the index of the section it was cut from (<paramref name="SectionOrdinal"/>), its position under its
/// heading path, counted from 1, which its key carries; the whitespace between it and the piece before it in
/// its section (<paramref name="Joint"/>, empty for a section's first), its offsets in the normalized text,
/// the lines of the file its text occupies, or null when they cannot be traced, and which of them each line of
/// its text came from, or null when each is the one after the last (<paramref name="LineMap"/>), its section's own
/// heading, which says its level, or empty for none, and the lines of the file the whole section, heading
/// included, occupies, or null, the label of the numbered list item it is a piece of (its number and first
/// words), or null when it is none, the header row of the table it goes on with when that table was cut
/// before it, or null, and, for a piece of front matter, what it is searched by in place of its text and its
/// document's title (<paramref name="Searched"/>), or null.
/// </summary>
internal sealed record UnitPlace(int Ordinal, int SectionOrdinal, int Position, string Joint, int CharStart, int CharEnd,
    LineRange? Lines, string? LineMap, string Heading, LineRange? SectionLines, string? Label, string? TableHeader, string? Searched);

/// <summary>
/// One stored piece. <paramref name="EmbedKey"/> is the hash of the text it is embedded from, its document's title,
/// heading path and table header with its text, or what it is searched by in their place, which its vector is kept
/// under; empty when there is no such text, and then it has none.
/// </summary>
internal sealed record UnitRow(long Id, string SourceId, string HeadingPath, int Ordinal, string BodyHash,
    string Text, int CharStart, int CharEnd, int SectionOrdinal, int Position,
    string Joint, LineRange? Lines, string? LineMap, string Heading, LineRange? SectionLines, string EmbedKey, string? Label,
    string? TableHeader, string? Searched)
{
    /// <summary>Where the piece sits, as one value a fresh cut compares against.</summary>
    public UnitPlace Place => new(Ordinal, SectionOrdinal, Position, Joint, CharStart, CharEnd, Lines, LineMap, Heading, SectionLines, Label,
        TableHeader, Searched);
}

/// <summary>
/// One piece a search found: its id, document, heading path and position, the lines it occupies, its list item's
/// label, or null, and the header row of the table it goes on with, or null.
/// </summary>
internal sealed record UnitHit(long Id, string SourceId, string HeadingPath, int Position, LineRange? Lines,
    string? Label, string? TableHeader);
