namespace FanControl.Update;

/// <summary>What runs now.</summary>
/// <param name="Version">Three numbers, as in a release's manifest.</param>
/// <param name="Rid">.NET's name for this kind of PC, e.g. <c>win-x64</c>.</param>
public sealed record InstalledProduct(Version Version, string Rid);
