using System.Runtime.InteropServices;

namespace TinyFanControl.Hardware.Lenovo;

/// <summary>
/// Minimal, Native AOT-safe WMI client over Windows' raw COM interfaces (<c>IWbemLocator</c>, <c>IWbemServices</c>,
/// <c>IEnumWbemClassObject</c>, <c>IWbemClassObject</c>). Avoids <c>System.Management</c>, whose built-in COM interop
/// fails under Native AOT and trimming.
/// </summary>
internal sealed unsafe partial class WmiConnection : IDisposable
{
    private const uint ClsctxInprocServer = 1;
    private const uint RpcCAuthnWinnt = 10;
    private const uint RpcCAuthzNone = 0;
    private const uint RpcCAuthnLevelCall = 3;
    private const uint RpcCImpLevelImpersonate = 3;
    private const uint EoacNone = 0;

    private const int WbemFlagReturnImmediately = 0x10;
    private const int WbemFlagForwardOnly = 0x20;
    private const int WbemInfinite = -1;

    private static readonly Guid ClsidWbemLocator = new("4590f811-1d3a-11d0-891f-00aa004b2e24");
    private static readonly Guid IidIWbemLocator = new("dc12a687-737f-11cf-884d-00aa004b2e24");

    private nint services;
    private nint mtaCookie;

    private WmiConnection(nint services, nint mtaCookie)
    {
        this.services = services;
        this.mtaCookie = mtaCookie;
    }

