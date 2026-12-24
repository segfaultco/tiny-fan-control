namespace Windows.Win32.System.Wmi;

/// <summary>Exposes the CLSID that CsWin32 generated: its own <c>CreateInstance</c> gets it by reflection.</summary>
internal partial class WbemLocator
{
    internal static Guid Clsid => CLSID_WbemLocator;
}
