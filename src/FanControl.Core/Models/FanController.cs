namespace FanControl.Core.Models;

public sealed record class FanController
{
    private static Func<float, CancellationToken, Task> UnsupportedUpdateSpeedHandler { get; } = (_, _) => throw new InvalidOperationException("This fan controller does not support speed updates.");

    public string Id { get; }
    public string Name { get; init; } = string.Empty;
    public Func<float, CancellationToken, Task> UpdateSpeedHandler { get; init; } = UnsupportedUpdateSpeedHandler;

    public FanController(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    public Task UpdateSpeed(float speed, CancellationToken cancellationToken = default)
    {
        if (float.IsNaN(speed) || float.IsInfinity(speed))
            throw new ArgumentOutOfRangeException(nameof(speed), "Speed must be a finite number.");

        return UpdateSpeedHandler(speed, cancellationToken);
    }
}
