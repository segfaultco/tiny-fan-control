using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>The mutex that programs reading the embedded controller agree on.</summary>
internal sealed class EcBusMutex : IEcBusLock
{
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(500);

    private readonly SharedBusMutex mutex = new(@"Global\Access_EC");

    public void Enter()
    {
        if (!mutex.TryEnter(Wait))
            throw new TimeoutException("Another program held the embedded controller too long.");
    }

    public void Exit() => mutex.Exit();

    public void Dispose() => mutex.Dispose();
}
