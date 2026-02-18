namespace FanControl.Core.Models;

public sealed record class TemperatureSensor
{
    public string Id { get; }
    public string Name { get; init; } = string.Empty;
    public float? CurrentTemperature { get; private set; }

    public Func<CancellationToken, Task<float>>? RefreshHandler { get; init; }

    public TemperatureSensor(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        CurrentTemperature = await RefreshHandler(cancellationToken).ConfigureAwait(false);
    }
}
