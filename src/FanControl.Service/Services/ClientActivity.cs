using System.Diagnostics;

namespace FanControl.Service;

/// <summary>
/// Remembers when an IPC client last asked for state, so the daemon only keeps display-only readings fresh while
/// someone is looking at them.
/// </summary>
public sealed class ClientActivity
{
    /// <summary>A client counts as watching for this long after its last request. UI clients poll every 2 s.</summary>
    public static readonly TimeSpan WatchWindow = TimeSpan.FromSeconds(10);

    private long _lastRequestTimestamp;

    public void RecordRequest() => Interlocked.Exchange(ref _lastRequestTimestamp, Stopwatch.GetTimestamp());

    public bool IsWatched
    {
        get
        {
            var last = Interlocked.Read(ref _lastRequestTimestamp);
            return last != 0 && Stopwatch.GetElapsedTime(last) < WatchWindow;
        }
    }
}
