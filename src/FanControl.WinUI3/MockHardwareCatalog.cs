using System.Collections.Generic;

namespace FanControl.WinUI3;

public sealed record MockHardwareDevice(string Id, string Name, string Summary);

public static class MockHardwareCatalog
{
    public static IReadOnlyList<MockHardwareDevice> Fans { get; } =
    [
        new("fan-cpu", "CPU Fan", "42%"),
        new("fan-front", "Front Intake", "38%"),
        new("fan-rear", "Rear Exhaust", "35%")
    ];

    public static IReadOnlyList<MockHardwareDevice> Sensors { get; } =
    [
        new("sensor-cpu", "CPU Package", "47 C"),
        new("sensor-gpu", "GPU Core", "51 C"),
        new("sensor-mainboard", "Mainboard", "32 C")
    ];
}
