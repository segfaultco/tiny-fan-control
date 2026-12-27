using System.Reflection;
using System.Runtime.CompilerServices;
using LibreHardwareMonitor.Hardware;
using TinyFanControl.Hardware.Lhm;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>
/// What LibreHardwareMonitor's internal <c>ISuperIO</c> asks a chip, under LibreHardwareMonitor's own Super I/O class. Nothing
/// here reaches real hardware.
/// </summary>
public class FakeSuperIo : DispatchProxy
{
    private const string Namespace = "LibreHardwareMonitor.Hardware.Motherboard.";

    private string chipName = string.Empty;

    public float?[] Temperatures { get; } = [40f, 35f];

    public float?[] Fans { get; private set; } = [];

    public float?[] Controls { get; private set; } = [];

    /// <summary>Gets the numbers of the outputs that were written, in order.</summary>
    public List<int> WrittenOutputs { get; } = [];

    internal IHardware Hardware { get; private set; } = null!;

    /// <param name="manufacturer">The board's maker and its model decide what its headers are called.</param>
    /// <param name="fans">How many fans, each at 900 RPM.</param>
    /// <param name="controls">How many outputs, each at 50 %.</param>
    public static FakeSuperIo Create(string manufacturer = "Unknown", string model = "Unknown", string chipName = "IT8688E", int fans = 1, int controls = 0)
    {
        var chip = (FakeSuperIo)Create(TypeOf("Lpc.ISuperIO"), typeof(FakeSuperIo));
        chip.chipName = chipName;
        chip.Fans = [.. Enumerable.Repeat<float?>(900f, fans)];
        chip.Controls = [.. Enumerable.Repeat<float?>(50f, controls)];
        chip.Hardware = (IHardware)Activator.CreateInstance(
            TypeOf("SuperIOHardware"),
            RuntimeHelpers.GetUninitializedObject(TypeOf("Motherboard")),
            chip,
            Enum.Parse(TypeOf("Manufacturer"), manufacturer),
            Enum.Parse(TypeOf("Model"), model),
            new LhmSettings(),
            0)!;
        return chip;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == "SetControl")
        {
            WrittenOutputs.Add((int)args![0]!);
        }

        return targetMethod?.Name switch
        {
            "get_Chip" => Enum.Parse(targetMethod.ReturnType, chipName),
            "get_Temperatures" => Temperatures,
            "get_Fans" => Fans,
            "get_Controls" => Controls,
            "get_Voltages" => Array.Empty<float?>(),
            _ => null
        };
    }

    private static Type TypeOf(string name) => typeof(Computer).Assembly.GetType(Namespace + name, throwOnError: true)!;
}
