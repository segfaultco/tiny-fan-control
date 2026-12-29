namespace TinyFanControl.Update;

/// <summary>The app, which any signed-in user may have open, and which must be closed while its files are replaced.</summary>
public interface ITrayApp
{
    /// <summary>Gets the users who have it open, as something to give <see cref="ReopenAsync"/>, also in a later process.</summary>
    IReadOnlyList<string> GetUsers();

    /// <summary>Waits for every copy to close itself, as it does when it sees <see cref="UpdatePhase.Installing"/>, and then ends those that didn't.</summary>
    Task CloseAsync(CancellationToken cancellationToken);

    /// <summary>Opens it for each of the users, with its window. A user who has signed out meanwhile is left out.</summary>
    Task ReopenAsync(IReadOnlyList<string> users, CancellationToken cancellationToken);
}
