namespace FanControl.Core.Models;

public class TemperatureSensor : IEquatable<TemperatureSensor>
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double? CurrentTemperature { get; set; }

    public bool Equals(TemperatureSensor? other) => other is not null && Id == other.Id;

    public override int GetHashCode() => Id.GetHashCode();
}
