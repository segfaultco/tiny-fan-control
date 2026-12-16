namespace TinyFanControl.WinUI3.Models;

/// <summary>Display strings for readings; a missing reading shows as an em dash.</summary>
public static class Format
{
    public static string Rpm(float? rpm) => rpm is { } value ? $"{value:N0} RPM" : "—";

    /// <summary>A reading in the user's unit: "52 °C", "126 °F".</summary>
    public static string Temperature(double? temperatureC) =>
        temperatureC is { } value ? $"{Temperatures.ToShown(value):0} {Temperatures.Symbol}" : "—";

    /// <summary>Degrees to the tenth where that matters, in the user's unit but without it: "47.5", "48".</summary>
    public static string Degrees(double temperatureC) => $"{Temperatures.ToShown(temperatureC):0.#}";

    /// <summary><see cref="Degrees"/> with the unit.</summary>
    public static string PreciseTemperature(double temperatureC) => $"{Degrees(temperatureC)} {Temperatures.Symbol}";

    public static string Percent(double? percentage) => percentage is { } value ? $"{value:0}%" : "—";

    /// <summary>A count with its noun: "1 fan", "3 fans".</summary>
    public static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
