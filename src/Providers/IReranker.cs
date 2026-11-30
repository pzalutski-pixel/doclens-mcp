namespace DocLensMcp.Providers;

/// <summary>
/// A cross-encoder: it reads a question and a passage together and scores how well the passage answers it. A
/// higher score is a better answer; scores compare within one question only.
/// </summary>
internal interface IReranker
{
    /// <summary>The model's name: its profile's.</summary>
    string Name { get; }

    /// <summary>One score per passage, in order. A pair longer than the model reads is cut to what it reads.</summary>
    Task<float[]> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken);

    /// <summary>Where the model stands, for health_check: read from what is already known, never by loading or downloading.</summary>
    ModelReport Report();
}
