namespace DocLensMcp.Ingestion;

/// <summary>
/// Thrown when a format fails on a document. It fails that document only, and keeps the inner
/// exception's stack because a throwing format may be a defect worth logging.
/// </summary>
internal sealed class DocumentParseException : Exception
{
    /// <summary>The prefix of the failure message stored on the source.</summary>
    public const string Prefix = "could not be parsed: ";

    public DocumentParseException(Exception inner)
        : base($"{Prefix}{inner.GetType().Name}: {inner.Message}", inner)
    {
    }
}

/// <summary>
/// Turns a fetched document into its structure: decodes the bytes and parses the text with the format
/// for its content type. Input is untrusted, so any exception becomes a <see cref="DocumentParseException"/>
/// for that document alone. A content type with no format is reported on the source, never skipped.
/// </summary>
internal sealed class DocumentParser
{
    /// <summary>
    /// The stack each parse runs on: 256 MiB reserved, committed only as deep as the parse goes.
    /// The parsers recurse with their input, and a stack overflow ends the process uncatchably,
    /// so parsing never runs on a thread-pool thread's small stack.
    /// </summary>
    public const int StackBytes = 256 * 1024 * 1024;

    private readonly FormatRegistry _formats;

    /// <param name="formats">The formats by content type.</param>
    public DocumentParser(FormatRegistry formats)
    {
        _formats = formats;
    }

    /// <summary>The warning stored on a source whose content type has no format.</summary>
    public static string Unsupported(string sourceId, string contentType) =>
        $"{sourceId}: unsupported content type {contentType} (no format registered)";

    /// <summary>
    /// Parses the document on a dedicated thread; null when no format reads its content type. Cancelling
    /// the token stops the wait at once; the parse observes the same token and ends shortly after.
    /// </summary>
    public async Task<StructuredDocument?> ParseAsync(DocumentPayload payload, List<string> warnings, CancellationToken cancellationToken)
    {
        if (!_formats.Supports(payload.ContentType))
        {
            warnings.Add(Unsupported(payload.Id, payload.ContentType));
            return null;
        }
        // Continuations run on the thread pool, so the caller never resumes on the parse thread.
        var parsed = new TaskCompletionSource<StructuredDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            try
            {
                parsed.TrySetResult(Parse(payload, cancellationToken));
            }
            catch (Exception ex)
            {
                parsed.TrySetException(ex);
            }
        }
        new Thread(Run, StackBytes) { IsBackground = true, Name = "doclens parse" }.Start();
        return await parsed.Task.WaitAsync(cancellationToken);
    }

    private StructuredDocument Parse(DocumentPayload payload, CancellationToken cancellationToken)
    {
        try
        {
            var format = _formats.For(payload.ContentType);
            var decoded = format.Decode(payload.Content);
            var document = AtMostTheCap(format.Parse(decoded.Text, cancellationToken));
            if (decoded.Problem != null)
                document = document with { Warnings = document.Warnings.Prepend(decoded.Problem).ToList() };
            cancellationToken.ThrowIfCancellationRequested();
            return document;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DocumentParseException(ex);
        }
    }

    /// <summary>
    /// Cuts a document to <see cref="Section.MaxSections"/> sections, dropping the code blocks and list
    /// items past the last one kept and adding a warning that says where it stops. Formats that read headings
    /// stop at the cap themselves; this covers any that do not.
    /// </summary>
    private static StructuredDocument AtMostTheCap(StructuredDocument document)
    {
        if (document.Sections.Count <= Section.MaxSections)
            return document;
        var end = document.Sections[Section.MaxSections - 1].CharEnd;
        return document with
        {
            Sections = document.Sections.Take(Section.MaxSections).ToList(),
            CodeBlocks = document.CodeBlocks.Where(b => b.CharStart < end).ToList(),
            ListItems = document.ListItems.Where(i => i.CharStart < end).ToList(),
            Warnings = document.Warnings.Append(Section.Capped($"at character {end}")).ToList()
        };
    }
}
