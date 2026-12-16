namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>
/// The mutex that programs reading the embedded controller agree on, LibreHardwareMonitor among them. Windows' own driver
/// doesn't take it.
/// </summary>
internal sealed class EcBusMutex : IEcBusLock
{
    private const string Name = @"Global\Access_EC";

    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(500);

    private readonly Mutex mutex;

    private EcBusMutex(Mutex mutex) => this.mutex = mutex;

    /// <summary>
    /// Gets the shared mutex. Where this process may neither create nor open it, gets one of its own instead, which keeps
    /// its own threads apart and nothing more.
    /// </summary>
    public static EcBusMutex Create()
    {
        try
        {
            return new(new Mutex(false, Name));
        }
        catch (UnauthorizedAccessException)
        {
            return new(Mutex.TryOpenExisting(Name, out var existing) ? existing : new Mutex(false));
        }
    }

    public void Enter()
    {
        try
        {
            if (!mutex.WaitOne(Wait))
                throw new TimeoutException("Another program held the embedded controller too long.");
        }
        catch (AbandonedMutexException)
        {
            // A program died holding it: it is ours now.
        }
    }

    public void Exit() => mutex.ReleaseMutex();

    public void Dispose() => mutex.Dispose();
}
