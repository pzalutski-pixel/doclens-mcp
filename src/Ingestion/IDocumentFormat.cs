using DocLensMcp.Ingestion.Text;

namespace DocLensMcp.Ingestion;

/// <summary>
/// How one standard content type becomes a <see cref="StructuredDocument"/>. A format knows nothing
/// of where the document came from: a connector offers a document's bytes as a standard type, and
/// the format reads the bytes into text, then the text into a structure. Neither
/// step throws on content, however malformed: a document doclens cannot read has no sections, and
/// the synchronization goes on.
/// </summary>
internal interface IDocumentFormat
{
    /// <summary>Exactly one standard MIME type: text/markdown, text/plain, text/html.</summary>
    string ContentType { get; }

    /// <summary>
    /// The document's text, by the rule <see cref="DocumentText.Decode"/> states with no encoding
    /// declared: a byte-order mark, else UTF-16 by its NUL pattern, else UTF-8, with every unreadable
    /// byte sequence replaced and counted. A format whose bytes name their own encoding overrides this.
    /// </summary>
    DecodedText Decode(ReadOnlyMemory<byte> content) =>
        DocumentText.Decode(content.Span, declared: null);

    /// <summary>
    /// The text read into a structure, checking the call's token as it goes and reading at most
    /// <see cref="Section.MaxSections"/> sections, so a call that runs out of time stops inside the parse.
    /// </summary>
    StructuredDocument Parse(string text, CancellationToken cancellationToken);
}
