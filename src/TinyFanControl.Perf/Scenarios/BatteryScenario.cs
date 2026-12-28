using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TinyFanControl.Perf.Scenarios;

internal sealed partial class BatteryScenario : IScenario
{
    public string Name => "battery";
    public string Usage => "[--seconds 900]";
    public string Description => "Whole-machine battery discharge in Wh and average W. Unplug first. Minimum 300 s.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var duration = TimeSpan.FromSeconds(options.Int("seconds", 900, min: 300));
        if (!OperatingSystem.IsWindows()) return Unavailable("Windows is required.");

        var discharge = new Discharge();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            const int systemBatteryState = 5;
            var status = CallNtPowerInformation(systemBatteryState, 0, 0, out var state, Marshal.SizeOf<BatteryState>());
            if (status != 0) return Unavailable($"Windows battery query failed (0x{status:X8}).");
            if (discharge.Sample(state, clock.Elapsed) is { } error) return Unavailable(error);
            if (discharge.Elapsed >= duration) break;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }

        report.Add("elapsed_s", discharge.Elapsed.TotalSeconds);
        report.Add("samples", discharge.Samples);
        report.Add("machine_energy_wh", discharge.WattHours, "F4");
        report.Add("machine_average_w", discharge.AverageWatts, "F3");
        return 0;
    }

    private static int Unavailable(string reason)
    {
        Console.Error.WriteLine($"Cannot measure battery discharge. {reason}");
        return 1;
    }

    internal sealed class Discharge
    {
        private TimeSpan _previous;
        private double _watts;
        private byte _tag;

        public int Samples { get; private set; }
        public TimeSpan Elapsed { get; private set; }
        public double WattHours { get; private set; }
        public double AverageWatts => WattHours / Elapsed.TotalHours;

        public string? Sample(BatteryState state, TimeSpan time)
        {
            if (state.Present == 0) return "No battery.";
            if (state.AcOnline != 0 || state.Charging != 0 || state.Discharging == 0)
                return "The machine must stay unplugged and discharging.";
            if (state.Rate is >= -1 or int.MinValue) return "No valid discharge rate in mW.";

            var watts = state.Rate / -1000.0;
            if (Samples > 0)
            {
                if (state.Tag != _tag) return "The battery changed.";
                var interval = time - _previous;
                if (interval <= TimeSpan.Zero || interval > TimeSpan.FromSeconds(10))
                    return "Sampling was interrupted.";

                WattHours += (_watts + watts) / 2 * interval.TotalHours;
                Elapsed += interval;
            }

            Samples++;
            _tag = state.Tag;
            _watts = watts;
            _previous = time;
            return null;
        }
    }

    // SYSTEM_BATTERY_STATE in winnt.h. Windows declares Rate as DWORD but reports signed mW.
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct BatteryState
    {
        [FieldOffset(0)] public byte AcOnline;
        [FieldOffset(1)] public byte Present;
        [FieldOffset(2)] public byte Charging;
        [FieldOffset(3)] public byte Discharging;
        [FieldOffset(7)] public byte Tag;
        [FieldOffset(16)] public int Rate;
    }

    [LibraryImport("powrprof.dll")]
    private static partial int CallNtPowerInformation(int level, nint input, int inputSize, out BatteryState state, int size);
}
