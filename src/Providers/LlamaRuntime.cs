using System.Collections.Concurrent;

namespace DocLensMcp.Providers;

/// <summary>
/// The models this process has loaded into llama.cpp, one per profile, shared by everything that uses that profile:
/// the embedder's contexts and the token counter read one set of weights. A model is loaded on its first use, from a
/// file the store has checked, and never downloaded here. A load that failed is tried again on the next use, and
/// its reason is reported until then.
/// </summary>
internal sealed class LlamaRuntime : IDisposable
{
    private readonly ModelStore _store;
    private readonly int _threads;
    private readonly ILog _log;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly ConcurrentDictionary<string, LlamaModel> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _failures = new(StringComparer.Ordinal);

    /// <summary><paramref name="threads"/> is DOCLENS_EMBED_THREADS: the CPU threads every context of every model works with.</summary>
    public LlamaRuntime(ModelStore store, int threads, ILog log)
    {
        _store = store;
        _threads = threads;
        _log = log;
    }

    /// <summary>The profile's model, loaded once; a file that is missing or does not match is a <see cref="ModelUnavailableException"/>.</summary>
    public async Task<LlamaModel> LoadAsync(ModelProfile profile, CancellationToken cancellationToken)
    {
        if (_loaded.TryGetValue(profile.Name, out var model))
            return model;
        await _loading.WaitAsync(cancellationToken);
        try
        {
            if (_loaded.TryGetValue(profile.Name, out model))
                return model;
            var path = await _store.OpenAsync(profile, cancellationToken);
            LlamaNativeLog.Route(_log);
            model = await LlamaModel.LoadAsync(profile, path, _threads, cancellationToken);
            _loaded[profile.Name] = model;
            _failures.TryRemove(profile.Name, out _);
            _log.Info($"models: loaded {profile.Name} from {path}");
            return model;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or ModelUnavailableException))
        {
            // llama.cpp refuses a file in exceptions of its own, and a missing native library is a load exception
            // of the runtime's; each is the same thing here, a model that did not load.
            var failure = $"{profile.Name} did not load: {ex.Message}";
            _failures[profile.Name] = failure;
            throw new ProviderException(failure, ex);
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>The store's report on the profile's file, unless this process loaded the model or failed to.</summary>
    public ModelReport Report(ModelProfile profile)
    {
        var stored = _store.Report(profile);
        if (_loaded.ContainsKey(profile.Name))
            return stored with { State = ModelStates.Loaded, Problem = null };
        return _failures.TryGetValue(profile.Name, out var failure) ? stored with { State = ModelStates.Failed, Problem = failure } : stored;
    }

    public void Dispose()
    {
        foreach (var model in _loaded.Values)
            model.Dispose();
        _loaded.Clear();
        _loading.Dispose();
    }
}
