namespace TinyFanControl.Hardware.Lhm.Adlx;

/// <summary>A point of a Radeon fan curve: from this temperature, in °C, the fan runs this speed, in percent.</summary>
internal readonly record struct FanCurvePoint(int Temperature, int Speed);

/// <summary>The speeds a Radeon fan curve takes, in percent.</summary>
internal readonly record struct FanSpeedRange(int Min, int Max, int Step);

/// <summary>
/// A Radeon GPU whose fan its driver lets an app tune, through the manual fan tuning of AMD's ADLX: a curve of a few
/// points, and zero RPM. Protocol: <c>.issue/hw/amd-adlx.md</c>.
/// </summary>
/// <remarks>Each member asks the driver. Any of them throws when the driver refuses.</remarks>
internal interface IRadeonFan
{
    /// <summary>Gets the GPU's Plug and Play id, which LibreHardwareMonitor gives too: <c>PCI\VEN_1002&amp;DEV_…</c>.</summary>
    string PnpString { get; }

    string Name { get; }

    FanSpeedRange SpeedRange { get; }

    /// <summary>Gets a value indicating whether the GPU stops its fan while it is cool, when zero RPM is on.</summary>
    bool HasZeroRpm { get; }

    bool ZeroRpm { get; set; }

    /// <summary>Reads the curve the fan follows now into <paramref name="curve"/>, without allocating.</summary>
    /// <returns>How many points it has.</returns>
    int ReadCurve(Span<FanCurvePoint> curve);

    /// <summary>Makes the fan follow <paramref name="curve"/>, which has as many points as the one it follows.</summary>
    void WriteCurve(ReadOnlySpan<FanCurvePoint> curve);

    /// <summary>Gets the curve and zero RPM the GPU came with, or <see langword="null"/> when its driver doesn't tell.</summary>
    (FanCurvePoint[] Curve, bool ZeroRpm)? Defaults { get; }
}

/// <summary>AMD's ADLX, open: the Radeon GPUs whose fan it can tune.</summary>
internal interface IAdlx : IDisposable
{
    IReadOnlyList<IRadeonFan> Fans { get; }

    /// <summary>Gets what ADLX said of each GPU, for someone to diagnose a problem with.</summary>
    string Describe();
}
