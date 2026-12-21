using Microsoft.Extensions.Logging;

namespace TinyFanControl.Hardware.Lhm.Adlx;

/// <summary>Drives a Radeon fan at a duty, through a curve as flat as the duty, and hands it back as it was.</summary>
/// <remarks>
/// <para>
/// ADLX takes no duty, only a curve of a few points: a curve whose points all have the duty's speed runs the fan at it
/// whatever the temperature. The points keep the temperatures the curve had. Zero RPM, which stops the fan below a
/// temperature whatever the curve says, is turned off while the fan is driven.
/// </para>
/// <para>
/// Handing back writes the curve and zero RPM found when the fan was taken. A run that crashed left its flat curve,
/// which is then all there is to find: the fan gets the curve and zero RPM it came with instead, when the driver tells
/// them.
/// </para>
/// </remarks>
internal sealed class RadeonFanDriver
{
    /// <summary>More points than any Radeon curve has: RDNA 3 and 4 have five.</summary>
    private const int MaxPoints = 16;

    private readonly IRadeonFan fan;
    private readonly RadeonFans owner;

    // Reused, so reading the curve back allocates nothing.
    private readonly FanCurvePoint[] read = new FanCurvePoint[MaxPoints];
    private FanCurvePoint[] found = [];
    private FanCurvePoint[] flat = [];
    private bool foundZeroRpm;
    private int speed;

    public RadeonFanDriver(IRadeonFan fan, RadeonFans owner, bool owed)
    {
        this.fan = fan;
        this.owner = owner;
        IsOwed = owed;
    }

    public bool IsDriven { get; private set; }

    /// <summary>Gets a value indicating whether a run that crashed may have left the fan driven.</summary>
    public bool IsOwed { get; private set; }

    /// <summary>Gets the speed the curve read at the last <see cref="ReadBack"/> runs, or <see langword="null"/>.</summary>
    public float? ReadSpeed { get; private set; }

    public FanSpeedRange SpeedRange => fan.SpeedRange;

    public void SetDuty(float percent)
    {
        if (!IsDriven)
            Take();

        speed = (int)MathF.Round(percent);
        for (var i = 0; i < flat.Length; i++)
            flat[i] = flat[i] with { Speed = speed };

        fan.WriteCurve(flat);
    }

    public void Release()
    {
        if (IsDriven)
        {
            Restore(found, foundZeroRpm);
        }
        else if (IsOwed)
        {
            if (fan.Defaults is var (curve, zeroRpm))
                Restore(curve, zeroRpm);
            else
                owner.Logger.LogWarning("{Gpu}'s driver doesn't tell the fan curve it came with, so the one a run that crashed left stays. Reset the GPU's tuning in AMD Software to take it back.", fan.Name);
        }

        IsDriven = IsOwed = false;
        ReadSpeed = null;
        owner.Settle();
    }

    /// <summary>
    /// Reads the curve, for the speed it runs: the curve's one speed while it is flat, or else the one furthest from the
    /// duty written, so that a curve someone else wrote reads as a duty lost.
    /// </summary>
    public void ReadBack()
    {
        ReadSpeed = null;
        if (!IsDriven)
            return;

        var count = fan.ReadCurve(read);
        var furthest = speed;
        for (var i = 0; i < count; i++)
        {
            if (Math.Abs(read[i].Speed - speed) > Math.Abs(furthest - speed))
                furthest = read[i].Speed;
        }

        ReadSpeed = furthest;
    }

    public void Forget() => ReadSpeed = null;

    private void Take()
    {
        owner.DrivenMark.Set();
        var defaults = IsOwed ? fan.Defaults : null;
        if (defaults is var (curve, zeroRpm))
        {
            found = curve;
            foundZeroRpm = zeroRpm;
        }
        else
        {
            found = read[..fan.ReadCurve(read)];
            foundZeroRpm = fan.HasZeroRpm && fan.ZeroRpm;
        }

        flat = [.. found];
        if (fan.HasZeroRpm && fan.ZeroRpm)
            fan.ZeroRpm = false;

        IsDriven = true;
        IsOwed = false;
    }

    private void Restore(FanCurvePoint[] curve, bool zeroRpm)
    {
        fan.WriteCurve(curve);
        if (fan.HasZeroRpm && fan.ZeroRpm != zeroRpm)
            fan.ZeroRpm = zeroRpm;
    }
}
