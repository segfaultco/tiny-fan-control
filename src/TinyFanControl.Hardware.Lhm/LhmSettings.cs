using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// LibreHardwareMonitor's settings, kept in memory as its own are, except that a fan control nobody wrote yet holds
/// full speed rather than 0.
/// </summary>
/// <remarks>
/// Taking a control over writes the value it holds, then the one asked for. The value of a control nobody wrote comes
/// from these settings. When LibreHardwareMonitor loses the second write, as it does when another program holds the
/// chip's bus, the fan keeps the first: with LibreHardwareMonitor's own settings that is 0, and the fan stops.
/// </remarks>
internal sealed class LhmSettings : ISettings
{
    /// <summary>The end of the key a control's value is kept under: its sensor's identifier, then this.</summary>
    private const string ControlValueSuffix = "/control/value";

    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);

    public bool Contains(string name) => values.ContainsKey(name);

    public void SetValue(string name, string value) => values[name] = value;

    public string GetValue(string name, string value) =>
        values.TryGetValue(name, out var stored) ? stored
        : name.EndsWith(ControlValueSuffix, StringComparison.Ordinal) ? "100"
        : value;

    public void Remove(string name) => values.Remove(name);
}
