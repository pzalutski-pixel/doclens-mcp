using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// Taking a permission away from a directory, for the tests that need one the
/// process cannot read or write: <c>icacls</c> on Windows, <c>chmod</c>
/// elsewhere. No such test may quietly pass on a machine that refused the denial —
/// running elevated, or without the tool — so the refusal is asserted by
/// <see cref="RefusedByThePlatform"/> rather than skipped.
/// </summary>
internal static class PlatformPermissions
{
    /// <summary>
    /// The only reason a denial test may stop early, asserted rather than
    /// skipped: a machine that will not deny this user says so in one of these
    /// ways, and anything else is a defect in the test, which then fails.
    /// </summary>
    internal static void RefusedByThePlatform(string problem) =>
        problem.Should().Match<string>(p => p.Contains("icacls", StringComparison.Ordinal)
                || p.Contains("chmod", StringComparison.Ordinal)
                || p.Contains("still readable", StringComparison.Ordinal)
                || p.Contains("still writable", StringComparison.Ordinal),
            "the only acceptable reason not to run this check is that the platform refused the denial");

    /// <summary>Makes a directory unreadable for this user, or says why it could not.</summary>
    internal static string? TryDenyRead(string directory)
    {
        var result = OperatingSystem.IsWindows()
            ? RunTool("icacls", new[] { directory, "/deny", $"{Environment.UserName}:(OI)(CI)(RX)" })
            : RunTool("chmod", new[] { "000", directory });
        if (result != null)
            return result;
        try
        {
            _ = Directory.EnumerateFileSystemEntries(directory).Count();
            return $"{directory} is still readable after the denial (running elevated?)";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static void RestoreRead(string directory)
    {
        if (OperatingSystem.IsWindows())
            RunTool("icacls", new[] { directory, "/remove:d", Environment.UserName });
        else
            RunTool("chmod", new[] { "700", directory });
    }

    /// <summary>
    /// Makes a directory one this user can read but not add anything to, or
    /// says why it could not; <paramref name="tree"/> takes writing away from
    /// everything already under it too, the way a read-only checkout is. What
    /// the denial is checked by is the one thing it is for: creating an entry
    /// in the directory must fail.
    /// </summary>
    internal static string? TryDenyWrite(string directory, bool tree = false)
    {
        var result = OperatingSystem.IsWindows()
            ? RunTool("icacls", tree
                ? new[] { directory, "/deny", $"{Environment.UserName}:(OI)(CI)(WD,AD)", "/T" }
                : new[] { directory, "/deny", $"{Environment.UserName}:(WD,AD)" })
            : RunTool("chmod", tree ? new[] { "-R", "a-w", directory } : new[] { "555", directory });
        if (result != null)
            return result;
        var probe = Path.Combine(directory, "probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return $"{directory} is still writable after the denial (running elevated?)";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static void RestoreWrite(string directory, bool tree = false)
    {
        if (OperatingSystem.IsWindows())
            RunTool("icacls", tree ? new[] { directory, "/remove:d", Environment.UserName, "/T" } : new[] { directory, "/remove:d", Environment.UserName });
        else
            RunTool("chmod", tree ? new[] { "-R", "u+w", directory } : new[] { "755", directory });
    }

    /// <summary>Runs a platform tool; returns null on success, or the reason it could not be used.</summary>
    private static string? RunTool(string fileName, IReadOnlyList<string> arguments)
    {
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(fileName);
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);
            var (code, _, error) = BoundedProcess.Run(info);
            // A tool that hangs is a defect, not a refusal, so it is not worded as one.
            return code switch
            {
                0 => null,
                null => $"the permission tool did not exit within {BoundedProcess.Patience.TotalSeconds:0} s and was killed",
                _ => $"{fileName} exited {code}: {error}"
            };
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return $"{fileName} could not be run: {ex.GetType().Name}";
        }
    }
}
