using System.Net;
using FluentAssertions;

namespace DocLensMcp.Tests;

// The store of model files: a download into the data directory's models folder, through Hugging Face's redirect
// to its CDN, resumed from a partial file, checked against the profile's SHA-256 before the file is kept, and
// reported for health_check from the file system alone. Every server is FakeModelServer: no test reaches the
// network, and the file is a few hundred kilobytes standing in for a model.
public sealed class ModelStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
    private readonly byte[] _file = Bytes(300_000, seed: 7);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Folder => Path.Combine(_root, "data", "models");

    private string Target => Path.Combine(Folder, "tiny.gguf");

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>A profile for <paramref name="file"/>: the default embedding model's settings, with a small file of its own.</summary>
    private static ModelProfile Profile(byte[] file) => ModelProfiles.BgeSmall with
    {
        Name = "tiny",
        Url = "https://huggingface.co/test/tiny-gguf/resolve/0123456789abcdef0123456789abcdef01234567/tiny.gguf",
        Sha256 = ContentHash.Of(file),
        Bytes = file.Length
    };

    private ModelStore Store(FakeModelServer server, string? localCopies = null, TimeProvider? time = null) =>
        new(localCopies, Folder, new ModelDownload(new HttpClient(server), time ?? TimeProvider.System));

    /// <summary>Progress that writes down every report as it is made, and what the store reported meanwhile.</summary>
    private sealed class Recorded(Func<ModelReport>? during = null) : IProgress<DownloadProgress>
    {
        public List<DownloadProgress> Reports { get; } = new();

        public List<ModelReport> During { get; } = new();

        public void Report(DownloadProgress value)
        {
            Reports.Add(value);
            if (during != null)
                During.Add(during());
        }
    }

    [Fact]
    public async Task ADownload_FollowsTheRedirectToTheCdn_ChecksTheHash_AndKeepsTheFile()
    {
        var server = new FakeModelServer(_file);
        using var store = Store(server);
        var profile = Profile(_file);
        var progress = new Recorded(() => store.Report(profile));

        var path = await store.DownloadAsync(profile, progress, CancellationToken.None);

        path.Should().Be(Target);
        File.ReadAllBytes(path).Should().Equal(_file);
        File.Exists(Target + ModelStore.PartialSuffix).Should().BeFalse("the partial file became the file");
        File.Exists(Target + DownloadLock.Suffix).Should().BeFalse("the lock goes with the download");
        server.Requests.Select(r => r.Uri.ToString()).Should().Equal(profile.Url, FakeModelServer.Cdn);
        server.Requests.Should().OnlyContain(r => r.Range == null, "nothing was on disk to resume from");

        progress.Reports.First().Should().Be(new DownloadProgress(0, _file.Length));
        progress.Reports.Last().Should().Be(new DownloadProgress(_file.Length, _file.Length));
        progress.Reports.Select(r => r.Bytes).Should().BeInAscendingOrder();
        progress.During.Should().OnlyContain(r => r.State == ModelStates.Downloading, "health_check sees the download as it runs");
        progress.During.Select(r => r.Bytes).Should().Equal(progress.Reports.Select(r => (long?)r.Bytes));

        var report = store.Report(profile);
        report.Should().Be(new ModelReport("local", "tiny", profile.Identity, 384, ModelStates.Verified, Target.Replace('\\', '/'),
            _file.Length, _file.Length, null));
    }

    [Fact]
    public async Task APartialFile_IsResumedFromWhereItEnds()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target + ModelStore.PartialSuffix, _file[..100_000]);
        var server = new FakeModelServer(_file);
        using var store = Store(server);
        var progress = new Recorded();

        await store.DownloadAsync(Profile(_file), progress, CancellationToken.None);

        File.ReadAllBytes(Target).Should().Equal(_file);
        server.Requests.Should().OnlyContain(r => r.Range == "bytes=100000-", "only the rest was asked for");
        progress.Reports.First().Should().Be(new DownloadProgress(100_000, _file.Length));
    }

    /// <summary>A server that ignores the range sends the whole file, so the partial file is written again from its start.</summary>
    [Fact]
    public async Task AServerThatIgnoresTheRange_StartsTheFileOver()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target + ModelStore.PartialSuffix, Bytes(100_000, seed: 8));
        var server = new FakeModelServer(_file) { HonoursRange = false };
        using var store = Store(server);

        await store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        File.ReadAllBytes(Target).Should().Equal(_file);
    }

    [Fact]
    public async Task ADownloadThatDoesNotMatchItsHash_IsDeleted_AndReported()
    {
        var server = new FakeModelServer(Bytes(_file.Length, seed: 9));
        using var store = Store(server);
        var profile = Profile(_file);

        var download = () => store.DownloadAsync(profile, new Recorded(), CancellationToken.None);

        (await download.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
            .Be("tiny.gguf was downloaded but does not match its SHA-256");
        File.Exists(Target).Should().BeFalse();
        File.Exists(Target + ModelStore.PartialSuffix).Should().BeFalse("bytes that do not match are not kept to resume from");
        var report = store.Report(profile);
        (report.State, report.Problem).Should().Be((ModelStates.Failed, "tiny.gguf was downloaded but does not match its SHA-256"));
    }

    [Fact]
    public async Task AFileOnDiskThatDoesNotMatch_IsDeleted_AndDownloadedAgain()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target, Bytes(_file.Length, seed: 10));
        var server = new FakeModelServer(_file);
        using var store = Store(server);

        await store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        File.ReadAllBytes(Target).Should().Equal(_file);
        server.Requests.Should().NotBeEmpty();
    }

    [Fact]
    public async Task AFileOnDiskThatMatches_IsCheckedAndKept_WithNoRequest()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target, _file);
        var server = new FakeModelServer(_file);
        using var store = Store(server);
        var profile = Profile(_file);
        store.Report(profile).State.Should().Be(ModelStates.Present, "on disk, and checked when first used");

        (await store.DownloadAsync(profile, new Recorded(), CancellationToken.None)).Should().Be(Target);

        server.Requests.Should().BeEmpty();
        store.Report(profile).State.Should().Be(ModelStates.Verified);
    }

    [Theory]
    [InlineData("https://example.com/tiny.gguf", "example.com")]
    [InlineData("http://us.aws.cdn.hf.co/tiny.gguf", "us.aws.cdn.hf.co")]
    [InlineData("https://hf.co.example.com/tiny.gguf", "hf.co.example.com")]
    public async Task ARedirectOffHuggingFacesHttpsHosts_IsNotFollowed(string location, string host)
    {
        var server = new FakeModelServer(_file) { RedirectTo = location };
        using var store = Store(server);

        var download = () => store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        (await download.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should()
            .Be($"tiny.gguf: huggingface.co redirected to {host}, which is not a Hugging Face host doclens follows");
        server.Requests.Should().ContainSingle("nothing was asked of the host the redirect named");
    }

    [Fact]
    public async Task ARequestFollowsAtMostTwoRedirects()
    {
        var server = new FakeModelServer(_file) { Answer = (_, _) => Task.FromResult(FakeModelServer.Redirect("https://huggingface.co/again")) };
        using var store = Store(server);

        var download = () => store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        (await download.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should()
            .Be("tiny.gguf: huggingface.co redirected to huggingface.co, which is not a Hugging Face host doclens follows");
        server.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task AnErrorStatus_IsStated_AndNothingIsKept()
    {
        var server = new FakeModelServer(_file) { Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) };
        using var store = Store(server);

        var download = () => store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        var refused = (await download.Should().ThrowAsync<HttpRequestException>()).Which;
        refused.Message.Should().Be("tiny.gguf: huggingface.co answered 404 NotFound");
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ABodyLongerThanTheProfile_IsRefused()
    {
        var server = new FakeModelServer(_file.Concat(new byte[] { 1 }).ToArray());
        using var store = Store(server);

        var download = () => store.DownloadAsync(Profile(_file), new Recorded(), CancellationToken.None);

        (await download.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should()
            .Be($"tiny.gguf came longer than its profile's {_file.Length} bytes; it was not kept");
    }

    /// <summary>
    /// A body that stops sending is given up when the one clock says the stall limit has passed, not on a timer of its
    /// own; the bytes that arrived stay, and health_check shows a partial file the next download resumes.
    /// </summary>
    [Fact]
    public async Task ABodyThatStops_IsGivenUpOnTheOneClock_AndLeavesAPartialFile()
    {
        var body = new StallingBody(_file[..1000]);
        var server = new FakeModelServer(_file)
        {
            Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) })
        };
        var clock = new ManualTimeProvider();
        using var store = Store(server, time: clock);
        var profile = Profile(_file);

        var download = store.DownloadAsync(profile, new Recorded(), CancellationToken.None);
        await body.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Expire();

        var stalled = () => download.WaitAsync(TimeSpan.FromSeconds(30));
        (await stalled.Should().ThrowAsync<TimeoutException>()).Which.Message.Should()
            .Be("tiny.gguf: huggingface.co sent nothing for 60 seconds; downloading again resumes it");
        var report = store.Report(profile);
        (report.State, report.Bytes).Should().Be((ModelStates.Partial, 1000L));
        report.Problem.Should().Be("a download stopped part way; `doclens models` or `npx -y doclens-mcp models` resumes it");
    }

    /// <summary>A download another process holds is refused rather than shared, and health_check shows it running.</summary>
    [Fact]
    public async Task ADownloadAnotherProcessHolds_IsRefused_AndReportedAsRunning()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target + ModelStore.PartialSuffix, _file[..5000]);
        var server = new FakeModelServer(_file);
        using var store = Store(server);
        var profile = Profile(_file);

        using (var held = DownloadLock.TryTake(Target))
        {
            held.Should().NotBeNull();
            DownloadLock.TryTake(Target).Should().BeNull("the lock is held alone");
            var report = store.Report(profile);
            (report.State, report.Bytes).Should().Be((ModelStates.Downloading, 5000L));

            var download = () => store.DownloadAsync(profile, new Recorded(), CancellationToken.None);
            (await download.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
                .Be("another doclens process is downloading tiny.gguf; it is used once that finishes");
        }
        server.Requests.Should().BeEmpty();
        store.Report(profile).State.Should().Be(ModelStates.Partial, "the holder is gone, and the next download resumes the file");
    }

    [Fact]
    public async Task WithAModelDir_NothingIsDownloaded_AndAFileThatDoesNotMatchStays()
    {
        var copies = Path.Combine(_root, "copies");
        Directory.CreateDirectory(copies);
        var server = new FakeModelServer(_file);
        using var store = Store(server, copies);
        var profile = Profile(_file);

        store.PathOf(profile).Should().Be(Path.Combine(copies, "tiny.gguf"));
        store.Report(profile).Problem.Should().Be("DOCLENS_MODEL_DIR holds no tiny.gguf; doclens does not download while it is set");
        var missing = () => store.DownloadAsync(profile, new Recorded(), CancellationToken.None);
        (await missing.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
            .Be("DOCLENS_MODEL_DIR holds no tiny.gguf; doclens does not download while it is set");

        var wrong = Bytes(_file.Length, seed: 11);
        File.WriteAllBytes(store.PathOf(profile), wrong);
        (await missing.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
            .Be($"{store.PathOf(profile)} does not match the SHA-256 of tiny; DOCLENS_MODEL_DIR's file was left as it is");
        File.ReadAllBytes(store.PathOf(profile)).Should().Equal(wrong, "the folder is the user's");

        File.WriteAllBytes(store.PathOf(profile), _file);
        (await store.DownloadAsync(profile, new Recorded(), CancellationToken.None)).Should().Be(store.PathOf(profile));
        store.Report(profile).State.Should().Be(ModelStates.Verified);
        server.Requests.Should().BeEmpty("nothing is downloaded while DOCLENS_MODEL_DIR is set");
        Directory.Exists(Folder).Should().BeFalse();
    }

    /// <summary>Asking where a model stands reads the file system and creates nothing, so health_check can ask at any time.</summary>
    [Fact]
    public void TheReport_OfAMissingFile_SaysHowToGetIt_AndCreatesNothing()
    {
        using var store = Store(new FakeModelServer(_file));
        var profile = Profile(_file);

        store.Report(profile).Should().Be(new ModelReport("local", "tiny", profile.Identity, 384, ModelStates.Missing,
            Target.Replace('\\', '/'), 0, _file.Length, "tiny.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it"));
        Directory.Exists(Folder).Should().BeFalse();
    }

    [Fact]
    public void AFileOfTheWrongSize_IsReportedFailed_WithoutReadingIt()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Target, new byte[10]);
        using var store = Store(new FakeModelServer(_file));

        var report = store.Report(Profile(_file));

        (report.State, report.Bytes).Should().Be((ModelStates.Failed, 10L));
        report.Problem.Should().Be($"the file is 10 bytes and the profile's is {_file.Length}");
    }

    /// <summary>Opening a file never downloads it; a missing file is a stated problem.</summary>
    [Fact]
    public async Task Opening_NeverDownloads()
    {
        var server = new FakeModelServer(_file);
        using var store = Store(server);

        var open = () => store.OpenAsync(Profile(_file), CancellationToken.None);

        (await open.Should().ThrowAsync<ModelUnavailableException>()).Which.Message.Should()
            .Be("tiny.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it");
        server.Requests.Should().BeEmpty();
    }
}
