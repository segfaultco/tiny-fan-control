using TinyFanControl.Hardware.Lhm.Adlx;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>A Radeon GPU's fan as ADLX tunes it: a five-point curve, and zero RPM, on.</summary>
internal sealed class FakeRadeonFan(string pnpString) : IRadeonFan
{
    public static readonly FanCurvePoint[] UserCurve = [new(40, 20), new(55, 30), new(70, 45), new(85, 70), new(95, 100)];
    public static readonly FanCurvePoint[] DefaultCurve = [new(45, 15), new(60, 25), new(75, 40), new(90, 60), new(100, 100)];

    public string PnpString => pnpString;

    public string Name => "AMD Radeon RX 9070 XT";

    public FanSpeedRange SpeedRange { get; set; } = new(15, 100, 1);

    public bool HasZeroRpm => true;

    public bool ZeroRpm
    {
        get => zeroRpm;
        set
        {
            zeroRpm = value;
            Writes++;
        }
    }

    private bool zeroRpm = true;

    public FanCurvePoint[] Curve { get; set; } = [.. UserCurve];

    /// <summary>Gets how many times a curve or zero RPM was written.</summary>
    public int Writes { get; private set; }

    public (FanCurvePoint[] Curve, bool ZeroRpm)? Defaults { get; set; } = ([.. DefaultCurve], true);

    public int ReadCurve(Span<FanCurvePoint> curve)
    {
        Curve.CopyTo(curve);
        return Curve.Length;
    }

    public void WriteCurve(ReadOnlySpan<FanCurvePoint> curve)
    {
        if (curve.Length != Curve.Length)
            throw new InvalidOperationException("The curve takes five points.");

        Curve = curve.ToArray();
        Writes++;
    }
}

internal sealed class FakeAdlx(params IRadeonFan[] fans) : IAdlx
{
    public IReadOnlyList<IRadeonFan> Fans => fans;

    public bool Disposed { get; private set; }

    public string Describe() => "ADLX 1.4\n";

    public void Dispose() => Disposed = true;
}
