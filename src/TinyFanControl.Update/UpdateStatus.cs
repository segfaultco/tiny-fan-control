namespace TinyFanControl.Update;

public enum UpdatePhase
{
    Idle,
    Checking,
    Downloading,

    /// <summary>About to replace every file: the app closes itself, and is opened again afterwards.</summary>
    Installing,

    /// <summary>This service was started by an install, or after one, and waits to see how it went. The app can stay open.</summary>
    Finishing,
}

/// <param name="Current">The version that runs.</param>
/// <param name="Available">The newer version that the last check found, if any.</param>
/// <param name="Percent">How much of the update is downloaded.</param>
/// <param name="JustUpdated">Whether the last install brought the version that runs, until this service stops or installs another.</param>
/// <param name="CheckError">Why the last check failed, or null when it didn't.</param>
/// <param name="InstallError">Why the last install failed, or null when it didn't.</param>
/// <param name="LastChecked">When the last check that didn't fail was, if there was one since this service started.</param>
public sealed record UpdateStatus(
    UpdatePhase Phase,
    Version Current,
    bool AutomaticChecks,
    Version? Available = null,
    int Percent = 0,
    bool JustUpdated = false,
    string? CheckError = null,
    string? InstallError = null,
    DateTimeOffset? LastChecked = null);
