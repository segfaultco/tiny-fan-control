using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using TinyFanControl.App;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Service;

/// <summary>What the service knows about itself, the machine and its hardware, for someone to diagnose a problem with.</summary>
/// <remarks>Nothing is kept for it: it is put together when a client asks.</remarks>
internal static class ServiceReport
{
    /// <summary>The version, and the commit it was built from when the build knew it.</summary>
    private static string Version =>
        typeof(ServiceReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;

    public static async Task<string> WriteAsync(ITinyFanControlApp app, IConfiguration configuration, CancellationToken cancellationToken)
    {
        using var process = Process.GetCurrentProcess();
        var machine = MachineIdentity.Current();

        var text = new StringBuilder();
        text.AppendLine($"TinyFanControl service {Version}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}");
        text.AppendLine($"Running since {process.StartTime:yyyy-MM-dd HH:mm:ss zzz}, {(Environment.IsPrivilegedProcess ? "elevated" : "not elevated")}");
        text.AppendLine($"Private memory {process.PrivateMemorySize64 >> 20} MB, processor time {process.TotalProcessorTime}, {process.Threads.Count} threads, {process.HandleCount} handles");
        text.AppendLine($"Machine: {machine.Manufacturer}, {machine.Product} ({machine.SystemFamily}), board {machine.Board}, BIOS {machine.BiosVersion}");

        text.AppendLine().AppendLine("Configuration");
        foreach (var (key, value) in configuration.GetSection("TinyFanControl").AsEnumerable())
        {
            if (value is not null)
                text.AppendLine($"{key} = {value}");
        }

        text.AppendLine().AppendLine("Hardware");
        try
        {
            text.AppendLine(await app.DescribeHardwareAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            text.AppendLine(exception.ToString()); // and what comes before it still reaches the client
        }

        return text.ToString();
    }
}
