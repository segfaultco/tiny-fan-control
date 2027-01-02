namespace TinyFanControl.WinUI3.Models;

/// <summary>Why the service doesn't answer.</summary>
public enum ServiceProblem
{
    /// <summary>Windows doesn't say, or another program answers in the service's place. The error has what is known.</summary>
    Unknown,
    NotInstalled,
    Disabled,
    Stopped,

    /// <summary>Windows is starting it now.</summary>
    Starting,

    /// <summary>It runs, but doesn't answer.</summary>
    NotAnswering,

    /// <summary>It answers, but speaks another version of the protocol than the app.</summary>
    VersionMismatch,
}
