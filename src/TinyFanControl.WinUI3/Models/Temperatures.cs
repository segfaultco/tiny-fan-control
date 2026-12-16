using System;

namespace TinyFanControl.WinUI3.Models;

public enum TemperatureUnit
{
    Celsius,
    Fahrenheit,
}

/// <summary>
/// The unit people read and type temperatures in. Everything else, from the curves to the service, is in °C; only
/// text and number boxes go through here. UI thread only.
/// </summary>
public static class Temperatures
{
    private const double FahrenheitPerCelsius = 1.8;
    private const double FahrenheitAtZeroC = 32;

    /// <summary>Set by the app's settings.</summary>
    public static TemperatureUnit Unit { get; set; }

    public static string Symbol => IsFahrenheit ? "°F" : "°C";

    private static bool IsFahrenheit => Unit == TemperatureUnit.Fahrenheit;

    /// <summary>A temperature as shown.</summary>
    public static double ToShown(double temperatureC) =>
        IsFahrenheit ? (temperatureC * FahrenheitPerCelsius) + FahrenheitAtZeroC : temperatureC;

    /// <summary>A shown temperature in °C.</summary>
    public static double FromShown(double shown) =>
        IsFahrenheit ? (shown - FahrenheitAtZeroC) / FahrenheitPerCelsius : shown;

    /// <summary>A difference between two temperatures as shown.</summary>
    public static double SpanToShown(double spanC) => IsFahrenheit ? spanC * FahrenheitPerCelsius : spanC;

    /// <summary>A shown difference in °C.</summary>
    public static double SpanFromShown(double shown) => IsFahrenheit ? shown / FahrenheitPerCelsius : shown;

    /// <summary>The temperature, in °C, that shows as the nearest whole degree.</summary>
    public static double Snap(double temperatureC) => FromShown(Math.Round(ToShown(temperatureC)));
}
