using System.Runtime.Versioning;
using FanControl.Ipc;
using Spectre.Console;

namespace FanControl.CLI;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private static Task<int> Main(string[] args) =>
        FanControlCli.RunAsync(args, new PipeDaemonClient(), AnsiConsole.Console, Console.Error);
}
