namespace DocLensMcp.Ingestion;

/// <summary>
/// One piece of a document, what search ranks and answers with: a run of one section's text no larger than
/// the size limit, never crossing a heading. Its key is its document, <paramref name="HeadingPath"/> and
/// <see cref="UnitPlace.Position"/>; <paramref name="Place"/> says where it sits and which lines of the file it
/// occupies.
/// </summary>
internal sealed record Piece(string HeadingPath, string Text, UnitPlace Place);

/// <summary>
/// The span of the normalized text one piece holds, and the header of the table it goes on with when that table was cut
/// before it, or null.
/// </summary>
internal readonly record struct PieceSpan(int Start, int End, string? TableHeader);
