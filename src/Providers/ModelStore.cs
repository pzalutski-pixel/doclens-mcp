using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace DocLensMcp.Providers;

/// <summary>
/// Where the model files are, and whether each may be used. Files are downloaded into the data directory's models
/// folder, each into a partial file beside it while it arrives, and checked against the profile's SHA-256 before first use:
/// a file that does not match is deleted and the failure is reported. With DOCLENS_MODEL_DIR set, the files are read
/// from that folder, never downloaded, and a file there that does not match is reported and left as it is.
/// </summary>
internal sealed class ModelStore : IDisposable
{
    /// <summary>What a file is called while its bytes arrive.</summary>
    public const string PartialSuffix = ".part";

    /// <summary>The command that fetches the models, as an installed doclens and as npx, which installs no command, run it.</summary>
    public const string Fetch = "`doclens models` or `npx -y doclens-mcp models`";

    private readonly string? _localCopies;
    private readonly string _folder;
    private readonly ModelDownload _download;
    private readonly SemaphoreSlim _downloads = new(1, 1);
    private readonly ConcurrentDictionary<string, DownloadProgress> _downloading = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _failures = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written)> _verified = new(StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="localCopies"/> is DOCLENS_MODEL_DIR, or null; <paramref name="folder"/> is the models folder of the
    /// data directory, which nothing creates until a download needs it.
    /// </summary>
    public ModelStore(string? localCopies, string folder, ModelDownload download)
    {
        _localCopies = localCopies == null ? null : Path.GetFullPath(localCopies);
        _folder = folder;
        _download = download;
    }

    /// <summary>Where the profile's file is, or will be once downloaded.</summary>
    public string PathOf(ModelProfile profile) => Path.Combine(_localCopies ?? _folder, profile.FileName);

    /// <summary>
    /// Where the profile's file stands, from the file system and this process's own downloads and checks: it reads
    /// file sizes and never hashes, so health_check can ask at any time.
    /// </summary>
    public ModelReport Report(ModelProfile profile)
    {
        var path = PathOf(profile);
        var report = new ModelReport("local", profile.Name, profile.Identity, profile.Dimensions, ModelStates.Missing,
            path.Replace('\\', '/'), 0, profile.Bytes, null);
        if (_downloading.TryGetValue(profile.Name, out var progress))
            return report with { State = ModelStates.Downloading, Bytes = progress.Bytes };
        var file = new FileInfo(path);
        if (file.Exists)
        {
            if (file.Length != profile.Bytes)
                return report with { State = ModelStates.Failed, Bytes = file.Length, Problem = WrongSize(profile, file.Length) };
            var verified = _verified.TryGetValue(path, out var seen) && seen == (file.Length, file.LastWriteTimeUtc);
            return report with { State = verified ? ModelStates.Verified : ModelStates.Present, Bytes = file.Length };
        }
        var partial = new FileInfo(path + PartialSuffix);
        if (_localCopies == null && partial.Exists)
        {
            return DownloadLock.IsHeld(path)
                ? report with { State = ModelStates.Downloading, Bytes = partial.Length }
                : report with { State = ModelStates.Partial, Bytes = partial.Length, Problem = "a download stopped part way; " + Fetch + " resumes it" };
        }
        return _failures.TryGetValue(profile.Name, out var failure)
            ? report with { State = ModelStates.Failed, Problem = failure }
            : report with { Problem = Missing(profile) };
    }

    /// <summary>The path of the profile's file once its SHA-256 is checked; it never downloads.</summary>
    public async Task<string> OpenAsync(ModelProfile profile, CancellationToken cancellationToken)
    {
        var path = PathOf(profile);
        if (!File.Exists(path))
            throw new ModelUnavailableException(_failures.TryGetValue(profile.Name, out var failure) ? failure : Missing(profile));
        await VerifyAsync(profile, path, cancellationToken);
        return path;
    }

    /// <summary>
    /// The path of the profile's file, downloaded first when it is not on disk or does not match, resuming a partial
    /// file, and checked against its SHA-256. With DOCLENS_MODEL_DIR set it only checks the file there. One download
    /// runs at a time in this process, and a download another process holds is refused rather than shared.
    /// </summary>
    public async Task<string> DownloadAsync(ModelProfile profile, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        if (_localCopies != null)
            return await OpenAsync(profile, cancellationToken);
        var path = PathOf(profile);
        await _downloads.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(path))
            {
                try
                {
                    await VerifyAsync(profile, path, cancellationToken);
                    return path;
                }
                catch (ModelUnavailableException)
                {
                    // The file that did not match is gone; the download below replaces it.
                }
            }
            Directory.CreateDirectory(_folder);
            using (var held = DownloadLock.TryTake(path))
            {
                if (held == null)
                    throw new ModelUnavailableException($"another doclens process is downloading {profile.FileName}; it is used once that finishes");
                _failures.TryRemove(profile.Name, out _);
                await _download.FetchAsync(profile, path + PartialSuffix, at =>
                {
                    _downloading[profile.Name] = at;
                    progress.Report(at);
                }, cancellationToken);
                await CheckAsync(profile, path + PartialSuffix, $"{profile.FileName} was downloaded but does not match its SHA-256", cancellationToken);
                File.Move(path + PartialSuffix, path, overwrite: true);
            }
            Remember(profile, path);
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _failures[profile.Name] = ex.Message;
            throw;
        }
        finally
        {
            _downloading.TryRemove(profile.Name, out _);
            _downloads.Release();
        }
    }

    /// <summary>
    /// Checks the file at <paramref name="path"/> once per process, again only when its size or time changes. A file of
    /// the data directory that does not match is deleted; one in DOCLENS_MODEL_DIR is the user's, and stays.
    /// </summary>
    private async Task VerifyAsync(ModelProfile profile, string path, CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (_verified.TryGetValue(path, out var seen) && seen == (file.Length, file.LastWriteTimeUtc))
            return;
        var refused = _localCopies != null
            ? $"{path} does not match the SHA-256 of {profile.Name}; DOCLENS_MODEL_DIR's file was left as it is"
            : $"{profile.FileName} does not match its SHA-256 and was deleted; {Fetch} downloads it again";
        await CheckAsync(profile, path, refused, cancellationToken);
        Remember(profile, path);
    }

    /// <summary>
    /// Throws, stating <paramref name="refused"/>, when the file's size or SHA-256 is not the profile's, and deletes it
    /// unless it is in DOCLENS_MODEL_DIR. The failure is remembered for <see cref="Report"/>.
    /// </summary>
    private async Task CheckAsync(ModelProfile profile, string path, string refused, CancellationToken cancellationToken)
    {
        var length = new FileInfo(path).Length;
        string? hash = null;
        if (length == profile.Bytes)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous);
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        }
        if (hash == profile.Sha256)
            return;
        if (_localCopies == null)
            File.Delete(path);
        var message = hash == null ? $"{refused} ({WrongSize(profile, length)})" : refused;
        _failures[profile.Name] = message;
        throw new ModelUnavailableException(message);
    }

    public void Dispose() => _downloads.Dispose();

    /// <summary>Notes the file as checked, as it is now, and forgets any failure of the profile's before it.</summary>
    private void Remember(ModelProfile profile, string path)
    {
        var file = new FileInfo(path);
        _verified[path] = (file.Length, file.LastWriteTimeUtc);
        _failures.TryRemove(profile.Name, out _);
    }

    private string Missing(ModelProfile profile) =>
        _localCopies != null
            ? $"DOCLENS_MODEL_DIR holds no {profile.FileName}; doclens does not download while it is set"
            : $"{profile.FileName} is not downloaded yet; {Fetch} downloads it";

    private static string WrongSize(ModelProfile profile, long length) =>
        $"the file is {length} bytes and the profile's is {profile.Bytes}";
}
