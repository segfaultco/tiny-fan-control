namespace TinyFanControl.Core.Hardware;

/// <summary>Puts the CPU to work, so that temperatures and the fans' speeds move.</summary>
public interface ICpuLoad
{
    /// <summary>Starts the work; disposing the result stops it.</summary>
    IDisposable Start();
}
