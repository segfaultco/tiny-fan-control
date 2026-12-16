namespace TinyFanControl.Update;

/// <summary>An MSI of a release, as a line of its SHA256SUMS lists it. Only <see cref="ReleaseVerifier"/> reads one.</summary>
/// <param name="Version">Three numbers, which is what Windows Installer compares.</param>
/// <param name="Architecture">The kind of PC it is for, e.g. <c>x64</c>.</param>
/// <param name="Sha256">In hexadecimal.</param>
public sealed record ReleasePackage(Version Version, string Architecture, string Sha256)
{
    /// <summary>As the installer project names it.</summary>
    public string FileName => $"TinyFanControl-{Version}-{Architecture}.msi";
}
