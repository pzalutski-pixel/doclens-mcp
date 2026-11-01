using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// Directory links, for the tests that need one. A link is the only way to
/// make a path lead somewhere its spelling does not say, so it is how the
/// filesystem walk's escape routes and the data directory's containment check
/// are both proven — and neither test may quietly pass on a machine that
/// refused to create the link, so the refusal is asserted rather than skipped.
/// </summary>
internal static class PlatformLinks
{
    /// <summary>
    /// Creates a directory link, the way the platform makes them: a junction on
    /// Windows (<c>mklink /J</c>, which needs no privilege), a symbolic link
    /// everywhere else. Returns null on success, or what went wrong.
    /// </summary>
    internal static string? TryLinkDirectory(string link, string target)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
                return Directory.ResolveLinkTarget(link, returnFinalTarget: true) == null
                    ? "the symbolic link was created but resolves to nothing"
                    : null;
            }

            var (code, output, error) = BoundedProcess.Run(new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target }
            });
            // A tool that hangs is a defect, not a refusal, so it is not worded as one.
            if (code == null)
                return $"the link tool did not exit within {BoundedProcess.Patience.TotalSeconds:0} s and was killed";
            if (code != 0)
                return $"mklink /J exited {code}: {error}{output}";
            return Directory.Exists(link) ? null : "mklink /J reported success but created nothing";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Creates a symbolic link to a file. Linux and macOS make one for anybody;
    /// Windows makes one only for an administrator or in developer mode, and
    /// otherwise refuses with the privilege error (1314), which is returned as
    /// the problem. Returns null on success, or what went wrong.
    /// </summary>
    internal static string? TryLinkFile(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return File.ResolveLinkTarget(link, returnFinalTarget: true) == null
                ? "the symbolic link was created but resolves to nothing"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
        }
    }

    /// <summary>
    /// The only reason a link test may stop early. It is an assertion, not a
    /// skip: a machine that cannot create a link says so in one of these four
    /// ways — Windows's privilege error for a file link among them — and
    /// anything else is a defect in the test, which then fails.
    /// </summary>
    internal static void RefusedByThePlatform(string problem) =>
        problem.Should().Match<string>(p => p.Contains("mklink", StringComparison.Ordinal)
                || p.Contains("UnauthorizedAccessException", StringComparison.Ordinal)
                || p.Contains("Win32Exception", StringComparison.Ordinal)
                || (OperatingSystem.IsWindows() && p.Contains("(0x80070522)", StringComparison.Ordinal)),
            "the only acceptable reason not to run this check is that the platform refused to create the link");
}
