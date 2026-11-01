namespace DocLensMcp.Ingestion;

/// <summary>
/// One piece of a document, what search ranks and answers with: a run of one section's text no larger than
/// the size limit, never crossing a heading. Its key is its document, <paramref name="HeadingPath"/> and
/// <see cref="UnitPlace.Position"/>; <paramref name="Place"/> says where it sits and which lines of the file it
/// occupies.
/// </summary>
internal sealed record Piece(string HeadingPath, string Text, UnitPlace Place);
