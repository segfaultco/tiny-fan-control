namespace FanControl.Core.Models;

public sealed record class FanDevice
{
    public string Id { get; }
    public string Name { get; init; } = string.Empty;
    public double? MinimumSpeed { get; init; }
    public double? MaximumSpeed { get; init; }
    public FanController? FanController { get; init; }
    public bool IsControllable => FanController is not null;
    public float? CurrentSpeed { get; private set; }
    public Func<CancellationToken, Task<float>>? RefreshHandler { get; init; }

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

    public Task UpdateSpeed(float speed, CancellationToken cancellationToken = default)
    {
        if (FanController is null)
            throw new InvalidOperationException("This fan does not support speed updates.");
        if (float.IsNaN(speed) || float.IsInfinity(speed))
            throw new ArgumentOutOfRangeException(nameof(speed), "Speed must be a finite number.");
        if (MinimumSpeed is not null && speed < MinimumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be >= {MinimumSpeed}.");
        if (MaximumSpeed is not null && speed > MaximumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be <= {MaximumSpeed}.");

        if (CurrentSpeed is not null && MathF.Abs(speed - CurrentSpeed.Value) < float.Epsilon)
            return Task.CompletedTask;

        return FanController.UpdateSpeed(speed, cancellationToken);
    }
}
