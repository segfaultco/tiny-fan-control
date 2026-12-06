namespace FanControl.Hardware.Handhelds.Asus;

/// <summary>The calls a ROG Ally's firmware takes. Protocol: <c>.issue/hw/handhelds.md</c>.</summary>
internal interface IAllyFirmware : IDisposable
{
    /// <summary>Reads what the firmware numbers <paramref name="deviceId"/>, or <see langword="null"/> when it doesn't give it.</summary>
    int? Read(uint deviceId);

    /// <summary>Writes to what the firmware numbers <paramref name="deviceId"/>.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the firmware refuses.</exception>
    void Write(uint deviceId, ReadOnlySpan<byte> payload);
}
