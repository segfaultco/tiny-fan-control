namespace FanControl.Core.Models;

public sealed record class FanDevice(string Id)
{
    private static readonly Func<double, CancellationToken, Task> NotSupportedUpdateSpeedHandler = (_, _) =>
        throw new InvalidOperationException("This fan does not support speed updates.");

    private double? _currentSpeed;

    public string Name { get; init; } = string.Empty;
    public double? MinimumSpeed { get; init; }
    public double? MaximumSpeed { get; init; }
    public bool IsControllable { get; init; }
    public Func<double, CancellationToken, Task> UpdateSpeedHandler { get; init; } = NotSupportedUpdateSpeedHandler;

    public static Func<double, CancellationToken, Task> UnsupportedUpdateSpeedHandler => NotSupportedUpdateSpeedHandler;

    public void UpdateMeasurements(double? currentSpeed)
    {
        _currentSpeed = currentSpeed;
    }

    public double? GetCurrentSpeed() => _currentSpeed;

    public Task UpdateSpeed(double speed, CancellationToken cancellationToken = default)
        => UpdateSpeedHandler(speed, cancellationToken);
}
