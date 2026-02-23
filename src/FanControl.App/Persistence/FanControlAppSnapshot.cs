using FanControl.Core.Models;

namespace FanControl.App.Persistence;

public sealed record class FanControlAppSnapshot
{
    public required IReadOnlyCollection<FanCurve> FanCurves { get; init; }
    public required IReadOnlyCollection<(string fanId, string controllerId)> FanControllerMappings { get; init; }
}
