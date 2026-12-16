namespace TinyFanControl.Update;

/// <summary>What runs now.</summary>
/// <param name="Version">Three numbers, as in a release.</param>
/// <param name="Architecture">As in <see cref="ReleasePackage.Architecture"/>.</param>
public sealed record InstalledProduct(Version Version, string Architecture);
