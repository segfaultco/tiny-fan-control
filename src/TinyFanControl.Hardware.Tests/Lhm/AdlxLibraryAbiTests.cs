using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using TinyFanControl.Hardware.Lhm.Adlx;
using TinyFanControl.Hardware.Lhm.Adlx.Native;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>
/// Drives the real unsafe <see cref="AdlxLibrary"/> through ClangSharp-generated C vtables backed by
/// <see cref="UnmanagedCallersOnlyAttribute"/> stubs: checks calling conventions, UTF-8/UTF-16 strings,
/// <see cref="ADLX_IntRange"/>, curve reads/writes, refusal errors, and that every reference is released.
/// </summary>
public sealed unsafe class AdlxLibraryAbiTests : IDisposable
{
    private readonly StubAdlx stub = new();

    public void Dispose() => stub.Dispose();

    [Fact]
    public void OpenAndDrive_ExercisesFullNativeVtableAndReleasesEveryObjectBeforeTerminate()
    {
        using var library = stub.Open(out var why);
        Assert.NotNull(library);
        Assert.Equal(string.Empty, why);
        Assert.Equal(AdlxLibrary.HeaderVersion, stub.NegotiatedVersion);

        var fan = Assert.Single(library.Fans);
        Assert.Equal("AMD Radeon RX 9070 XT", fan.Name);
        Assert.Equal(@"PCI\VEN_1002&DEV_7550\0", fan.PnpString);
        Assert.Equal(new FanSpeedRange(30, 100, 1), fan.SpeedRange);
        Assert.True(fan.HasZeroRpm);
        Assert.True(fan.ZeroRpm);
        Assert.Contains("defaults known", library.Describe());

        var defaults = fan.Defaults;
        Assert.NotNull(defaults);
        Assert.True(defaults.Value.ZeroRpm);
        Assert.Equal(StubAdlx.DefaultCurve, defaults.Value.Curve);

        Span<FanCurvePoint> current = stackalloc FanCurvePoint[5];
        Assert.Equal(5, fan.ReadCurve(current));
        Assert.Equal(StubAdlx.InitialCurve, current.ToArray());

        FanCurvePoint[] updated = [new(30, 55), new(50, 55), new(65, 55), new(80, 55), new(95, 55)];
        fan.ZeroRpm = false;
        fan.WriteCurve(updated);
        Assert.False(fan.ZeroRpm);
        Assert.Equal(updated, stub.CurrentCurve);

        library.Dispose();
        Assert.Equal(ADLX_RESULT.ADLX_OK, stub.TerminateResult);
    }

    [Fact]
    public void Open_WithoutManualFanTuning1_LeavesDefaultsNullAndCleansUp()
    {
        stub.ExposeManualFanTuning1 = false;

        using var library = stub.Open(out _);
        Assert.NotNull(library);
        Assert.Contains("no defaults", library.Describe());

        var fan = Assert.Single(library.Fans);
        Assert.Null(fan.Defaults);

        library.Dispose();
        Assert.Equal(ADLX_RESULT.ADLX_OK, stub.TerminateResult);
    }

    [Fact]
    public void Defaults_OfAFanWithoutZeroRpm_AreItsCurveAlone()
    {
        stub.SupportsZeroRpm = false;
        using var library = stub.Open(out _);

        var fan = Assert.Single(library!.Fans);
        Assert.False(fan.HasZeroRpm);
        Assert.Equal(StubAdlx.DefaultCurve, fan.Defaults!.Value.Curve);
        Assert.False(fan.Defaults!.Value.ZeroRpm);
    }