    /// <summary>Connects to a WMI namespace (e.g. <c>root\WMI</c>), or returns <see langword="null"/> on failure.</summary>
    public static WmiConnection? TryConnect(string wmiNamespace)
    {
        if (CoIncrementMTAUsage(out var cookie) < 0)
            return null;

        nint locator = 0;
        nint services = 0;
        try
        {
            var clsid = ClsidWbemLocator;
            var iid = IidIWbemLocator;
            if (CoCreateInstance(ref clsid, 0, ClsctxInprocServer, ref iid, out locator) < 0 || locator == 0)
                return null;

            var nsBstr = Marshal.StringToBSTR(wmiNamespace);
            try
            {
                // IWbemLocator::ConnectServer is vtable slot 3.
                var connectServer = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, int, nint, nint, out nint, int>)VtableSlot(locator, 3);
                if (connectServer(locator, nsBstr, 0, 0, 0, 0, 0, 0, out services) < 0 || services == 0)
                    return null;
            }
            finally
            {
                Marshal.FreeBSTR(nsBstr);
            }

            if (SetProxyBlanket(services) < 0)
                return null;

            var connection = new WmiConnection(services, cookie);
            services = 0;
            cookie = 0;
            return connection;
        }
        finally
        {
            Release(ref locator);
            Release(ref services);
            if (cookie != 0)
                _ = CoDecrementMTAUsage(cookie);
        }
    }

    /// <summary>Gets the first instance of <paramref name="className"/>, or <see langword="null"/> if absent.</summary>
    public WmiObject? TryFindFirst(string className)
    {
        ObjectDisposedException.ThrowIf(services == 0, this);

        nint enumerator = 0;
        nint instance = 0;
        var classBstr = Marshal.StringToBSTR(className);
        try
        {
            // IWbemServices::CreateInstanceEnum is vtable slot 18.
            var createEnum = (delegate* unmanaged[Stdcall]<nint, nint, int, nint, out nint, int>)VtableSlot(services, 18);
            var hr = createEnum(services, classBstr, WbemFlagForwardOnly | WbemFlagReturnImmediately, 0, out enumerator);
            if (hr < 0 || enumerator == 0)
                return null;

            _ = SetProxyBlanket(enumerator);

            // IEnumWbemClassObject::Next is vtable slot 4.
            var next = (delegate* unmanaged[Stdcall]<nint, int, uint, out nint, out uint, int>)VtableSlot(enumerator, 4);
            hr = next(enumerator, WbemInfinite, 1, out instance, out var returned);
            if (hr < 0 || returned == 0 || instance == 0)
                return null;

            var relPath = GetStringProperty(instance, "__RELPATH");
            return string.IsNullOrEmpty(relPath) ? null : new WmiObject(this, className, relPath);
        }
        finally
        {
            Marshal.FreeBSTR(classBstr);
            Release(ref instance);
            Release(ref enumerator);
        }
    }

    /// <summary>Gets the definition of <paramref name="className"/>, which the caller releases.</summary>
    internal nint GetClass(string className)
    {
        ObjectDisposedException.ThrowIf(services == 0, this);

        var classBstr = Marshal.StringToBSTR(className);
        try
        {
            // IWbemServices::GetObject is vtable slot 6.
            var getObject = (delegate* unmanaged[Stdcall]<nint, nint, int, nint, out nint, nint, int>)VtableSlot(services, 6);
            ThrowIfFailed(getObject(services, classBstr, 0, 0, out var definition, 0));
            return definition;
        }
        finally
        {
            Marshal.FreeBSTR(classBstr);
        }
    }

    /// <summary>Invokes a WMI method on <paramref name="objectPath"/>.</summary>
    internal WmiParameters? ExecMethod(string objectPath, string methodName, WmiParameters? input)
    {
        ObjectDisposedException.ThrowIf(services == 0, this);

        var pathBstr = Marshal.StringToBSTR(objectPath);
        var methodBstr = Marshal.StringToBSTR(methodName);
        try
        {
            // IWbemServices::ExecMethod is vtable slot 24.
            var execMethod = (delegate* unmanaged[Stdcall]<nint, nint, nint, int, nint, nint, out nint, nint, int>)VtableSlot(services, 24);
            var hr = execMethod(services, pathBstr, methodBstr, 0, 0, input?.Pointer ?? 0, out var outParams, 0);
            ThrowIfFailed(hr);
            return outParams != 0 ? new WmiParameters(outParams) : null;
        }
        finally
        {
            Marshal.FreeBSTR(methodBstr);
            Marshal.FreeBSTR(pathBstr);
        }
    }

    public void Dispose()
    {
        Release(ref services);
        if (mtaCookie != 0)
        {
            _ = CoDecrementMTAUsage(mtaCookie);
            mtaCookie = 0;
        }
    }

    internal static nint VtableSlot(nint comPtr, int index) => (*((nint**)comPtr))[index];

    internal static void Release(ref nint comPtr)
    {
        var ptr = Interlocked.Exchange(ref comPtr, 0);
        if (ptr != 0)
            _ = Marshal.Release(ptr);
    }

    internal static void ThrowIfFailed(int hr)
    {
        if (hr < 0)
            throw new COMException($"WMI call failed with HRESULT 0x{hr:X8}.", hr);
    }

    /// <summary>Reads a property of a WMI object into <paramref name="value"/>, which the caller clears.</summary>
    internal static int Get(nint wbemObject, string name, out Variant value)
    {
        value = default;

        // IWbemClassObject::Get is vtable slot 4.
        var get = (delegate* unmanaged[Stdcall]<nint, char*, int, out Variant, nint, nint, int>)VtableSlot(wbemObject, 4);
        fixed (char* namePtr = name)
        {
            return get(wbemObject, namePtr, 0, out value, 0, 0);
        }
    }

    private static string? GetStringProperty(nint wbemObject, string name)
    {
        var hr = Get(wbemObject, name, out var value);
        try
        {
            return hr >= 0 && value.vt == Variant.VtBstr && value.ptr1 != 0 ? Marshal.PtrToStringBSTR(value.ptr1) : null;
        }
        finally
        {
            _ = VariantClear(ref value);
        }
    }

    private static int SetProxyBlanket(nint proxy) =>
        CoSetProxyBlanket(proxy, RpcCAuthnWinnt, RpcCAuthzNone, 0, RpcCAuthnLevelCall, RpcCImpLevelImpersonate, 0, EoacNone);

    [LibraryImport("ole32.dll")]
    private static partial int CoIncrementMTAUsage(out nint cookie);

    [LibraryImport("ole32.dll")]
    private static partial int CoDecrementMTAUsage(nint cookie);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);

    [LibraryImport("ole32.dll")]
    private static partial int CoSetProxyBlanket(
        nint pProxy,
        uint dwAuthnSvc,
        uint dwAuthzSvc,
        nint pServerPrincName,
        uint dwAuthnLevel,
        uint dwImpLevel,
        nint pAuthInfo,
        uint dwCapabilities);

    [LibraryImport("oleaut32.dll")]
    internal static partial int VariantClear(ref Variant pvarg);

    [LibraryImport("oleaut32.dll")]
    internal static partial nint SafeArrayCreateVector(ushort vt, int lLbound, uint cElements);

    [LibraryImport("oleaut32.dll")]
    internal static partial int SafeArrayGetLBound(nint psa, uint nDim, out int plLbound);

    [LibraryImport("oleaut32.dll")]
    internal static partial int SafeArrayGetUBound(nint psa, uint nDim, out int plUbound);

    [LibraryImport("oleaut32.dll")]
    internal static partial int SafeArrayAccessData(nint psa, out void* ppvData);

    [LibraryImport("oleaut32.dll")]
    internal static partial int SafeArrayUnaccessData(nint psa);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Variant
    {
        public const ushort VtI4 = 3;
        public const ushort VtBstr = 8;
        public const ushort VtUi1 = 17;
        public const ushort VtArray = 0x2000;

        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public nint ptr1;
        public nint ptr2;
    }
}

/// <summary>A WMI instance, whose class is only read once a method needs input parameters.</summary>
internal sealed unsafe class WmiObject(WmiConnection connection, string className, string relPath) : IDisposable
{
    private nint definition;

