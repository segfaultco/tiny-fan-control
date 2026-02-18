namespace FanControl.Core.Models;

public sealed record class TemperatureSensor(string Id)
{
    private double? _currentTemperature;

    public string Name { get; init; } = string.Empty;

    public void UpdateMeasurements(double? currentTemperature)
    {
        _currentTemperature = currentTemperature;
    }

    public double? GetCurrentTemperature() => _currentTemperature;
}