    [Fact]
    public void WriteCurve_ReportsResetNeededAndInvalidPointWithoutLeakingObjects()
    {
        using var library = stub.Open(out _);
        var fan = Assert.Single(library!.Fans);
        FanCurvePoint[] curve = [new(30, 50), new(50, 50), new(65, 50), new(80, 50), new(95, 50)];

        stub.InvalidPointIndex = 2;
        var invalid = Assert.Throws<InvalidOperationException>(() => fan.WriteCurve(curve));
        Assert.Contains("point 2", invalid.Message);

        stub.InvalidPointIndex = -1;
        stub.SetCurveResult = ADLX_RESULT.ADLX_RESET_NEEDED;
        var reset = Assert.Throws<InvalidOperationException>(() => fan.WriteCurve(curve));
        Assert.Contains("Reset the GPU's tuning in AMD Software", reset.Message);

        library.Dispose();
        Assert.Equal(ADLX_RESULT.ADLX_OK, stub.TerminateResult);
    }

    [Fact]
    public void Open_AcceptsAlreadyInitialized()
    {
        stub.InitializeResult = ADLX_RESULT.ADLX_ALREADY_INITIALIZED;
        using (var library = stub.Open(out _))
        {
            Assert.NotNull(library);
            Assert.Contains("ADLX_ALREADY_INITIALIZED", library.Describe());
        }

        Assert.Equal(ADLX_RESULT.ADLX_OK, stub.TerminateResult);
    }

    [Fact]
    public void Open_CleansUpOnMidOpenFailure()
    {
        stub.GetTuningServicesResult = ADLX_RESULT.ADLX_FAIL;

        Assert.Null(stub.Open(out var why));

        Assert.Contains("ADLX_FAIL", why);
        Assert.Equal(ADLX_RESULT.ADLX_OK, stub.TerminateResult);
    }

    /// <summary>
    /// Allocates real ClangSharp-generated C vtables in unmanaged memory and counts the references
    /// returned to <see cref="AdlxLibrary"/>, failing <c>ADLXTerminate</c> with <c>ADLX_ORPHAN_OBJECTS</c> on leaks.
    /// </summary>
    private sealed class StubAdlx : IDisposable
    {
        private const ulong DriverVersion = (2UL << 48) | (1UL << 32) | 5UL;

        public static readonly FanCurvePoint[] InitialCurve = [new(30, 30), new(50, 40), new(65, 55), new(80, 75), new(95, 100)];
        public static readonly FanCurvePoint[] DefaultCurve = [new(30, 35), new(50, 45), new(65, 60), new(80, 80), new(95, 100)];

        private static StubAdlx? active;

        private readonly List<nint> allocations = [];
        private readonly Dictionary<nint, List<FanCurvePoint>> stateLists = [];
        private readonly Dictionary<nint, (List<FanCurvePoint> List, int Index)> states = [];

        private readonly IADLXSystem* system;
        private readonly IADLXGPUList* gpuList;
        private readonly IADLXGPU* gpu;
        private readonly IADLXGPUTuningServices* tuningServices;
        private readonly IADLXInterface* tuningInterface;
        private readonly IADLXManualFanTuning* fanTuning;
        private readonly IADLXManualFanTuning1* fanTuning1;
        private readonly sbyte* gpuNameUtf8;
        private readonly sbyte* gpuPnpUtf8;
        private readonly IADLXManualFanTuningStateListVtbl* stateListVtbl;
        private readonly IADLXManualFanTuningStateVtbl* stateVtbl;

