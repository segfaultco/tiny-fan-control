using System.CommandLine.Parsing;

namespace TinyFanControl.CLI.Commands;

/// <summary>The <c>--output</c> of the commands that save a file.</summary>
internal static class OutputPath
{
    /// <summary>Refuses a path that names no file, such as an empty one or a drive.</summary>
    public static string Parse(ArgumentResult result)
    {
        var path = result.Tokens[0].Value;
        if (string.IsNullOrWhiteSpace(path) || Path.GetFileName(Path.GetFullPath(path)).Length == 0)
        {
            result.AddError("--output must name a file.");
        }

        return path;
    }
}
