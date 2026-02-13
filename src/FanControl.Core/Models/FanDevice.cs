namespace FanControl.Core.Models;

public class FanDevice : IEquatable<FanDevice>
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double? CurrentSpeed { get; set; }
    public double? CurrentSpeedPercent { get; set; }
    public double? MinimumSpeed { get; set; }
    public double? MaximumSpeed { get; set; }
    public bool IsControllable { get; set; }

    public bool Equals(FanDevice? other) => other is not null && Id == other.Id;

    public override int GetHashCode() => Id.GetHashCode();
}
