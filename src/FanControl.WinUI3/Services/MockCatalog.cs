using System.Collections.Generic;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>Sample hardware shown while the daemon is unreachable.</summary>
public static class MockCatalog
{
    public static readonly IReadOnlyList<(string Id, string Name, float Speed)> Fans =
    [
        ("fan-cpu", "CPU Fan", 42f),
        ("fan-front", "Front Intake", 38f),
        ("fan-rear", "Rear Exhaust", 35f),
    ];

    public static readonly IReadOnlyList<(string Id, string Name, float Temperature)> Sensors =
    [
        ("sensor-cpu", "CPU Package", 47f),
        ("sensor-gpu", "GPU Core", 51f),
        ("sensor-mainboard", "Mainboard", 32f),
    ];

    public static readonly IReadOnlyList<CurvePoint> DefaultPoints =
    [
        new(30, 20),
        new(45, 40),
        new(60, 65),
        new(75, 100),
    ];
}
