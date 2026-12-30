namespace DocLensMcp.Ingestion;

/// <summary>What kind of block <see cref="HtmlBlocks"/> found.</summary>
internal enum HtmlBlockKind { Heading, Paragraph, Code }

/// <summary>
/// One block of an HTML document, in document order, with the markup already
/// gone: a heading and its level, a run of prose, or a code block and the
/// language it was given, with the lines of the file each line of its text
/// holds text from (<see cref="SourceLines"/>' marks for none and untraced).
/// The walk produces these and the format lays them out; neither needs the
/// other's half.
/// </summary>
internal sealed record HtmlBlock(HtmlBlockKind Kind, int Level, string Text, string Language, IReadOnlyList<(int First, int Last)> Lines);

/// <summary>What the walk read: the document's blocks of text, and its parts, in document order, a part before those in it.</summary>
internal sealed record HtmlContent(IReadOnlyList<HtmlBlock> Blocks, IReadOnlyList<HtmlPart> Parts);
