using TinyFanControl.Core.Hardware;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>A CPU load that only says whether it runs.</summary>
internal sealed class FakeCpuLoad : ICpuLoad
{
    public bool IsRunning { get; private set; }

    public int Starts { get; private set; }

    public IDisposable Start()
    {
        IsRunning = true;
        Starts++;
        return new Stop(this);
    }

    private sealed class Stop(FakeCpuLoad load) : IDisposable
    {
        public void Dispose() => load.IsRunning = false;
    }
}
