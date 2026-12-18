namespace TinyFanControl.Update;

/// <summary>Keeps what must outlive the process.</summary>
public interface IUpdateStateStore
{
    /// <summary>The saved state; the default one when there is none, or none that can be read.</summary>
    UpdateState Rehydrate();

    void Persist(UpdateState state);
}

/// <param name="AutomaticChecks">Whether to look for updates without being asked.</param>
/// <param name="Target">The version that is being installed, if any.</param>
/// <param name="ReopenFor">The users to open the app for again afterwards.</param>
public sealed record UpdateState(bool AutomaticChecks = true, Version? Target = null, IReadOnlyList<string>? ReopenFor = null);
