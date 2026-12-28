using TinyFanControl.Perf;
using TinyFanControl.Perf.Scenarios;

// tfcperf <scenario> [options]. Prints key=value lines. Exit code 0 = the scenario ran (a bad result is still a
// result, so Strobe can time both sides), 1 = it could not measure (app crashed, no sensors), 2 = bad usage.
IScenario[] scenarios =
[
    new TicksScenario(),
    new HardwareScenario(),
    new IdleTickScenario(),
    new PersistScenario(),
    new UncleanExitScenario(),
    new SimTickScenario(),
    new ServiceScenario(),
    new AppScenario(),
    new GuiScenario(),
    new BatteryScenario(),
    new Verify(),
];

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintUsage();
    return args.Length == 0 ? 2 : 0;
}

var scenario = scenarios.FirstOrDefault(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase));
if (scenario is null)
{
    Console.Error.WriteLine($"Unknown scenario '{args[0]}'.");
    PrintUsage();
    return 2;
}

try
{
    return await scenario.RunAsync(new Options(args.Skip(1).ToArray()), new Report());
}
catch (UsageException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine($"usage: tfcperf {scenario.Name} {scenario.Usage}");
    return 2;
}

void PrintUsage()
{
    Console.Error.WriteLine("usage: tfcperf <scenario> [options]");
    foreach (var s in scenarios)
    {
        Console.Error.WriteLine($"  {s.Name,-13} {s.Usage}");
        Console.Error.WriteLine($"  {"",-13} {s.Description}");
    }
}
