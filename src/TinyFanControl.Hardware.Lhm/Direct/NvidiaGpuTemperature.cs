using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>
/// An NVIDIA GPU's core temperature through NVML, NVIDIA's documented library for it, which LibreHardwareMonitor has loaded
/// already. LibreHardwareMonitor's update asks the driver for everything the GPU can tell.
/// </summary>
internal sealed partial class NvidiaGpuTemperature : IDirectReader
{
    private const int Success = 0;
    private const int CoreSensor = 0; // NVML_TEMPERATURE_GPU

    private readonly nint device;
    private readonly DirectReading core;

    private NvidiaGpuTemperature(nint device, ISensor sensor)
    {
        this.device = device;
        core = new DirectReading(sensor);
        Readings = [core];
    }

    public DirectReading[] Readings { get; }

    /// <summary>
    /// Opens the machine's only NVIDIA GPU. With several, nothing here tells which of them a LibreHardwareMonitor sensor is
    /// on.
    /// </summary>
    public static NvidiaGpuTemperature? TryOpen(IEnumerable<ISensor> sensors)
    {
        if (sensors.FirstOrDefault(sensor => sensor is { SensorType: SensorType.Temperature, Name: "GPU Core" }) is not { } sensor)
            return null;

        try
        {
            if (Initialize() != Success)
                return null;

            if (GetDeviceCount(out var count) == Success && count == 1 && GetDevice(0, out var device) == Success)
                return new NvidiaGpuTemperature(device, sensor);

            _ = Shutdown();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // An old driver keeps its NVML elsewhere, or lacks these functions.
        }

        return null;
    }

    public void Read()
    {
        if (core.IsDue)
            core.Value = GetTemperature(device, CoreSensor, out var temperature) == Success ? temperature : null;
    }

    /// <summary>NVML counts who uses it, so LibreHardwareMonitor's use goes on.</summary>
    public void Dispose() => _ = Shutdown();

    [LibraryImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int Initialize();

    [LibraryImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int Shutdown();

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetDeviceCount(out uint count);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetDevice(uint index, out nint device);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetTemperature(nint device, int sensor, out uint temperature);
}
