namespace TinyFanControl.Hardware.Dell;

/// <summary>The calls a Dell laptop's firmware takes. Protocol: <c>.issue/hw/dell.md</c>.</summary>
internal interface IDellFirmware : IDisposable
{
    /// <summary>Reads the list that <paramref name="method"/> gives: the machine's fans, or its temperature sensors.</summary>
    byte[] ReadList(uint method);

    /// <summary>Runs a fan or temperature command. Returns <see langword="null"/> when the firmware refuses.</summary>
    uint? Run(uint command, uint argument);

    /// <summary>Reads or selects a thermal mode. Returns <see langword="null"/> when the firmware refuses.</summary>
    ThermalModes? RunThermal(uint operation, uint argument);
}

/// <param name="Supported">The modes the machine has, a bit each.</param>
/// <param name="Current">The mode it is in.</param>
/// <param name="AcousticMode">A setting of its own that selecting a mode writes too, so it has to be passed back.</param>
internal readonly record struct ThermalModes(uint Supported, uint Current, uint AcousticMode);
