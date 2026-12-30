using System.Reflection;

namespace DocLensMcp.Configuration;

/// <summary>What <c>doclens --help</c> prints: what the program is, each way to run it, and where its settings are documented.</summary>
internal static class CommandLineHelp
{
    /// <summary>The project's address, which the build writes into the assembly from the project file.</summary>
    private static readonly string? _project = typeof(CommandLineHelp).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value;

    public static string Text => $"""
        doclens is an MCP server that finds what a folder of documents says on a question,
        however it is worded, and returns the passages as written, cited by file, heading and lines.

        usage:
          doclens                       start the server on stdin and stdout, for an MCP client
          doclens models [--check]      download the configured local models; --check also runs each once
          doclens eval <fixture-dir>    score search against a fixture's gold questions, with any of
                                        [--corpus <folder>] [--baseline <file>] [--write-baseline <file>]
                                        [--configurations <file>] [--only <name,...>] [--data <folder>] [--json]
          doclens --help | -h | help    print this
          doclens --version             print the version

        Settings are DOCLENS_* environment variables, such as DOCLENS_CORPUS_PATH, the folder to load at start.
        Each is documented at {_project}#configuration

        """;
}
