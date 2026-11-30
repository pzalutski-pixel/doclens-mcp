using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A corpus root that is gone, or that this process may not read, fails the call with
/// VERIFICATION_FAILED naming the root, rather than answering from the index the last sync left.
/// A subdirectory that cannot be read is only a listing warning and a best_effort reason
/// (FileSystemConnectorTests).
/// </summary>
public sealed class ACorpusRootThatCannotBeListedTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>The corpus loaded, then <paramref name="change"/> done to its root, then map over the wire, as a client reads it.</summary>
    private async Task<JObject> MapAfterAsync(Func<Task> change)
    {
        using var tools = await _corpus.LoadedAsync();
        var mcp = new McpHarnessOps(Composition.ServerForTests(_corpus.Config, tools: tools.ToolSet, log: NullLog.Instance));
        await change();
        return await mcp.CallToolAsync("map");
    }

    private void FailsNamingTheRoot(JObject answer, string why)
    {
        answer["success"]!.Value<bool>().Should().BeFalse($"a root that cannot be listed verifies nothing: {answer}");
        answer["error"]!["code"]!.Value<string>().Should().Be("VERIFICATION_FAILED");
        answer["error"]!["message"]!.Value<string>().Should().Be(
            $"Could not verify the corpus against its sources: the corpus root {Path.GetFullPath(_corpus.Root)} {why}");
    }

    [Fact]
    public async Task ARootThatIsGone_FailsTheCall()
    {
        FailsNamingTheRoot(await MapAfterAsync(() =>
        {
            Directory.Delete(_corpus.Root, recursive: true);
            return Task.CompletedTask;
        }), "does not exist");
    }

    [Fact]
    public async Task ARootThisProcessMayNotRead_FailsTheCall()
    {
        string? problem = null;
        try
        {
            var answer = await MapAfterAsync(() =>
            {
                problem = PlatformPermissions.TryDenyRead(_corpus.Root);
                return Task.CompletedTask;
            });
            if (problem != null)
            {
                PlatformPermissions.RefusedByThePlatform(problem);
                return;
            }
            FailsNamingTheRoot(answer, "could not be listed");
        }
        finally
        {
            PlatformPermissions.RestoreRead(_corpus.Root);
        }
    }
}
