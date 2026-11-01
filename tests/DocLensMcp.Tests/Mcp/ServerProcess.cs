using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

/// <summary>
/// One real doclens server process over stdio, driven one request at a time
/// the way an MCP client drives it: for what only a real process shows, such as
/// processes sharing an index, the command line, or a failure that ends the
/// process. A null corpus starts it with none loaded; an environment, when
/// given, sets each variable it names, a null value taking one away;
/// arguments, when given, follow the program on its command line; and a
/// server started under a parent of its own runs under the platform's shell,
/// so it has a parent no other server here shares, as each client session's
/// server does, rather than the test host.
/// </summary>
internal sealed class ServerProcess : IDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stderr;
    private int _id;

    public ServerProcess(string? corpus, string dataDir, IReadOnlyDictionary<string, string?>? environment = null,
        IReadOnlyList<string>? arguments = null, bool ownParent = false)
    {
        var root = TestCorpus.RepoRoot;
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        var dll = Path.Combine(root, "src", "bin", configuration, "net10.0", "doclens.dll");
        var psi = ownParent ? UnderAShell(dll) : new ProcessStartInfo("dotnet") { ArgumentList = { dll } };
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        foreach (var argument in arguments ?? Array.Empty<string>())
            psi.ArgumentList.Add(argument);
        if (corpus != null)
            psi.Environment["DOCLENS_CORPUS_PATH"] = corpus;
        psi.Environment["DOCLENS_DATA_DIR"] = dataDir;
        psi.Environment["DOCLENS_LOG_LEVEL"] = "Warning";
        foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
        {
            if (value == null)
                psi.Environment.Remove(name);
            else
                psi.Environment[name] = value;
        }
        _process = Process.Start(psi)!;
        _stderr = _process.StandardError.ReadToEndAsync();
    }

    /// <summary>
    /// dotnet run by the platform's shell, which waits for it to exit and exits with its code: cmd on Windows, and sh on
    /// Linux and macOS, where the exit after the command keeps the shell from replacing itself with dotnet.
    /// </summary>
    private static ProcessStartInfo UnderAShell(string dll) => OperatingSystem.IsWindows()
        ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", "dotnet", dll } }
        : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "\"$0\" \"$@\"; exit $?", "dotnet", dll } };

    /// <summary>The process started: the server, or, for a server under a parent of its own, the shell it runs under.</summary>
    public int Pid => _process.Id;

    /// <summary>
    /// Ends the shell a server under a parent of its own runs under, and not the server, which then runs on with its
    /// input still open and the process that started it gone. The wait for the shell to end is bounded.
    /// </summary>
    public async Task EndParentAsync()
    {
        _process.Kill(entireProcessTree: false);
        using var bounded = new CancellationTokenSource(ExitPatience);
        await _process.WaitForExitAsync(bounded.Token);
    }

    public async Task<JObject> RequestAsync(string method, JObject parameters)
    {
        var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method, ["params"] = parameters };
        string? line;
        try
        {
            await _process.StandardInput.WriteLineAsync(request.ToString(Newtonsoft.Json.Formatting.None));
            await _process.StandardInput.FlushAsync();
            // The server answers within two minutes; a server that does not fails the test, not the run.
            line = await _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (IOException)
        {
            // The pipe closed under the request: the server has ended.
            line = null;
        }
        if (line == null)
        {
            // A server that ended has no answer to give: the failure says how it ended, a stack overflow's code among them.
            using var bounded = new CancellationTokenSource(ExitPatience);
            await _process.WaitForExitAsync(bounded.Token);
            var stderr = await Stderr(ExitPatience);
            throw new InvalidOperationException($"the doclens server ended before it answered {method}, with exit code 0x{_process.ExitCode:X8}; "
                + $"stderr begins: {stderr[..Math.Min(stderr.Length, 300)]}");
        }
        return TestCorpus.ParseJson(line);
    }

    public async Task<JObject> CallAsync(string tool, JObject arguments)
    {
        var response = await RequestAsync("tools/call", new JObject { ["name"] = tool, ["arguments"] = arguments });
        return TestCorpus.ParseJson(response["result"]!["content"]![0]!["text"]!.Value<string>()!);
    }

    /// <summary>
    /// Everything the process writes to stdout until it closes it, read as it is written and waited for at
    /// most <paramref name="patience"/>: for a command that answers once and ends, not for a server.
    /// </summary>
    public async Task<string> OutputAsync(TimeSpan patience) => await _process.StandardOutput.ReadToEndAsync().WaitAsync(patience);

    /// <summary>The code the server exited with, once it has exited.</summary>
    public int ExitCode => _process.ExitCode;

    /// <summary>How long a server may take to exit once its input is closed; a close of the index is quick.</summary>
    public static readonly TimeSpan ExitPatience = TimeSpan.FromSeconds(60);

    /// <summary>Closes the server's input, as a client that is done does, and waits for it to exit; returns what it wrote to stderr.</summary>
    public async Task<string> CloseAsync()
    {
        _process.StandardInput.Close();
        return await ExitWithinAsync(ExitPatience);
    }

    /// <summary>
    /// Waits for the server to exit, for at most <paramref name="patience"/>.
    /// A server that is still running then is killed and the wait fails with
    /// what it wrote to stderr: a test never waits on a child process without
    /// end, which is how a stuck child hangs a whole run with the test host idle.
    /// </summary>
    public async Task<string> ExitWithinAsync(TimeSpan patience)
    {
        using var bounded = new CancellationTokenSource(patience);
        try
        {
            await _process.WaitForExitAsync(bounded.Token);
        }
        catch (OperationCanceledException)
        {
            // A kill is a request too: the wait for it, and for what the server wrote, is bounded like the one before it.
            _process.Kill(entireProcessTree: true);
            using var killed = new CancellationTokenSource(patience);
            await _process.WaitForExitAsync(killed.Token);
            throw new TimeoutException($"the doclens server did not exit within {patience.TotalSeconds:0.#} s and was killed; stderr: {await Stderr(patience)}");
        }
        return await Stderr(patience);
    }

    /// <summary>What the server wrote to stderr, once the stream ends, waited for at most <paramref name="patience"/>.</summary>
    private async Task<string> Stderr(TimeSpan patience)
    {
        using var bounded = new CancellationTokenSource(patience);
        return await _stderr.WaitAsync(bounded.Token);
    }

    /// <summary>Releases the process, killing it first if a failed test left it running.</summary>
    public void Dispose()
    {
        if (!_process.HasExited)
            _process.Kill(entireProcessTree: true);
        _process.Dispose();
    }
}
