using DocLensMcp.Application;
using DocLensMcp.Contracts;

namespace DocLensMcp.Tools;

/// <summary>load_corpus — open or create the index for a corpus and synchronize it.</summary>
internal sealed class LoadCorpusOperation : ToolOperation
{
    private readonly CorpusCatalog _catalog;

    public LoadCorpusOperation(SyncGate gate, CompletenessPolicy completeness, CorpusCatalog catalog)
        : base(gate, completeness)
    {
        _catalog = catalog;
    }

    public override ToolDefinition Definition { get; } = new("load_corpus", ReadOnly: false,
        new
        {
            name = "load_corpus",
            description = "Open or create the index for a corpus and synchronize it. Not needed when DOCLENS_CORPUS_PATH is set. The index lives outside the corpus.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    corpusPath = new { type = "string", description = "A directory of documents (see DOCLENS_INCLUDE)" },
                    corpusId = new
                    {
                        type = "string",
                        description = "Optional name for the corpus's folder in the data directory; a hash of corpusPath is added (default: the directory's name)"
                    },
                    force = new
                    {
                        type = "boolean",
                        description = "Re-read every source regardless of its version signal; use after edits that preserve size and modification time, and to read again a document that could not be parsed (default: false)"
                    }
                },
                required = new[] { "corpusPath" }
            }
        })
    {
        OpensACorpus = true
    };

    protected override async Task<ToolResult> RunAsync(IToolArguments args, CallBudget budget)
    {
        var corpusPath = args.Required<string>("corpusPath");
        var corpusId = args.Optional<string>("corpusId");
        var force = args.OptionalStruct<bool>("force") ?? false;

        // A share or device path reaches another machine or a driver, which only the user may choose
        // (through DOCLENS_CORPUS_PATH), never an agent.
        if (IsUncOrDevicePath(corpusPath) || IsUncOrDevicePath(FullPathOf(corpusPath)))
        {
            return ToolResult.FromError(new DocLensError
            {
                Code = ErrorCodes.InvalidParameter,
                Message = $"corpusPath is a UNC or device path ({QuotedText.Of(corpusPath.Trim())}); load_corpus opens a directory on "
                    + "this machine",
                Hint = "A share or a device path is set by the user as DOCLENS_CORPUS_PATH, and that corpus is loaded at start."
            });
        }

        var (response, error) = await _catalog.OpenAsync(corpusPath, corpusId, force, budget);
        if (error != null)
            return ToolResult.FromError(error);
        // OpenAsync answers with exactly one of the two: no error means a response.
        return Answer(response!, Completeness.ForCorpus(verified: true), "map", "health_check");
    }

    /// <summary>
    /// Whether a path starts with two backslashes (a share, <c>\\?\</c> or <c>\\.\</c>) or with
    /// <c>\??\</c>, the NT object manager's device prefix, which Windows also accepts. On Windows,
    /// where either slash separates, any two separators or <c>??</c> between two count as well.
    /// </summary>
    private static bool IsUncOrDevicePath(string? path)
    {
        var trimmed = (path ?? "").TrimStart();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
            return true;
        if (!OperatingSystem.IsWindows() || trimmed.Length < 2 || !IsSeparator(trimmed[0]))
            return false;
        return IsSeparator(trimmed[1]) || (trimmed.Length >= 4 && trimmed[1] == '?' && trimmed[2] == '?' && IsSeparator(trimmed[3]));
    }

    private static bool IsSeparator(char c) => c is '/' or '\\';

    /// <summary>
    /// The argument made absolute as a corpus path is, computed without touching the disk, so a
    /// spelling the check above misses that resolves to a share or device is still refused. Null
    /// when the argument is not a path, which the load refuses itself.
    /// </summary>
    private static string? FullPathOf(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
