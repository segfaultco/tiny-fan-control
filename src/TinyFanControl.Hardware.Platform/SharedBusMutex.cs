namespace TinyFanControl.Hardware.Platform;

/// <summary>
/// A mutex that programs reading the same bus agree on by name, LibreHardwareMonitor among them. Windows' own drivers
/// don't take it.
/// </summary>
public sealed class SharedBusMutex : IDisposable
{
    private readonly Mutex mutex;

    /// <remarks>
    /// Where this process may neither create nor open the shared mutex, it gets one of its own instead, which keeps its
    /// own threads apart and nothing more.
    /// </remarks>
    public SharedBusMutex(string name)
    {
        try
        {
            mutex = new Mutex(false, name);
        }
        catch (UnauthorizedAccessException)
        {
            mutex = Mutex.TryOpenExisting(name, out var existing) ? existing : new Mutex(false);
        }
    }

    /// <summary>Takes the bus, or gives up after <paramref name="wait"/> while another program holds it.</summary>
    public bool TryEnter(TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            return true; // A program died holding it: it is ours now.
        }
    }

    public void Exit() => mutex.ReleaseMutex();

    public void Dispose() => mutex.Dispose();
}
