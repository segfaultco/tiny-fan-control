using System;
using System.Collections.Generic;
using System.Linq;

namespace TinyFanControl.WinUI3.Models;

/// <summary>The kind of computer the app runs on. It decides which places a fan can have.</summary>
public enum MachineKind
{
    Tower,
    SmallFormFactor,
    MiniPc,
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

/// <summary>One fan's place on a machine: where it sits, and which of the slots there it fills, counting from 0.</summary>
public readonly record struct FanPlace(FanPosition Position, int Slot);

/// <summary>What the user told the setup: the machine and where each fan is, by fan id.</summary>
public sealed record MachineProfile(MachineKind Kind, IReadOnlyDictionary<string, FanPlace> Fans)
{
    public FanPlace PlaceOf(string fanId) => Fans.GetValueOrDefault(fanId);

    /// <summary>
    /// "Front 2" for the second of several front fans, "Rear" for a lone one, null when the fan isn't placed.
    /// Only the fans in <paramref name="fanIds"/>, those the service lists, are counted.
    /// </summary>
    public string? PlacementOf(string fanId, IEnumerable<string> fanIds)
    {
        var place = PlaceOf(fanId);
        if (place.Position == FanPosition.None) return null;

        var sharing = fanIds.Select(PlaceOf).Where(other => other.Position == place.Position).ToList();
        var label = Machines.Label(place.Position);
        return sharing.Count > 1 ? $"{label} {sharing.Count(other => other.Slot < place.Slot) + 1}" : label;
    }
}

public static class Machines
{
    public static IReadOnlyList<MachineKind> All { get; } = (MachineKind[])[MachineKind.Tower, MachineKind.SmallFormFactor, MachineKind.MiniPc, MachineKind.Laptop, MachineKind.Handheld];

    public static string Name(MachineKind kind) => kind switch
    {
        MachineKind.SmallFormFactor => "Small form factor",
        MachineKind.MiniPc => "Mini PC",
        MachineKind.Laptop => "Laptop",
        MachineKind.Handheld => "Handheld",
        _ => "Full tower",
    };

    public static string Description(MachineKind kind) => kind switch
    {
        MachineKind.SmallFormFactor => "A compact case, with room for one fan at the front, two on top and one at the bottom.",
        MachineKind.MiniPc => "Like a NUC or Mac mini, with a fan under the lid and sometimes one at the bottom.",
        MachineKind.Laptop => "Built-in fans, usually one each for the processor and graphics.",
        MachineKind.Handheld => "A gaming handheld, with one or two fans behind the screen.",
        _ => "A tall case, with room for three fans each at the front, on top and at the bottom.",
    };

    /// <summary>The places a fan can have on this kind of machine, in the order the setup offers them.</summary>
    public static IReadOnlyList<FanPosition> Positions(MachineKind kind) => kind switch
    {
        MachineKind.Laptop or MachineKind.Handheld => (FanPosition[])[FanPosition.Left, FanPosition.Center, FanPosition.Right],
        MachineKind.MiniPc => (FanPosition[])[FanPosition.Top, FanPosition.Bottom],
        MachineKind.SmallFormFactor => (FanPosition[])
        [
            FanPosition.Front,
            FanPosition.Top,
            FanPosition.Bottom,
            FanPosition.CpuCooler,
            FanPosition.GraphicsCard,
        ],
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

    /// <summary>How many fans a place has room for on this kind of machine, all of which the model can draw.</summary>
    public static int Capacity(MachineKind kind, FanPosition position) => (kind, position) switch
    {
        (_, FanPosition.None) => 0,
        (_, FanPosition.GraphicsCard) => 3,
        (MachineKind.Tower, FanPosition.Front or FanPosition.Top or FanPosition.Bottom) => 3,
        (MachineKind.Tower, FanPosition.Side) => 2,
        (MachineKind.SmallFormFactor, FanPosition.Top) => 2,
        _ => 1,
    };

    /// <summary>
    /// The slot a fan gets that wants <paramref name="wanted"/>: that one, the first free one at the same position if it
    /// is taken, or null when they all are.
    /// </summary>
    public static FanPlace? FreeSlot(MachineKind kind, FanPlace wanted, IEnumerable<FanPlace> taken)
    {
        var free = Enumerable.Range(0, Capacity(kind, wanted.Position))
            .Except(taken.Where(place => place.Position == wanted.Position).Select(place => place.Slot))
            .ToList();
        if (free.Count == 0) return null;
        return free.Contains(wanted.Slot) ? wanted : wanted with { Slot = free[0] };
    }

    /// <summary>Gives each fan in turn a slot of its own, leaving out those there is no room for on this machine.</summary>
    public static Dictionary<string, FanPlace> Settle(MachineKind kind, IEnumerable<(string FanId, FanPlace Wanted)> fans)
    {
        var settled = new Dictionary<string, FanPlace>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fanId, wanted) in fans)
        {
            if (Fits(kind, wanted.Position) && FreeSlot(kind, wanted, settled.Values) is { } place) settled[fanId] = place;
        }

        return settled;
    }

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
        fanIcon == DeviceIconKind.Gpu && Fits(kind, FanPosition.GraphicsCard) ? FanPosition.GraphicsCard : FanPosition.None;

    /// <summary>A short line for the sidebar, e.g. "4 of 6 fans placed".</summary>
    public static string PlacedSummary(int placed, int total) => total switch
    {
        0 => "No fans reported",
        _ when placed == total => total == 1 ? "1 fan placed" : $"All {total} fans placed",
        _ => $"{placed} of {Format.Count(total, "fan")} placed",
    };

    public static bool Fits(MachineKind kind, FanPosition position) =>
        position == FanPosition.None || Positions(kind).Contains(position);

    /// <summary>A saved kind. Setups saved when a desktop could only be a "Workstation" have the tower it was drawn as.</summary>
    public static MachineKind ParseKind(string? value) =>
        Enum.TryParse<MachineKind>(value, true, out var kind) ? kind : MachineKind.Tower;
}
