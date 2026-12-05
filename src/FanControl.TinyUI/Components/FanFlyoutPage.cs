using FanControl.TinyUI.Services;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;
using static Microsoft.UI.Reactor.Core.Theme;

namespace FanControl.TinyUI.Components;

class FanFlyoutPage : Component
{
    private const int PollIntervalMs = 5000;

    public override Element Render()
    {
        var (state, setState) = UseState(FanControlService.Instance.State);
        var (expandedFanId, setExpandedFanId) = UseState<string?>(null);

        UseEffect(() =>
        {
            void OnChanged() => setState(FanControlService.Instance.State);
            FanControlService.Instance.Changed += OnChanged;
            return () => FanControlService.Instance.Changed -= OnChanged;
        });

        UseEffect(() => { _ = FanControlService.Instance.RefreshAsync(); });

        UseEffect(() =>
        {
            var cts = new CancellationTokenSource();
            _ = PollAsync(cts.Token);
            return () => cts.Cancel();
        });

        UseEffect(() => () => TrayFlyoutLifecycle.NotifyHidden());

        var service = FanControlService.Instance;
        var refresh = new Action(() => _ = service.RefreshAsync());

        return (Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
            Header(state).Grid(row: 0, column: 0),
            Body(state, expandedFanId, setExpandedFanId).Grid(row: 1, column: 0),
            StatusFooter(state, refresh).Grid(row: 2, column: 0)
        ) with
        { RowSpacing = 20 }).Padding(20);
    }

    private static Element Body(ControlState state, string? expandedFanId, Action<string?> setExpandedFanId)
    {
        var content = state.Fans.Count == 0
            ? EmptyState(state)
            : VStack(8, state.Fans
                .Select(fan => FanCard(fan, state, expandedFanId, setExpandedFanId).WithKey(fan.Id))
                .ToArray<Element?>());

        return (ScrollViewer(content) with
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
        });
    }

    private static Element Header(ControlState state) =>
        Grid(columns: [GridSize.Auto, GridSize.Auto, GridSize.Star()], rows: [GridSize.Auto],
            Icon(FontIcon("\uF4AA", fontSize: 16)).VAlign(VerticalAlignment.Center).Grid(row: 0, column: 0),
            BodyStrong("Fan Control").VAlign(VerticalAlignment.Center).Grid(row: 0, column: 1),
            Caption(StatusLine(state))
                .Foreground(Theme.SecondaryText)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .MaxWidth(260)
                .HAlign(HorizontalAlignment.Right)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 2)
        ) with
        { ColumnSpacing = 8 };

    private static Element StatusFooter(ControlState state, Action refresh) =>
        Grid(columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto, GridSize.Auto], rows: [GridSize.Auto],
            Border(Empty()).Size(8, 8).CornerRadius(4).Background(StatusColor(state.Source))
                .VAlign(VerticalAlignment.Center).Grid(row: 0, column: 0),
            Caption(state.Detail ?? "Waiting for status…")
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .MaxWidth(260)
                .Foreground(Theme.SecondaryText)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 1),
            Button(Icon(FontIcon("\uE72C", fontSize: 12)), refresh)
                .SubtleButton()
                .AutomationName("Refresh status")
                .ToolTip("Refresh")
                .Grid(row: 0, column: 2),
            Button(Icon(FontIcon("\uE7E8", fontSize: 12)), () => ReactorApp.Exit())
                .SubtleButton()
                .AutomationName("Exit")
                .ToolTip("Exit")
                .Grid(row: 0, column: 3)
        ) with
        { ColumnSpacing = 8 };

    private static Element EmptyState(ControlState state) =>
        state.Source == DataSourceKind.Checking
            ? HStack(8, ProgressRing().Size(24, 24), Caption("Connecting to the daemon…").VAlign(VerticalAlignment.Center))
                .HAlign(HorizontalAlignment.Center)
                .Padding(16)
            : Caption("No fans reported yet.")
                .HAlign(HorizontalAlignment.Center)
                .Padding(16);

    private static Element FanCard(
        FanInfo fan,
        ControlState state,
        string? expandedFanId,
        Action<string?> setExpandedFanId)
    {
        var isExpanded = expandedFanId == fan.Id;

        return Expander(
            fan.Name,
            CurveEditor(fan, state),
            isExpanded,
            expanded => setExpandedFanId(expanded ? fan.Id : null)
        )
        .HeaderTemplate(FanCardHeader(fan))
        .CornerRadius(8)
        .HAlign(HorizontalAlignment.Stretch)
        .WithKey(fan.Id);
    }

    private static Element FanCardHeader(FanInfo fan) =>
        Grid(columns: [GridSize.Star(), GridSize.Auto], rows: [GridSize.Auto],
            BodyStrong(fan.Name)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 0),
            Border(Caption(SpeedLabel(fan)))
                .Background(Theme.SubtleFill)
                .CornerRadius(4)
                .Padding(6, 2, 6, 2)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 1)
        ) with
        { ColumnSpacing = 8 };

    private static Element CurveEditor(FanInfo fan, ControlState state)
    {
        var service = FanControlService.Instance;
        var curve = fan.Curve;
        var sensorNames = state.Sensors.Select(s => s.Name).ToArray();
        var sensorIndex = FindSensorIndex(state.Sensors, curve.SensorId);

        return VStack(8,
            Grid(columns: [GridSize.Px(56), GridSize.Star()], rows: [GridSize.Auto],
                Caption("Sensor").Foreground(Theme.SecondaryText)
                    .VAlign(VerticalAlignment.Center).Grid(row: 0, column: 0),
                ComboBox(sensorNames,
                        sensorIndex < 0 ? Optional<int>.Unset : Optional<int>.Of(sensorIndex),
                        index =>
                        {
                            if (index >= 0 && index < state.Sensors.Count)
                                service.SetCurveSensor(fan.Id, state.Sensors[index].Id);
                        })
                    .Grid(row: 0, column: 1)
            ) with
            { ColumnSpacing = 8 },
            When(!fan.Attached, () => Caption("Not attached yet — pick a sensor, shape the curve, then Apply.")
                .Foreground(Theme.SystemCaution)
                .TextWrapping()),
            PointHeaderRow(),
            VStack(4, curve.Points
                .Select((point, index) => PointRow(fan, index, point).WithKey(index.ToString()))
                .ToArray<Element?>()),
            EditorButtons(fan)
        );
    }

    private static Element PointHeaderRow() =>
        Grid(columns: [GridSize.Px(44), GridSize.Star(), GridSize.Px(44), GridSize.Star(), GridSize.Px(30)], rows: [GridSize.Auto],
            Empty().Grid(row: 0, column: 0),
            Caption("Temp (°C)").Foreground(Theme.SecondaryText)
                .TextTrimming(TextTrimming.CharacterEllipsis).Grid(row: 0, column: 1),
            Empty().Grid(row: 0, column: 2),
            Caption("Fan (%)").Foreground(Theme.SecondaryText)
                .TextTrimming(TextTrimming.CharacterEllipsis).Grid(row: 0, column: 3),
            Empty().Grid(row: 0, column: 4)
        ) with
        { ColumnSpacing = 8 };

    private static Element PointRow(FanInfo fan, int index, CurvePoint point)
    {
        var service = FanControlService.Instance;
        var (minTemperature, maxTemperature) = TemperatureBounds(fan.Curve.Points, index);

        return Grid(
            columns: [GridSize.Px(44), GridSize.Star(), GridSize.Px(44), GridSize.Star(), GridSize.Px(30)],
            rows: [GridSize.Auto],
            Caption($"{point.TemperatureC:F0}°")
                .Foreground(Theme.SecondaryText)
                .TextAlignment(TextAlignment.Right)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 0),
            Slider(point.TemperatureC, minTemperature, maxTemperature,
                    v => service.SetCurvePoint(fan.Id, index, v, point.Percentage))
                .StepFrequency(1)
                .AutomationName($"Curve point {index + 1} temperature")
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 1),
            Caption($"{point.Percentage}%")
                .Foreground(Theme.SecondaryText)
                .TextAlignment(TextAlignment.Right)
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 2),
            Slider(point.Percentage, 0, 100,
                    v => service.SetCurvePoint(fan.Id, index, point.TemperatureC, (int)Math.Round(v)))
                .StepFrequency(1)
                .AutomationName($"Curve point {index + 1} speed")
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 3),
            Button(Icon(FontIcon("\uE74D", fontSize: 12)), () => service.RemoveCurvePoint(fan.Id, index))
                .SubtleButton()
                .Padding(2)
                .ToolTip("Remove point")
                .AutomationName($"Remove curve point {index + 1}")
                .VAlign(VerticalAlignment.Center)
                .Grid(row: 0, column: 4)
        ) with
        { ColumnSpacing = 8 };
    }

    private static Element EditorButtons(FanInfo fan)
    {
        var service = FanControlService.Instance;
        var columns = fan.Attached
            ? new[] { GridSize.Star(), GridSize.Auto, GridSize.Auto }
            : new[] { GridSize.Star(), GridSize.Auto };

        return Grid(columns, [GridSize.Auto],
            Button(HStack(4, Icon(FontIcon("\uE710", fontSize: 12)), TextBlock("Add point")),
                    () => service.AddCurvePoint(fan.Id))
                .SubtleButton()
                .AutomationName("Add curve point")
                .HAlign(HorizontalAlignment.Left)
                .Grid(row: 0, column: 0),
            Button("Apply", () => _ = service.ApplyCurveAsync(fan.Id))
                .AccentButton()
                .Grid(row: 0, column: 1),
            When(fan.Attached, () => Button("Detach", () => _ = service.DetachCurveAsync(fan.Id))
                .SubtleButton()
                .Grid(row: 0, column: 2))
        ) with
        { ColumnSpacing = 8 };
    }

    private static string StatusLine(ControlState state) => state.Source switch
    {
        DataSourceKind.Checking => "Connecting…",
        DataSourceKind.Daemon => "Daemon online",
        _ => "Daemon offline — sample data",
    };

    private static ThemeRef StatusColor(DataSourceKind source) => source switch
    {
        DataSourceKind.Daemon => SystemSuccess,
        DataSourceKind.Mock => SystemCaution,
        _ => SystemNeutral,
    };

    private static string SpeedLabel(FanInfo fan)
    {
        var speed = fan.CurrentSpeed ?? fan.Curve.LastAppliedPercentage;
        return speed is { } value ? $"{value:F0}%" : "—";
    }

    private static int FindSensorIndex(IReadOnlyList<SensorInfo> sensors, string sensorId)
    {
        for (var i = 0; i < sensors.Count; i++)
        {
            if (string.Equals(sensors[i].Id, sensorId, StringComparison.Ordinal)) return i;
        }
        return -1;
    }

    private static (double Min, double Max) TemperatureBounds(IReadOnlyList<CurvePoint> points, int index)
    {
        var min = index > 0 ? points[index - 1].TemperatureC + 1 : 0;
        var max = index < points.Count - 1 ? points[index + 1].TemperatureC - 1 : 100;
        return (Math.Min(min, max), Math.Max(min, max));
    }

    private static async Task PollAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await FanControlService.Instance.RefreshAsync(cancellationToken);
                await Task.Delay(PollIntervalMs, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
