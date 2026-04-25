namespace FanControl.WinUI3;

public sealed record FanCurveEditorLaunchOptions
{
    public string? PreselectedFanId { get; init; }

    public string? PreselectedSensorId { get; init; }
}
