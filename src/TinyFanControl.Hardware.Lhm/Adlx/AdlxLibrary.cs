using System.Runtime.InteropServices;
using System.Text;

namespace TinyFanControl.Hardware.Lhm.Adlx;

/// <summary>
/// AMD's ADLX, through <c>amdadlx64.dll</c>, which AMD's driver installs in System32. Only the calls the fans need.
/// </summary>
/// <remarks>
/// ADLX's objects are C structs whose first field points to a table of functions. The tables' layouts, and the indexes
/// below, come from the C headers of AMD's ADLX SDK (MIT licence): <c>.issue/hw/amd-adlx.md</c>. Every argument is
/// blittable, so the calls need no marshalling under Native AOT.
/// </remarks>
internal sealed unsafe class AdlxLibrary : IAdlx
{
    private const string LibraryName = "amdadlx64.dll";

    /// <summary>The version of the SDK headers the tables were taken from: 2.0.0.125.</summary>
    private const ulong HeaderVersion = (2UL << 48) | (0UL << 32) | (0UL << 16) | 125UL;

    // Every interface but IADLXSystem starts with IADLXInterface: Acquire, Release, QueryInterface.
    private const int Release = 1;
    private const int QueryInterface = 2;

    // IADLXSystem
    private const int SystemGetGpus = 1;
    private const int SystemGetGpuTuningServices = 7;

    // IADLXList, which every list extends, and IADLXGPUList
    private const int ListSize = 3;
    private const int GpuListAt = 11;

    // IADLXGPU
    private const int GpuName = 7;
    private const int GpuPnpString = 9;

    // IADLXGPUTuningServices
    private const int TuningIsSupportedManualFanTuning = 10;
    private const int TuningGetManualFanTuning = 16;

    private readonly delegate* unmanaged<int> terminate;
    private readonly List<RadeonFan> fans = [];
    private readonly string description;
    private bool disposed;