        public StubAdlx()
        {
            active = this;
            CurrentCurve = [.. InitialCurve];

            gpuNameUtf8 = AllocUtf8("AMD Radeon RX 9070 XT");
            gpuPnpUtf8 = AllocUtf8(@"PCI\VEN_1002&DEV_7550\0");

            var systemVtbl = Alloc<IADLXSystemVtbl>();
            systemVtbl->GetGPUs = &GetGPUs;
            systemVtbl->GetGPUTuningServices = &GetGPUTuningServices;
            system = Alloc<IADLXSystem>();
            system->pVtbl = systemVtbl;

            var gpuListVtbl = Alloc<IADLXGPUListVtbl>();
            gpuListVtbl->Release = &Release;
            gpuListVtbl->Size = &GpuListSize;
            gpuListVtbl->At_GPUList = &GpuListAt;
            gpuList = Alloc<IADLXGPUList>();
            gpuList->pVtbl = gpuListVtbl;

            var gpuVtbl = Alloc<IADLXGPUVtbl>();
            gpuVtbl->Release = &Release;
            gpuVtbl->Name = &GpuName;
            gpuVtbl->PNPString = &GpuPnpString;
            gpu = Alloc<IADLXGPU>();
            gpu->pVtbl = gpuVtbl;

            var tuningVtbl = Alloc<IADLXGPUTuningServicesVtbl>();
            tuningVtbl->Release = &Release;
            tuningVtbl->IsSupportedManualFanTuning = &IsSupportedManualFanTuning;
            tuningVtbl->GetManualFanTuning = &GetManualFanTuning;
            tuningServices = Alloc<IADLXGPUTuningServices>();
            tuningServices->pVtbl = tuningVtbl;

            var ifaceVtbl = Alloc<IADLXInterfaceVtbl>();
            ifaceVtbl->Release = &Release;
            ifaceVtbl->QueryInterface = &QueryInterface;
            tuningInterface = Alloc<IADLXInterface>();
            tuningInterface->pVtbl = ifaceVtbl;

            var fanVtbl = Alloc<IADLXManualFanTuningVtbl>();
            fanVtbl->Release = &Release;
            fanVtbl->GetFanTuningRanges = &GetFanTuningRanges;
            fanVtbl->GetFanTuningStates = &GetFanTuningStates;
            fanVtbl->GetEmptyFanTuningStates = &GetEmptyFanTuningStates;
            fanVtbl->IsValidFanTuningStates = &IsValidFanTuningStates;
            fanVtbl->SetFanTuningStates = &SetFanTuningStates;
            fanVtbl->IsSupportedZeroRPM = &IsSupportedZeroRPM;
            fanVtbl->GetZeroRPMState = &GetZeroRPMState;
            fanVtbl->SetZeroRPMState = &SetZeroRPMState;
            fanTuning = Alloc<IADLXManualFanTuning>();
            fanTuning->pVtbl = fanVtbl;

            var fan1Vtbl = Alloc<IADLXManualFanTuning1Vtbl>();
            fan1Vtbl->Release = &Release;
            fan1Vtbl->GetDefaultFanTuningStates = &GetDefaultFanTuningStates;
            fan1Vtbl->GetDefaultZeroRPMState = &GetDefaultZeroRPMState;
            fanTuning1 = Alloc<IADLXManualFanTuning1>();
            fanTuning1->pVtbl = fan1Vtbl;

            stateListVtbl = Alloc<IADLXManualFanTuningStateListVtbl>();
            stateListVtbl->Release = &Release;
            stateListVtbl->Size = &StateListSize;
            stateListVtbl->At_ManualFanTuningStateList = &StateListAt;

            stateVtbl = Alloc<IADLXManualFanTuningStateVtbl>();
            stateVtbl->Release = &Release;
            stateVtbl->GetFanSpeed = &GetFanSpeed;
            stateVtbl->SetFanSpeed = &SetFanSpeed;
            stateVtbl->GetTemperature = &GetTemperature;
            stateVtbl->SetTemperature = &SetTemperature;
        }

        public ulong NegotiatedVersion { get; private set; }
        public ADLX_RESULT InitializeResult { get; set; } = ADLX_RESULT.ADLX_OK;
        public ADLX_RESULT GetTuningServicesResult { get; set; } = ADLX_RESULT.ADLX_OK;
        public ADLX_RESULT SetCurveResult { get; set; } = ADLX_RESULT.ADLX_OK;
        public ADLX_RESULT TerminateResult { get; private set; } = ADLX_RESULT.ADLX_FAIL;
        public bool ExposeManualFanTuning1 { get; set; } = true;
        public int InvalidPointIndex { get; set; } = -1;
        public bool SupportsZeroRpm { get; set; } = true;
        public bool ZeroRpmState { get; set; } = true;
        public FanCurvePoint[] CurrentCurve { get; private set; }
        public int LiveReferences { get; private set; }

