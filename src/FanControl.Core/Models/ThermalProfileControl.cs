namespace FanControl.Core.Models;

/// <summary>One of the modes a vendor's firmware offers, such as Quiet, Balanced or Performance.</summary>
/// <param name="Id">The profile's device id, starting with its backend's id, e.g. <c>sim:profile/quiet</c>.</param>
/// <param name="Name">What the vendor calls it.</param>
public sealed record ThermalProfile(string Id, string Name);

/// <summary>
/// A firmware's choice of thermal profiles. The firmware runs the fans itself in every profile, so choosing one is
/// not manual control: it is never released, and it stays when the app stops.
/// </summary>
public sealed class ThermalProfileControl
{
    /// <param name="id">The control's device id, starting with its backend's id.</param>
    /// <param name="profiles">The profiles to choose from; at least one, with unique ids.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is blank, or the profiles are empty or share an id.</exception>
    public ThermalProfileControl(string id, IEnumerable<ThermalProfile> profiles)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        ArgumentNullException.ThrowIfNull(profiles);

        var profileList = profiles.ToArray();
        if (profileList.Length == 0)
            throw new ArgumentException("A thermal profile control needs at least one profile.", nameof(profiles));

        if (profileList.DistinctBy(profile => profile.Id, StringComparer.OrdinalIgnoreCase).Count() != profileList.Length)
            throw new ArgumentException("Thermal profile ids must be unique.", nameof(profiles));

        Id = id;
        Profiles = profileList;
    }

    public string Id { get; }

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<ThermalProfile> Profiles { get; }

    /// <summary>
    /// Gets the id of the profile the firmware runs, as last read or selected, or <see langword="null"/> when unknown.
    /// </summary>
    public string? ActiveProfileId { get; private set; }

    /// <summary>
    /// Gets or sets the hardware-specific delegate that reads which profile the firmware runs, by id, or
    /// <see langword="null"/> when the hardware can't tell.
    /// </summary>
    public Func<CancellationToken, ValueTask<string?>>? RefreshHandler { get; set; }

    /// <summary>
    /// Gets the hardware-specific delegate that switches the firmware to a profile, by id.
    /// </summary>
    public Func<string, CancellationToken, Task> SelectHandler { get; init; } =
        (_, _) => throw new InvalidOperationException("This thermal profile control has no select operation configured.");

    /// <summary>Returns whether one of <see cref="Profiles"/> has <paramref name="profileId"/>.</summary>
    public bool Contains(string profileId) =>
        Profiles.Any(profile => string.Equals(profile.Id, profileId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads which profile the firmware runs through <see cref="RefreshHandler"/>, when there is one.</summary>
    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        ActiveProfileId = await RefreshHandler(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Switches the firmware to the profile with <paramref name="profileId"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when no profile has <paramref name="profileId"/>.</exception>
    public async Task SelectAsync(string profileId, CancellationToken cancellationToken = default)
    {
        var profile = Profiles.FirstOrDefault(candidate => string.Equals(candidate.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Thermal profile '{profileId}' is not one of '{Id}'.", nameof(profileId));

        await SelectHandler(profile.Id, cancellationToken).ConfigureAwait(false);
        ActiveProfileId = profile.Id;
    }
}