    /// <summary>Spawns a fresh parameter instance for <paramref name="methodName"/>, which has to take arguments.</summary>
    public WmiParameters CreateMethodParameters(string methodName)
    {
        if (definition == 0)
            definition = connection.GetClass(className);

        nint inSignature = 0;
        try
        {
            // IWbemClassObject::GetMethod is vtable slot 19.
            var getMethod = (delegate* unmanaged[Stdcall]<nint, char*, int, out nint, nint, int>)WmiConnection.VtableSlot(definition, 19);
            fixed (char* namePtr = methodName)
            {
                WmiConnection.ThrowIfFailed(getMethod(definition, namePtr, 0, out inSignature, 0));
            }

            if (inSignature == 0)
                throw new COMException($"{className}.{methodName} has no input signature.");

            // IWbemClassObject::SpawnInstance is vtable slot 15.
            var spawn = (delegate* unmanaged[Stdcall]<nint, int, out nint, int>)WmiConnection.VtableSlot(inSignature, 15);
            WmiConnection.ThrowIfFailed(spawn(inSignature, 0, out var inInstance));
            return new WmiParameters(inInstance);
        }
        finally
        {
            WmiConnection.Release(ref inSignature);
        }
    }

    public WmiParameters? Invoke(string methodName, WmiParameters? input) =>
        connection.ExecMethod(relPath, methodName, input);

    public void Dispose() => WmiConnection.Release(ref definition);
}

/// <summary>An <c>IWbemClassObject</c> holding method input or output parameters.</summary>
internal sealed unsafe class WmiParameters(nint pointer) : IDisposable
{
    private nint pointer = pointer;

    internal nint Pointer => pointer;

    public void SetUInt32(string name, uint value)
    {
        // WMI Automation maps CIM_UINT32 to VT_I4 (signed 32-bit bits) in IWbemClassObject::Put.
        var variant = new WmiConnection.Variant
        {
            vt = WmiConnection.Variant.VtI4,
            ptr1 = unchecked((int)value),
        };
        Put(name, ref variant);
    }

    public void SetByte(string name, byte value)
    {
        var variant = new WmiConnection.Variant
        {
            vt = WmiConnection.Variant.VtUi1,
            ptr1 = value,
        };
        Put(name, ref variant);
    }

    public void SetByteArray(string name, byte[] value)
    {
        var psa = WmiConnection.SafeArrayCreateVector(WmiConnection.Variant.VtUi1, 0, (uint)value.Length);
        if (psa == 0)
            throw new OutOfMemoryException("Failed to allocate WMI SAFEARRAY.");

        var variant = new WmiConnection.Variant
        {
            vt = WmiConnection.Variant.VtArray | WmiConnection.Variant.VtUi1,
            ptr1 = psa,
        };
        try
        {
            WmiConnection.ThrowIfFailed(WmiConnection.SafeArrayAccessData(psa, out var data));
            try
            {
                value.AsSpan().CopyTo(new Span<byte>(data, value.Length));
            }
            finally
            {
                _ = WmiConnection.SafeArrayUnaccessData(psa);
            }

            Put(name, ref variant);
        }
        finally
        {
            _ = WmiConnection.VariantClear(ref variant);
        }
    }

    public uint GetUInt32(string name)
    {
        var variant = Get(name, WmiConnection.Variant.VtI4);
        return unchecked((uint)variant.ptr1);
    }

    public uint[] GetUInt32Array(string name)
    {
        var variant = Get(name, WmiConnection.Variant.VtArray | WmiConnection.Variant.VtI4);
        try
        {
            var psa = variant.ptr1;
            WmiConnection.ThrowIfFailed(WmiConnection.SafeArrayGetLBound(psa, 1, out var lower));
            WmiConnection.ThrowIfFailed(WmiConnection.SafeArrayGetUBound(psa, 1, out var upper));
            WmiConnection.ThrowIfFailed(WmiConnection.SafeArrayAccessData(psa, out var data));
            try
            {
                return new ReadOnlySpan<uint>(data, upper - lower + 1).ToArray();
            }
            finally
            {
                _ = WmiConnection.SafeArrayUnaccessData(psa);
            }
        }
        finally
        {
            _ = WmiConnection.VariantClear(ref variant);
        }
    }

    public void Dispose() => WmiConnection.Release(ref pointer);

    private void Put(string name, ref WmiConnection.Variant variant)
    {
        ObjectDisposedException.ThrowIf(pointer == 0, this);

        // IWbemClassObject::Put is vtable slot 5.
        var put = (delegate* unmanaged[Stdcall]<nint, char*, int, ref WmiConnection.Variant, int, int>)WmiConnection.VtableSlot(pointer, 5);
        fixed (char* namePtr = name)
        {
            WmiConnection.ThrowIfFailed(put(pointer, namePtr, 0, ref variant, 0));
        }
    }

    /// <summary>Reads a property that has to be of <paramref name="type"/>: WMI hands a CIM_UINT32 over as VT_I4, as it takes one.</summary>
    private WmiConnection.Variant Get(string name, int type)
    {
        ObjectDisposedException.ThrowIf(pointer == 0, this);

        WmiConnection.ThrowIfFailed(WmiConnection.Get(pointer, name, out var variant));
        if (variant.vt == type)
            return variant;

        var actual = variant.vt;
        _ = WmiConnection.VariantClear(ref variant);
        throw new COMException($"WMI property '{name}' has VARIANT type 0x{actual:X}, not 0x{type:X}.");
    }
}