        public AdlxLibrary? Open(out string why) => AdlxLibrary.Start(DriverVersion, &Initialize, &Terminate, out why);

        public void Dispose()
        {
            if (active == this)
                active = null;

            foreach (var ptr in allocations)
                NativeMemory.Free((void*)ptr);
            allocations.Clear();
        }

        private T* Alloc<T>() where T : unmanaged
        {
            var ptr = (T*)NativeMemory.AllocZeroed((nuint)sizeof(T));
            allocations.Add((nint)ptr);
            return ptr;
        }

        private sbyte* AllocUtf8(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value + '\0');
            var ptr = (sbyte*)NativeMemory.Alloc((nuint)bytes.Length);
            bytes.CopyTo(new Span<byte>(ptr, bytes.Length));
            allocations.Add((nint)ptr);
            return ptr;
        }

        private IADLXManualFanTuningStateList* CreateStateList(IEnumerable<FanCurvePoint> points)
        {
            var list = Alloc<IADLXManualFanTuningStateList>();
            list->pVtbl = stateListVtbl;
            stateLists[(nint)list] = [.. points];
            LiveReferences++;
            return list;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static ADLX_RESULT Initialize(ulong version, IADLXSystem** ppSystem)
        {
            active!.NegotiatedVersion = version;
            *ppSystem = active.system;
            return active.InitializeResult;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static ADLX_RESULT Terminate()
        {
            active!.TerminateResult = active.LiveReferences == 0 ? ADLX_RESULT.ADLX_OK : ADLX_RESULT.ADLX_ORPHAN_OBJECTS;
            return active.TerminateResult;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Release(void* self) => --active!.LiveReferences;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetGPUs(IADLXSystem* self, IADLXGPUList** ppGpus)
        {
            active!.LiveReferences++;
            *ppGpus = active.gpuList;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetGPUTuningServices(IADLXSystem* self, IADLXGPUTuningServices** ppTuning)
        {
            if (active!.GetTuningServicesResult != ADLX_RESULT.ADLX_OK)
                return active.GetTuningServicesResult;

            active.LiveReferences++;
            *ppTuning = active.tuningServices;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint GpuListSize(IADLXGPUList* self) => 1;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GpuListAt(IADLXGPUList* self, uint index, IADLXGPU** ppGpu)
        {
            if (index != 0)
                return ADLX_RESULT.ADLX_INVALID_ARGS;

            active!.LiveReferences++;
            *ppGpu = active.gpu;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GpuName(IADLXGPU* self, sbyte** name)
        {
            *name = active!.gpuNameUtf8;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GpuPnpString(IADLXGPU* self, sbyte** pnp)
        {
            *pnp = active!.gpuPnpUtf8;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT IsSupportedManualFanTuning(IADLXGPUTuningServices* self, IADLXGPU* gpu, byte* supported)
        {
            *supported = 1;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetManualFanTuning(IADLXGPUTuningServices* self, IADLXGPU* gpu, IADLXInterface** ppInterface)
        {
            active!.LiveReferences++;
            *ppInterface = active.tuningInterface;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT QueryInterface(IADLXInterface* self, ushort* interfaceId, void** ppInterface)
        {
            var id = Marshal.PtrToStringUni((nint)interfaceId);
            if (id == "IADLXManualFanTuning")
            {
                active!.LiveReferences++;
                *ppInterface = active.fanTuning;
                return ADLX_RESULT.ADLX_OK;
            }

            if (id == "IADLXManualFanTuning1" && active!.ExposeManualFanTuning1)
            {
                active.LiveReferences++;
                *ppInterface = active.fanTuning1;
                return ADLX_RESULT.ADLX_OK;
            }

            *ppInterface = null;
            return ADLX_RESULT.ADLX_UNKNOWN_INTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetFanTuningRanges(IADLXManualFanTuning* self, ADLX_IntRange* speed, ADLX_IntRange* temperature)
        {
            *speed = new ADLX_IntRange { minValue = 30, maxValue = 100, step = 1 };
            *temperature = new ADLX_IntRange { minValue = 20, maxValue = 100, step = 1 };
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetFanTuningStates(IADLXManualFanTuning* self, IADLXManualFanTuningStateList** ppStates)
        {
            *ppStates = active!.CreateStateList(active.CurrentCurve);
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetEmptyFanTuningStates(IADLXManualFanTuning* self, IADLXManualFanTuningStateList** ppStates)
        {
            *ppStates = active!.CreateStateList(Enumerable.Repeat(new FanCurvePoint(0, 0), 5));
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT IsValidFanTuningStates(IADLXManualFanTuning* self, IADLXManualFanTuningStateList* states, int* errorIndex)
        {
            if (active!.InvalidPointIndex >= 0)
            {
                *errorIndex = active.InvalidPointIndex;
                return ADLX_RESULT.ADLX_INVALID_ARGS;
            }

            *errorIndex = -1;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT SetFanTuningStates(IADLXManualFanTuning* self, IADLXManualFanTuningStateList* states)
        {
            if (active!.SetCurveResult != ADLX_RESULT.ADLX_OK)
                return active.SetCurveResult;

            active.CurrentCurve = [.. active.stateLists[(nint)states]];
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT IsSupportedZeroRPM(IADLXManualFanTuning* self, byte* supported)
        {
            *supported = active!.SupportsZeroRpm ? (byte)1 : (byte)0;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetZeroRPMState(IADLXManualFanTuning* self, byte* enabled)
        {
            *enabled = active!.ZeroRpmState ? (byte)1 : (byte)0;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT SetZeroRPMState(IADLXManualFanTuning* self, byte enabled)
        {
            active!.ZeroRpmState = enabled != 0;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetDefaultFanTuningStates(IADLXManualFanTuning1* self, IADLXManualFanTuningStateList** ppStates)
        {
            *ppStates = active!.CreateStateList(DefaultCurve);
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetDefaultZeroRPMState(IADLXManualFanTuning1* self, byte* enabled)
        {
            *enabled = 1;
            return active!.SupportsZeroRpm ? ADLX_RESULT.ADLX_OK : ADLX_RESULT.ADLX_NOT_SUPPORTED;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint StateListSize(IADLXManualFanTuningStateList* self) => (uint)active!.stateLists[(nint)self].Count;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT StateListAt(IADLXManualFanTuningStateList* self, uint index, IADLXManualFanTuningState** ppState)
        {
            var list = active!.stateLists[(nint)self];
            if (index >= (uint)list.Count)
                return ADLX_RESULT.ADLX_INVALID_ARGS;

            var state = active.Alloc<IADLXManualFanTuningState>();
            state->pVtbl = active.stateVtbl;
            active.states[(nint)state] = (list, (int)index);
            active.LiveReferences++;
            *ppState = state;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetFanSpeed(IADLXManualFanTuningState* self, int* speed)
        {
            var (list, index) = active!.states[(nint)self];
            *speed = list[index].Speed;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT SetFanSpeed(IADLXManualFanTuningState* self, int speed)
        {
            var (list, index) = active!.states[(nint)self];
            list[index] = list[index] with { Speed = speed };
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT GetTemperature(IADLXManualFanTuningState* self, int* temperature)
        {
            var (list, index) = active!.states[(nint)self];
            *temperature = list[index].Temperature;
            return ADLX_RESULT.ADLX_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static ADLX_RESULT SetTemperature(IADLXManualFanTuningState* self, int temperature)
        {
            var (list, index) = active!.states[(nint)self];
            list[index] = list[index] with { Temperature = temperature };
            return ADLX_RESULT.ADLX_OK;
        }
    }
}
