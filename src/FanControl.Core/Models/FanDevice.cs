namespace FanControl.Core.Models;

public sealed record class FanDevice
{
    private static readonly Func<double, CancellationToken, Task> UnsupportedUpdateSpeedHandler = (_, _) => throw new InvalidOperationException("This fan does not support speed updates.");
    public string Id { get; }
    public string Name { get; init; } = string.Empty;
    public double? MinimumSpeed { get; init; }
    public double? MaximumSpeed { get; init; }
    public bool IsControllable { get; init; }
    public float? CurrentSpeed { get; private set; }
    public Func<CancellationToken, Task<float>>? RefreshHandler { get; init; }
    public Func<double, CancellationToken, Task> UpdateSpeedHandler { get; init; } = UnsupportedUpdateSpeedHandler;

    public FanDevice(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        CurrentSpeed = await RefreshHandler(cancellationToken).ConfigureAwait(false);
    }

    public Task UpdateSpeed(double speed, CancellationToken cancellationToken = default)
    {
        if (!IsControllable)
            throw new InvalidOperationException("This fan does not support speed updates.");
        if (double.IsNaN(speed) || double.IsInfinity(speed))
            throw new ArgumentOutOfRangeException(nameof(speed), "Speed must be a finite number.");
        if (MinimumSpeed is not null && speed < MinimumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be >= {MinimumSpeed}.");
        if (MaximumSpeed is not null && speed > MaximumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be <= {MaximumSpeed}.");

        if (CurrentSpeed is not null && Math.Abs(speed - CurrentSpeed.Value) < double.Epsilon)
            return Task.CompletedTask;

        return UpdateSpeedHandler(speed, cancellationToken);
    }
}
