using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// A running chart of the last 30 s in the curve editor's dot-matrix style: one column of cells a service tick,
/// oldest on the left, lit up to the reading. The newest column is picked out as the chart picks out the current
/// reading. A tick with no reading leaves its column blank, so a missing speed never reads as a stopped fan.
/// </summary>
/// <remarks>Drawn with <see cref="DotMatrixLayers"/>, as <see cref="CurveThumbnail"/> is.</remarks>
public sealed partial class ReadingTrace : UserControl
{
    public const int Columns = CurrentSnapshotMessage.HistoryLength;
    public const int Rows = 4;
    private const double Pitch = 8;
    private const double Cell = 6;

    /// <summary>The column of now lifts its unlit cells as the chart's does, so it stands out above a low reading.</summary>
    private readonly DotMatrixLayers _cells = new(liftNowOff: true);
    private IReadOnlyList<double?>? _levels;

    public ReadingTrace()
    {
        Width = (Columns * Pitch) - (Pitch - Cell);
        Height = (Rows * Pitch) - (Pitch - Cell);
        IsTabStop = false;
        IsHitTestVisible = false;
        Content = _cells.Surface;

        _cells.ApplyBrushes(this);
        ActualThemeChanged += (_, _) => _cells.ApplyBrushes(this);
        Loaded += (_, _) => _cells.ApplyBrushes(this);
    }

    /// <summary>Each reading as a fraction of the height, oldest first; null where none was read. The last is now.</summary>
    /// <remarks>
    /// Kept as a CLR property rather than a <see cref="DependencyProperty"/>: <c>{x:Bind}</c> calls the setter directly,
    /// avoiding WinRT ABI marshaling where CsWinRT cannot provide <c>IReferenceArray&lt;double?&gt;</c> under Native AOT.
    /// </remarks>
    public IReadOnlyList<double?>? Levels
    {
        get => _levels;
        set
        {
            if (ReferenceEquals(_levels, value)) return;
            _levels = value;
            Draw();
        }
    }

    /// <summary>The rows a level lights: any reading above nothing lights one, so a slow fan isn't drawn stopped.</summary>
    internal static int LitRows(double level) => level <= 0 ? 0 : Math.Clamp((int)Math.Round(level * Rows), 1, Rows);

    private void Draw()
    {
        // The newest reading goes in the last column; a shorter history leaves the oldest columns blank.
        var levels = Levels ?? [];
        var first = Math.Max(0, levels.Count - Columns);
        var offset = Columns - (levels.Count - first);

        for (var i = first; i < levels.Count; i++)
        {
            if (levels[i] is { } level)
            {
                _cells.AddColumn((offset + i - first) * Pitch, Rows, LitRows(level), isNow: i == levels.Count - 1, Pitch, Cell);
            }
        }

        _cells.Commit();
    }

    /// <summary>A picture to screen readers, named by its lane: a Path has nothing to say on its own.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new TracePeer(this);

    private sealed partial class TracePeer(ReadingTrace owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(ReadingTrace);

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;
    }
}
