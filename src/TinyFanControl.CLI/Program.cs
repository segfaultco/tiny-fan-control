using System.Runtime.Versioning;
using Spectre.Console;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private static Task<int> Main(string[] args) =>
        TinyFanControlCli.RunAsync(args, new PipeDaemonClient(), AnsiConsole.Console, Console.Error);
}
