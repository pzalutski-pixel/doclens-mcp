namespace DocLensMcp.Tests;

/// <summary>The blocks a format found in a document, as text: what a test compares a parse by.</summary>
internal static class BlockTexts
{
    /// <summary>The text of each of the document's blocks of <paramref name="kind"/>, in document order, as its normalized text has it.</summary>
    public static string[] TextsOf(this StructuredDocument document, BlockKind kind) => document.Blocks.Where(b => b.Kind == kind)
        .Select(b => document.NormalizedText[b.Start..b.End]).ToArray();

    /// <summary>The text of each of the document's code blocks, fences included.</summary>
    public static string[] Code(this StructuredDocument document) => document.TextsOf(BlockKind.Code);

    /// <summary>The document's text after its front matter, of which it has one, without the blank lines around it.</summary>
    public static string AfterFrontMatter(this StructuredDocument document) =>
        document.NormalizedText[document.Blocks.Single(b => b.Kind == BlockKind.FrontMatter).End..].Trim('\n');
}
