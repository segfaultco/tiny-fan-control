namespace FanControl.Hardware.Handhelds.Lenovo;

/// <summary>The calls a Legion Go's firmware takes. Protocol: <c>.issue/hw/handhelds.md</c>.</summary>
internal interface ILegionGoFirmware : IDisposable
{
    /// <summary>Reads a value the firmware numbers, or <see langword="null"/> when it doesn't give it.</summary>
    uint? ReadFeature(uint id);

    /// <summary>Reads the thermal mode, or <see langword="null"/> when the firmware doesn't give it.</summary>
    uint? ReadMode();

    void SelectMode(uint mode);

    /// <summary>Reads the stored fan table: one speed per temperature step, in percent.</summary>
    uint[] ReadFanTable();

    /// <param name="table">A table as <see cref="LegionGoFanTable.Encode"/> lays it out.</param>
    void WriteFanTable(byte[] table);
}
