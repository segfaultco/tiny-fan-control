using System;
using System.Collections.Generic;
using System.Linq;

namespace FanControl.WinUI3.Models;

/// <summary>The kind of computer the app runs on. It decides which places a fan can have.</summary>
public enum MachineKind
{
    Workstation,
    Laptop,
    Handheld,
}

/// <summary>Where a fan physically sits. Left and right are as seen by someone facing the machine.</summary>
public enum FanPosition
{
    None,
    Front,
    Top,
    Rear,
    Bottom,
    Side,
    CpuCooler,
    GraphicsCard,
    Left,
    Center,
    Right,
}

/// <summary>What the user told the setup: the machine and where each fan is, by fan id.</summary>
public sealed record MachineProfile(MachineKind Kind, IReadOnlyDictionary<string, FanPosition> Fans)
{
    public FanPosition PositionOf(string fanId) => Fans.GetValueOrDefault(fanId, FanPosition.None);

    /// <summary>
    /// "Front 2" for the second of several front fans, "Rear" for a lone one, null when the fan isn't placed.
    /// Fans are counted in <paramref name="fanOrder"/>, the order the service lists them.
    /// </summary>
    public string? PlacementOf(string fanId, IEnumerable<string> fanOrder)
    {
        var position = PositionOf(fanId);
        if (position == FanPosition.None) return null;

        var sharing = fanOrder.Where(id => PositionOf(id) == position).ToList();
        var label = Machines.Label(position);
        return sharing.Count > 1 ? $"{label} {sharing.IndexOf(fanId) + 1}" : label;
    }
}

public static class Machines
{
    public static IReadOnlyList<MachineKind> All { get; } = (MachineKind[])[MachineKind.Workstation, MachineKind.Laptop, MachineKind.Handheld];

    public static string Name(MachineKind kind) => kind switch
    {
        MachineKind.Laptop => "Laptop",
        MachineKind.Handheld => "Handheld",
        _ => "Workstation",
    };

    public static string Description(MachineKind kind) => kind switch
    {
        MachineKind.Laptop => "Built-in fans, usually one each for the processor and graphics.",
        MachineKind.Handheld => "A gaming handheld, with one or two fans behind the screen.",
        _ => "A desktop case. Place fans on the front, top, rear, bottom or side.",
    };

    /// <summary>The places a fan can have on this kind of machine, in the order the setup offers them.</summary>
    public static IReadOnlyList<FanPosition> Positions(MachineKind kind) => kind switch
    {
        MachineKind.Laptop or MachineKind.Handheld => (FanPosition[])[FanPosition.Left, FanPosition.Center, FanPosition.Right],
        _ => (FanPosition[])
        [
            FanPosition.Front,
            FanPosition.Top,
            FanPosition.Rear,
            FanPosition.Bottom,
            FanPosition.Side,
            FanPosition.CpuCooler,
            FanPosition.GraphicsCard,
        ],
    };

    /// <summary>How many fans the model can draw at a place. Fans past that are kept, just not drawn.</summary>
    public static int Capacity(FanPosition position) => position switch
    {
        FanPosition.Front or FanPosition.Top or FanPosition.GraphicsCard => 3,
        FanPosition.Side or FanPosition.Bottom => 2,
        FanPosition.None => 0,
        _ => 1,
    };

    public static string Label(FanPosition position) => position switch
    {
        FanPosition.Front => "Front",
        FanPosition.Top => "Top",
        FanPosition.Rear => "Rear",
        FanPosition.Bottom => "Bottom",
        FanPosition.Side => "Side panel",
        FanPosition.CpuCooler => "CPU cooler",
        FanPosition.GraphicsCard => "Graphics card",
        FanPosition.Left => "Left",
        FanPosition.Center => "Center",
        FanPosition.Right => "Right",
        _ => "Not placed",
    };

    /// <summary>Where a fan most likely is before the user says: a graphics card's own fans sit on the card.</summary>
    public static FanPosition Guess(MachineKind kind, DeviceIconKind fanIcon) =>
        kind == MachineKind.Workstation && fanIcon == DeviceIconKind.Gpu ? FanPosition.GraphicsCard : FanPosition.None;

    /// <summary>A short line for the sidebar, e.g. "4 of 6 fans placed".</summary>
    public static string PlacedSummary(int placed, int total) => total switch
    {
        0 => "No fans reported",
        _ when placed == total => total == 1 ? "1 fan placed" : $"All {total} fans placed",
        _ => $"{placed} of {Format.Count(total, "fan")} placed",
    };

    public static bool Fits(MachineKind kind, FanPosition position) =>
        position == FanPosition.None || Positions(kind).Contains(position);

    public static MachineKind ParseKind(string? value) =>
        Enum.TryParse<MachineKind>(value, true, out var kind) ? kind : MachineKind.Workstation;
}
