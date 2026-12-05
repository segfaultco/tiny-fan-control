namespace FanControl.WinUI3.Models;

/// <summary>Display strings for readings; a missing reading shows as an em dash.</summary>
public static class Format
{
    public static string Rpm(float? rpm) => rpm is { } value ? $"{value:N0} RPM" : "—";

    public static string Temperature(float? temperatureC) => temperatureC is { } value ? $"{value:0} °C" : "—";

    public static string Percent(double? percentage) => percentage is { } value ? $"{value:0}%" : "—";
}