    private AdlxLibrary(delegate* unmanaged<int> terminate, void* system, ulong version, int started)
    {
        this.terminate = terminate;

        var text = new StringBuilder($"ADLX {version >> 48}.{(version >> 32) & 0xFFFF}.{(version >> 16) & 0xFFFF}.{version & 0xFFFF}, started: {NameOf(started)}\n");
        void* gpus = null;
        void* tuning = null;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Method(system, SystemGetGpus))(system, &gpus), "the list of GPUs");
            Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Method(system, SystemGetGpuTuningServices))(system, &tuning), "GPU tuning");

            var count = ((delegate* unmanaged[Stdcall]<void*, uint>)Method(gpus, ListSize))(gpus);
            for (uint i = 0; i < count; i++)
            {
                void* gpu = null;
                try
                {
                    Check(((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Method(gpus, GpuListAt))(gpus, i, &gpu), "a GPU");
                    var name = StringOf(gpu, GpuName);
                    var pnpString = StringOf(gpu, GpuPnpString);

                    byte supported = 0;
                    var result = ((delegate* unmanaged[Stdcall]<void*, void*, byte*, int>)Method(tuning, TuningIsSupportedManualFanTuning))(tuning, gpu, &supported);
                    if (result != Ok || supported == 0)
                    {
                        text.Append($"{name} ({pnpString}): no manual fan tuning ({(result == Ok ? "not supported" : NameOf(result))}).\n");
                        continue;
                    }

                    var fan = OpenFan(tuning, gpu, name, pnpString);
                    fans.Add(fan);
                    text.Append($"{name} ({pnpString}): manual fan tuning, {fan.Describe()}.\n");
                }
                finally
                {
                    ReleaseOf(gpu);
                }
            }
        }
        catch
        {
            ReleaseOf(gpus);
            ReleaseOf(tuning);
            gpus = tuning = null;
            foreach (var fan in fans)
                fan.Close();

            terminate();
            throw;
        }
        finally
        {
            ReleaseOf(gpus);
            ReleaseOf(tuning);
        }

        description = text.ToString();
    }

    public IReadOnlyList<IRadeonFan> Fans => fans;

    /// <summary>Opens ADLX, or tells why it can't be.</summary>
    /// <returns>ADLX, or <see langword="null"/> when the driver has none; <paramref name="why"/> then says why.</returns>
    /// <remarks>
    /// Once ADLX was asked to start, its library stays loaded until the process ends, whatever it answered: ADLX may
    /// have started threads of its own in it, and on a tester's RX 9070 XT, unloading it after an answer taken for a
    /// failure left the GPU's ADL broken for LibreHardwareMonitor, and the service crashed in it when it stopped.
    /// </remarks>
    public static AdlxLibrary? TryOpen(out string why)
    {
        // From System32 only: the service runs as SYSTEM, and a library found anywhere else could be anyone's.
        if (!NativeLibrary.TryLoad(LibraryName, typeof(AdlxLibrary).Assembly, DllImportSearchPath.System32, out var library))
        {
            why = $"{LibraryName} isn't installed: the GPU's driver is not AMD's, or older than ADLX.";
            return null;
        }

        if (!NativeLibrary.TryGetExport(library, "ADLXQueryFullVersion", out var queryVersion) ||
            !NativeLibrary.TryGetExport(library, "ADLXInitialize", out var initialize) ||
            !NativeLibrary.TryGetExport(library, "ADLXTerminate", out var terminate))
        {
            NativeLibrary.Free(library);
            why = $"{LibraryName} lacks the functions ADLX starts with.";
            return null;
        }

        ulong version = 0;
        var result = ((delegate* unmanaged<ulong*, int>)queryVersion)(&version);
        if (result != Ok)
        {
            NativeLibrary.Free(library);
            why = $"ADLX didn't give its version: {NameOf(result)}.";
            return null;
        }

        // The tables only ever grow, so the driver's version or the headers', whichever is older, is what both know.
        void* system = null;
        result = ((delegate* unmanaged<ulong, void**, int>)initialize)(Math.Min(version, HeaderVersion), &system);
        if (!Succeeded(result) || system is null)
        {
            why = $"ADLX didn't start: {NameOf(result)}.";
            return null;
        }

        // A refusal while listing the GPUs leaves their fans to LibreHardwareMonitor rather than fail its sensors too.
        try
        {
            why = string.Empty;
            return new AdlxLibrary((delegate* unmanaged<int>)terminate, system, version, result);
        }
        catch (InvalidOperationException refused)
        {
            why = refused.Message;
            return null;
        }
    }

    public string Describe() => description;

    /// <remarks>ADLX ends only once every object it gave was released: the fans' first. Its library stays loaded.</remarks>
    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        foreach (var fan in fans)
            fan.Close();

        terminate();
    }

    /// <summary>ADLX_SUCCEEDED: an ADLX that was already started, or a feature already on, is no failure.</summary>
    private static bool Succeeded(int result) => result is Ok or AlreadyEnabled or AlreadyInitialized;

    private const int AlreadyEnabled = 1;
    private const int AlreadyInitialized = 2;

    private static RadeonFan OpenFan(void* tuning, void* gpu, string name, string pnpString)
    {
        void* found = null;
        Check(((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Method(tuning, TuningGetManualFanTuning))(tuning, gpu, &found), "the fan's tuning");
        try
        {
            var fanTuning = Query(found, "IADLXManualFanTuning");
            if (fanTuning is null)
                throw new InvalidOperationException("ADLX's fan tuning is not IADLXManualFanTuning.");

            return new RadeonFan(fanTuning, Query(found, "IADLXManualFanTuning1"), name, pnpString);
        }
        finally
        {
            ReleaseOf(found);
        }
    }

    /// <summary>Asks <paramref name="instance"/> for another of its interfaces, or <see langword="null"/> when it has none.</summary>
    private static void* Query(void* instance, string interfaceId)
    {
        void* result = null;
        fixed (char* id = interfaceId)
        {
            return ((delegate* unmanaged[Stdcall]<void*, char*, void**, int>)Method(instance, QueryInterface))(instance, id, &result) == Ok ? result : null;
        }
    }

    private static string StringOf(void* instance, int method)
    {
        byte* value = null;
        Check(((delegate* unmanaged[Stdcall]<void*, byte**, int>)Method(instance, method))(instance, &value), "a GPU's details");
        return Marshal.PtrToStringUTF8((nint)value) ?? string.Empty;
    }

    internal static void* Method(void* instance, int index) => (*(void***)instance)[index];

    internal static void ReleaseOf(void* instance)
    {
        if (instance is not null)
            ((delegate* unmanaged[Stdcall]<void*, int>)Method(instance, Release))(instance);
    }

    internal const int Ok = 0;

    internal static void Check(int result, string what)
    {
        if (result == Ok)
            return;

        throw new InvalidOperationException(result == ResetNeeded
            ? $"ADLX refused {what}: AMD Software's automatic GPU tuning is on. Reset the GPU's tuning in AMD Software (Performance, Tuning) for TinyFanControl to drive its fan."
            : $"ADLX refused {what}: {NameOf(result)}.");
    }

    private const int ResetNeeded = 18;

    /// <summary>The name of an ADLX_RESULT, as ADLXDefines.h has it.</summary>
    internal static string NameOf(int result) => result switch
    {
        0 => "ADLX_OK",
        1 => "ADLX_ALREADY_ENABLED",
        2 => "ADLX_ALREADY_INITIALIZED",
        3 => "ADLX_FAIL",
        4 => "ADLX_INVALID_ARGS",
        5 => "ADLX_BAD_VER",
        6 => "ADLX_UNKNOWN_INTERFACE",
        7 => "ADLX_TERMINATED",
        8 => "ADLX_ADL_INIT_ERROR",
        9 => "ADLX_NOT_FOUND",
        10 => "ADLX_INVALID_OBJECT",
        11 => "ADLX_ORPHAN_OBJECTS",
        12 => "ADLX_NOT_SUPPORTED",
        13 => "ADLX_PENDING_OPERATION",
        14 => "ADLX_GPU_INACTIVE",
        15 => "ADLX_GPU_IN_USE",
        16 => "ADLX_TIMEOUT_OPERATION",
        17 => "ADLX_NOT_ACTIVE",
        ResetNeeded => "ADLX_RESET_NEEDED",
        _ => $"ADLX_RESULT {result}",
    };

    /// <summary>A GPU's IADLXManualFanTuning, and its IADLXManualFanTuning1 when the driver has it.</summary>
    private sealed class RadeonFan : IRadeonFan
    {
        // IADLXManualFanTuning; IADLXManualFanTuning1 extends it.
        private const int GetFanTuningRanges = 3;
        private const int GetFanTuningStates = 4;
        private const int GetEmptyFanTuningStates = 5;
        private const int IsValidFanTuningStates = 6;
        private const int SetFanTuningStates = 7;
        private const int IsSupportedZeroRpm = 8;
        private const int GetZeroRpmState = 9;
        private const int SetZeroRpmState = 10;
        private const int GetDefaultFanTuningStates = 23;
        private const int GetDefaultZeroRpmState = 27;

        // IADLXManualFanTuningStateList, after IADLXList
        private const int StateListAt = 11;

        // IADLXManualFanTuningState
        private const int GetFanSpeed = 3;
        private const int SetFanSpeed = 4;
        private const int GetTemperature = 5;
        private const int SetTemperature = 6;

        private void* fanTuning;
        private void* fanTuning1;

        public RadeonFan(void* fanTuning, void* fanTuning1, string name, string pnpString)
        {
            this.fanTuning = fanTuning;
            this.fanTuning1 = fanTuning1;
            Name = name;
            PnpString = pnpString;

            Range speed;
            Range temperature;
            Check(((delegate* unmanaged[Stdcall]<void*, Range*, Range*, int>)Method(fanTuning, GetFanTuningRanges))(fanTuning, &speed, &temperature), "the fan's ranges");
            SpeedRange = new(speed.Min, speed.Max, speed.Step);

            byte supported = 0;
            HasZeroRpm = ((delegate* unmanaged[Stdcall]<void*, byte*, int>)Method(fanTuning, IsSupportedZeroRpm))(fanTuning, &supported) == Ok && supported != 0;
        }

        public string PnpString { get; }

        public string Name { get; }

        public FanSpeedRange SpeedRange { get; }

        public bool HasZeroRpm { get; }

        public bool ZeroRpm
        {
            get
            {
                byte on = 0;
                Check(((delegate* unmanaged[Stdcall]<void*, byte*, int>)Method(fanTuning, GetZeroRpmState))(fanTuning, &on), "reading zero RPM");
                return on != 0;
            }
            set => Check(((delegate* unmanaged[Stdcall]<void*, byte, int>)Method(fanTuning, SetZeroRpmState))(fanTuning, value ? (byte)1 : (byte)0), "setting zero RPM");
        }

        public (FanCurvePoint[] Curve, bool ZeroRpm)? Defaults
        {
            get
            {
                if (fanTuning1 is null)
                    return null;

                void* list = null;
                Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Method(fanTuning1, GetDefaultFanTuningStates))(fanTuning1, &list), "the fan's default curve");
                try
                {
                    var curve = new FanCurvePoint[SizeOf(list)];
                    Read(list, curve);
                    byte on = 0;
                    Check(((delegate* unmanaged[Stdcall]<void*, byte*, int>)Method(fanTuning1, GetDefaultZeroRpmState))(fanTuning1, &on), "the default zero RPM");
                    return (curve, on != 0);
                }
                finally
                {
                    ReleaseOf(list);
                }
            }
        }

        public int ReadCurve(Span<FanCurvePoint> curve)
        {
            void* list = null;
            Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Method(fanTuning, GetFanTuningStates))(fanTuning, &list), "reading the fan's curve");
            try
            {
                var count = SizeOf(list);
                if (count > curve.Length)
                    throw new InvalidOperationException($"The fan's curve has {count} points, more than the {curve.Length} expected.");

                Read(list, curve[..count]);
                return count;
            }
            finally
            {
                ReleaseOf(list);
            }
        }

        /// <remarks>The driver fills in a list of its own, empty, of the right length; the one to set is written into it.</remarks>
        public void WriteCurve(ReadOnlySpan<FanCurvePoint> curve)
        {
            void* list = null;
            Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Method(fanTuning, GetEmptyFanTuningStates))(fanTuning, &list), "a new fan curve");
            try
            {
                var count = SizeOf(list);
                if (count != curve.Length)
                    throw new InvalidOperationException($"The fan's curve takes {count} points, not {curve.Length}.");

                for (var i = 0; i < count; i++)
                {
                    var state = At(list, i);
                    try
                    {
                        Check(((delegate* unmanaged[Stdcall]<void*, int, int>)Method(state, SetTemperature))(state, curve[i].Temperature), "a curve point's temperature");
                        Check(((delegate* unmanaged[Stdcall]<void*, int, int>)Method(state, SetFanSpeed))(state, curve[i].Speed), "a curve point's speed");
                    }
                    finally
                    {
                        ReleaseOf(state);
                    }
                }

                var invalidAt = -1;
                var result = ((delegate* unmanaged[Stdcall]<void*, void*, int*, int>)Method(fanTuning, IsValidFanTuningStates))(fanTuning, list, &invalidAt);
                if (result != Ok)
                    throw new InvalidOperationException($"ADLX refused the fan curve at point {invalidAt}: {NameOf(result)}.");

                Check(((delegate* unmanaged[Stdcall]<void*, void*, int>)Method(fanTuning, SetFanTuningStates))(fanTuning, list), "the fan curve");
            }
            finally
            {
                ReleaseOf(list);
            }
        }

        public string Describe() =>
            $"speed {SpeedRange.Min}–{SpeedRange.Max} % in steps of {SpeedRange.Step}, " +
            (HasZeroRpm ? "zero RPM" : "no zero RPM") + ", " +
            (fanTuning1 is null ? "no defaults" : "defaults known");

        public void Close()
        {
            ReleaseOf(fanTuning1);
            ReleaseOf(fanTuning);
            fanTuning1 = fanTuning = null;
        }

        private static int SizeOf(void* list) => (int)((delegate* unmanaged[Stdcall]<void*, uint>)Method(list, ListSize))(list);

        private static void* At(void* list, int index)
        {
            void* state = null;
            Check(((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Method(list, StateListAt))(list, (uint)index, &state), "a curve point");
            return state;
        }

        private static void Read(void* list, Span<FanCurvePoint> curve)
        {
            for (var i = 0; i < curve.Length; i++)
            {
                var state = At(list, i);
                try
                {
                    int speed;
                    int temperature;
                    Check(((delegate* unmanaged[Stdcall]<void*, int*, int>)Method(state, GetFanSpeed))(state, &speed), "a curve point's speed");
                    Check(((delegate* unmanaged[Stdcall]<void*, int*, int>)Method(state, GetTemperature))(state, &temperature), "a curve point's temperature");
                    curve[i] = new(temperature, speed);
                }
                finally
                {
                    ReleaseOf(state);
                }
            }
        }

        /// <summary>ADLX_IntRange.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Range
        {
            public int Min;
            public int Max;
            public int Step;
        }
    }
}
