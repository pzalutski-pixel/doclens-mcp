namespace DocLensMcp.Tests;

/// <summary>
/// A source connector the test drives. It delegates to the real filesystem connector so it answers
/// with the fixture, counts fetches so a test can prove a sync read nothing, and on command throws a
/// chosen exception or blocks until the cancellation token fires. Nothing here touches the network.
/// </summary>
internal sealed class FakeConnector : ISourceConnector
{
    private readonly FileSystemConnector _inner;

    public FakeConnector(string root, ConnectorSettings? settings = null)
    {
        _inner = new FileSystemConnector(root, settings ?? TestConnectors.Settings());
    }

    public string Name => _inner.Name;

    public void Dispose() => _inner.Dispose();

    /// <summary>The exception ListAsync throws once <see cref="ListsBeforeFailure"/> calls have gone through.</summary>
    public Func<Exception>? ListFailure { get; set; }

    public int ListsBeforeFailure { get; set; }

    /// <summary>ListAsync waits for the token instead of answering — the blocked-connector case.</summary>
    public bool BlockOnList { get; set; }

    /// <summary>The source id whose FetchAsync throws <see cref="FetchFailure"/>.</summary>
    public string? FailingFetchId { get; set; }

    public Func<Exception>? FetchFailure { get; set; }

    /// <summary>
    /// The source whose <em>listed</em> signal is rewritten, while the fetch
    /// still answers with the one the store holds. That is what another server
    /// applying a version between this listing and the lock looks like from
    /// here: the diff reads the source, and the re-check under the transaction
    /// finds the version already applied.
    /// </summary>
    public string? SignalMovedBeforeTheLock { get; set; }

    public int Lists { get; private set; }

    /// <summary>How many documents this connector has been asked to read.</summary>
    public int Fetches { get; private set; }

    /// <summary>The ids it was asked to read, in order.</summary>
    public List<string> Fetched { get; } = new();

    public async Task<SourceListing> ListAsync(CancellationToken cancellationToken)
    {
        Lists++;
        if (BlockOnList)
            await Task.Delay(Timeout.Infinite, cancellationToken);
        if (ListFailure != null && Lists > ListsBeforeFailure)
            throw ListFailure();
        var listed = await _inner.ListAsync(cancellationToken);
        if (SignalMovedBeforeTheLock == null)
            return listed;
        return listed with
        {
            Items = listed.Items
                .Select(item => item.Id == SignalMovedBeforeTheLock ? item with { Signal = item.Signal + "+moved" } : item)
                .ToList()
        };
    }

    /// <summary>What happens as a document is read, before it is: a test moves its clock here.</summary>
    public Action<string>? OnFetch { get; set; }

    public Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken)
    {
        Fetches++;
        Fetched.Add(id);
        OnFetch?.Invoke(id);
        if (FetchFailure != null && id == FailingFetchId)
            throw FetchFailure();
        return _inner.FetchAsync(id, cancellationToken);
    }
}

/// <summary>What a test reads of a fetched document: its bytes as the UTF-8 text every connector here hands over.</summary>
internal static class Payloads
{
    public static string TextOf(DocumentPayload payload) => System.Text.Encoding.UTF8.GetString(payload.Content.Span);
}

/// <summary>The connector settings a test uses: the shipped defaults, no exclude globs and no log.</summary>
internal static class TestConnectors
{
    public static ConnectorSettings Settings(IReadOnlyList<string>? include = null,
        IReadOnlyList<string>? exclude = null, ILog? log = null, long? maxFileBytes = null) =>
        new(include ?? DocLensConfig.DefaultIncludeGlobs,
            exclude ?? Array.Empty<string>(),
            maxFileBytes ?? ConnectorSettings.DefaultMaxFileBytes,
            log ?? NullLog.Instance);
}
