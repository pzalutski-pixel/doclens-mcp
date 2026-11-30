using System.Globalization;

namespace DocLensMcp.Providers;

/// <summary>
/// <c>doclens models</c>: fetches the files of the configured local models into the data directory, resuming a
/// partial one, or finds them in DOCLENS_MODEL_DIR, checks each against its SHA-256 and prints where it is. With
/// <c>--check</c> it then loads each model and runs it on a fixed question and passage, printing the dimensions and
/// the time taken. Results go to the output, progress and problems to the error stream.
/// </summary>
internal sealed class ModelsCommand : IDisposable
{
    /// <summary>The command's part of the usage line.</summary>
    public const string Usage = "doclens models [--check]";

    public const int Ready = 0;
    public const int Failed = 1;
    public const int CannotRun = 2;

    /// <summary>What <c>--check</c> asks every model: a question and a passage that answers it.</summary>
    public const string CheckQuestion = "how is the asteroid drawn";

    public const string CheckPassage = "The asteroid is drawn as a small grey rock that turns slowly against the stars.";

    private readonly DocLensConfig _config;
    private readonly ProviderSet _providers;
    private readonly ModelStore _store;
    private readonly TimeProvider _time;

    public ModelsCommand(DocLensConfig config, ProviderSet providers, ModelStore store, TimeProvider time)
    {
        _config = config;
        _providers = providers;
        _store = store;
        _time = time;
    }

    /// <summary>Runs the command <paramref name="args"/> state, the words after <c>models</c>.</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var check = args is ["--check"];
        if (args.Count > 0 && !check)
        {
            await Line(error, $"doclens models: {QuotedText.Of(string.Join(' ', args))} is not an argument it takes");
            await Line(error, "usage: " + Usage);
            return CannotRun;
        }
        foreach (var warning in _config.ConfigWarnings)
            await Line(error, "doclens models: " + warning);
        var profiles = new[]
        {
            _config.Embeddings == EmbeddingsMode.Local ? _config.EmbedProfile : null,
            _config.Rerank == RerankMode.Local ? _config.RerankProfile : null
        }.OfType<ModelProfile>().ToList();
        if (profiles.Count == 0)
        {
            await Line(output, "no local model is configured: DOCLENS_EMBEDDINGS is not local and DOCLENS_RERANK is not local");
            return Ready;
        }
        var result = Ready;
        foreach (var profile in profiles)
        {
            try
            {
                var path = await _store.DownloadAsync(profile, new ProgressLines(profile, error), cancellationToken);
                await Line(output, $"{profile.Name} ({profile.Licence}): {path}, {profile.Bytes} bytes, SHA-256 verified");
                if (check)
                    await Line(output, await CheckAsync(profile, cancellationToken));
            }
            catch (Exception ex) when (ex is ModelUnavailableException or ProviderException or HttpRequestException or TimeoutException
                                           or IOException or UnauthorizedAccessException)
            {
                await Line(error, $"doclens models: {profile.Name}: {ex.Message}");
                result = Failed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await Line(error, "doclens models: cancelled; running it again resumes the download");
                return CannotRun;
            }
        }
        return result;
    }

    /// <summary>
    /// Runs the profile's model on the fixed question and passage: an embedding model embeds both and is timed on the
    /// first text, which loads it, and on the next; a reranker scores the pair.
    /// </summary>
    private async Task<string> CheckAsync(ModelProfile profile, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        if (profile.Kind == ModelKind.Reranker)
        {
            var reranker = _providers.Reranker ?? throw new ProviderException("no reranker is configured");
            var score = (await reranker.ScoreAsync(CheckQuestion, new[] { CheckPassage }, cancellationToken))[0];
            return Invariant($"{profile.Name}: loaded and scored the pair in {Milliseconds(started)} ms; score {score:0.000}");
        }
        var embedder = _providers.Embedder ?? throw new ProviderException("no embedder is configured");
        var question = await embedder.EmbedQueryAsync(CheckQuestion, cancellationToken);
        var loaded = Milliseconds(started);
        var next = _time.GetTimestamp();
        var passage = (await embedder.EmbedDocumentsAsync(new[] { CheckPassage }, cancellationToken))[0];
        var embedded = Milliseconds(next);
        if (question == null || passage == null)
            throw new ProviderException($"{profile.Name} gave no usable vector for the check");
        var cosine = question.Zip(passage, (a, b) => (double)a * b).Sum();
        return Invariant($"{profile.Name}: {question.Length} dimensions; loaded and embedded the question in {loaded} ms, ")
            + Invariant($"the passage in {embedded} ms; their cosine {cosine:0.000}");
    }

    /// <summary>Closes the providers, and with them every model this command loaded.</summary>
    public void Dispose() => _providers.Dispose();

    private long Milliseconds(long since) => (long)_time.GetElapsedTime(since).TotalMilliseconds;

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>One line, ended as every line the command writes is, with a line feed alone on every platform.</summary>
    private static Task Line(TextWriter writer, string text) => writer.WriteAsync(text + "\n");

    /// <summary>A line on the error stream at each tenth of the file, and when it is whole.</summary>
    private sealed class ProgressLines : IProgress<DownloadProgress>
    {
        private readonly ModelProfile _profile;
        private readonly TextWriter _error;
        private int _tenths = -1;

        public ProgressLines(ModelProfile profile, TextWriter error)
        {
            _profile = profile;
            _error = error;
        }

        public void Report(DownloadProgress value)
        {
            var tenths = value.TotalBytes == 0 ? 10 : (int)(value.Bytes * 10 / value.TotalBytes);
            if (tenths == _tenths)
                return;
            _tenths = tenths;
            var done = Invariant($"{value.Bytes / 1048576.0:0.0} of {value.TotalBytes / 1048576.0:0.0} MiB");
            _error.Write($"doclens models: {_profile.FileName} {tenths * 10}% ({done})\n");
        }
    }
}
