namespace FanControl.App.Abstractions;

/// <summary>Whether the app drives a fan, or leaves it to its firmware.</summary>
public enum FanMode : byte
{
    /// <summary>The fan follows the curve that lists it; a fan in no curve stays with its firmware.</summary>
    Curve = 0,

    /// <summary>The fan stays with its firmware, even when a curve lists it.</summary>
    Auto = 1,
}
