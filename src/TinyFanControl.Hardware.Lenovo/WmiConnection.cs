using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.System.Wmi;

namespace TinyFanControl.Hardware.Lenovo;

/// <summary>
/// Minimal, Native AOT-safe WMI client over CsWin32-generated COM bindings (<c>IWbemLocator</c>, <c>IWbemServices</c>,
/// <c>IEnumWbemClassObject</c>, <c>IWbemClassObject</c>). Avoids <c>System.Management</c>, whose built-in COM interop
/// fails under Native AOT and trimming.
/// </summary>
internal sealed unsafe class WmiConnection : IDisposable
{
    private IWbemServices* services;
    private CO_MTA_USAGE_COOKIE mtaCookie;

    private WmiConnection(IWbemServices* services, CO_MTA_USAGE_COOKIE mtaCookie)
    {
        this.services = services;
        this.mtaCookie = mtaCookie;
    }

    /// <summary>Connects to a WMI namespace (e.g. <c>root\WMI</c>), or returns <see langword="null"/> on failure.</summary>
    public static WmiConnection? TryConnect(string wmiNamespace)
    {
        CO_MTA_USAGE_COOKIE cookie = default;
        if (PInvoke.CoIncrementMTAUsage(&cookie).Failed)
            return null;

        IWbemLocator* locator = null;
        IWbemServices* services = null;
        try
        {
            var clsid = WbemLocator.Clsid;
            var iid = IWbemLocator.IID_Guid;
            void* locatorPtr = null;
            if (PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, &locatorPtr).Failed || locatorPtr is null)
                return null;

            locator = (IWbemLocator*)locatorPtr;

            var nsBstr = AllocBstr(wmiNamespace);
            try
            {
                if (locator->ConnectServer(nsBstr, default, default, default, 0, default, null, &services).Failed || services is null)
                    return null;
            }
            finally
            {
                PInvoke.SysFreeString(nsBstr);
            }

            if (SetProxyBlanket((IUnknown*)services).Failed)
                return null;

            var connection = new WmiConnection(services, cookie);
            services = null;
            cookie = default;
            return connection;
        }
        finally
        {
            Release(ref locator);
            Release(ref services);
            if (cookie != default)
                _ = PInvoke.CoDecrementMTAUsage(cookie);
        }
    }

    /// <summary>Gets the first instance of <paramref name="className"/>, or <see langword="null"/> if absent.</summary>
    public WmiObject? TryFindFirst(string className)
    {
        ObjectDisposedException.ThrowIf(services is null, this);

        IEnumWbemClassObject* enumerator = null;
        IWbemClassObject* instance = null;
        var classBstr = AllocBstr(className);
        try
        {
            var flags = WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_FORWARD_ONLY | WBEM_GENERIC_FLAG_TYPE.WBEM_FLAG_RETURN_IMMEDIATELY;
            if (services->CreateInstanceEnum(classBstr, flags, null, &enumerator).Failed || enumerator is null)
                return null;

            _ = SetProxyBlanket((IUnknown*)enumerator);

            uint returned = 0;
            if (enumerator->Next(PInvoke.WBEM_INFINITE, 1, &instance, &returned).Failed || returned == 0 || instance is null)
                return null;

            var relPath = GetStringProperty(instance, "__RELPATH");
            return string.IsNullOrEmpty(relPath) ? null : new WmiObject(this, className, relPath);
        }
        finally
        {
            PInvoke.SysFreeString(classBstr);
            Release(ref instance);
            Release(ref enumerator);
        }
    }

    /// <summary>Gets the definition of <paramref name="className"/>, which the caller releases.</summary>
    internal IWbemClassObject* GetClass(string className)
    {
        ObjectDisposedException.ThrowIf(services is null, this);

        var classBstr = AllocBstr(className);
        try
        {
            IWbemClassObject* definition = null;
            ThrowIfFailed(services->GetObject(classBstr, 0, null, &definition, null));
            return definition;
        }
        finally
        {
            PInvoke.SysFreeString(classBstr);
        }
    }

    /// <summary>Invokes a WMI method on <paramref name="objectPath"/>.</summary>
    internal WmiParameters? ExecMethod(string objectPath, string methodName, WmiParameters? input)
    {
        ObjectDisposedException.ThrowIf(services is null, this);

        var pathBstr = AllocBstr(objectPath);
        var methodBstr = AllocBstr(methodName);
        try
        {
            IWbemClassObject* outParams = null;
            ThrowIfFailed(services->ExecMethod(pathBstr, methodBstr, 0, null, input is null ? null : input.Pointer, &outParams, null));
            return outParams is not null ? new WmiParameters(outParams) : null;
        }
        finally
        {
            PInvoke.SysFreeString(methodBstr);
            PInvoke.SysFreeString(pathBstr);
        }
    }

    public void Dispose()
    {
        Release(ref services);
        if (mtaCookie != default)
        {
            _ = PInvoke.CoDecrementMTAUsage(mtaCookie);
            mtaCookie = default;
        }
    }

    internal static void Release<T>(ref T* comPtr) where T : unmanaged
    {
        var pointer = comPtr;
        comPtr = null;
        if (pointer is not null)
            ((IUnknown*)pointer)->Release();
    }

    internal static void ThrowIfFailed(HRESULT hr)
    {
        if (hr.Failed)
            throw new COMException($"WMI call failed with HRESULT 0x{(int)hr:X8}.", hr);
    }

    private static BSTR AllocBstr(string value) => (BSTR)Marshal.StringToBSTR(value);

    private static string? GetStringProperty(IWbemClassObject* wbemObject, string name)
    {
        VARIANT value = default;
        var hr = wbemObject->Get(name, 0, ref value);
        try
        {
            return hr.Succeeded && value.vt == VARENUM.VT_BSTR ? value.bstrVal.ToString() : null;
        }
        finally
        {
            _ = PInvoke.VariantClear(&value);
        }
    }

    private static HRESULT SetProxyBlanket(IUnknown* proxy) => PInvoke.CoSetProxyBlanket(
        proxy,
        PInvoke.RPC_C_AUTHN_WINNT,
        PInvoke.RPC_C_AUTHZ_NONE,
        default,
        RPC_C_AUTHN_LEVEL.RPC_C_AUTHN_LEVEL_CALL,
        RPC_C_IMP_LEVEL.RPC_C_IMP_LEVEL_IMPERSONATE,
        null,
        EOLE_AUTHENTICATION_CAPABILITIES.EOAC_NONE);
}

/// <summary>A WMI instance, whose class is only read once a method needs input parameters.</summary>
internal sealed unsafe class WmiObject(WmiConnection connection, string className, string relPath) : IDisposable
{
    private IWbemClassObject* definition;

    /// <summary>Spawns a fresh parameter instance for <paramref name="methodName"/>, which has to take arguments.</summary>
    public WmiParameters CreateMethodParameters(string methodName)
    {
        if (definition is null)
            definition = connection.GetClass(className);

        IWbemClassObject* inSignature = null;
        try
        {
            WmiConnection.ThrowIfFailed(definition->GetMethod(methodName, 0, &inSignature, null));
            if (inSignature is null)
                throw new COMException($"{className}.{methodName} has no input signature.");

            IWbemClassObject* inInstance = null;
            WmiConnection.ThrowIfFailed(inSignature->SpawnInstance(0, &inInstance));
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
internal sealed unsafe class WmiParameters(IWbemClassObject* pointer) : IDisposable
{
    private IWbemClassObject* pointer = pointer;

    internal IWbemClassObject* Pointer => pointer;

    public void SetUInt32(string name, uint value)
    {
        // WMI Automation maps CIM_UINT32 to VT_I4 (signed 32-bit bits) in IWbemClassObject::Put.
        VARIANT variant = default;
        variant.vt = VARENUM.VT_I4;
        variant.lVal = unchecked((int)value);
        Put(name, in variant);
    }

    public void SetByte(string name, byte value)
    {
        VARIANT variant = default;
        variant.vt = VARENUM.VT_UI1;
        variant.bVal = value;
        Put(name, in variant);
    }

    public void SetByteArray(string name, byte[] value)
    {
        var psa = PInvoke.SafeArrayCreateVector(VARENUM.VT_UI1, 0, (uint)value.Length);
        if (psa is null)
            throw new OutOfMemoryException("Failed to allocate WMI SAFEARRAY.");

        VARIANT variant = default;
        variant.vt = VARENUM.VT_ARRAY | VARENUM.VT_UI1;
        variant.parray = psa;
        try
        {
            WmiConnection.ThrowIfFailed(PInvoke.SafeArrayAccessData(psa, out var data));
            try
            {
                value.AsSpan().CopyTo(new Span<byte>(data, value.Length));
            }
            finally
            {
                _ = PInvoke.SafeArrayUnaccessData(psa);
            }

            Put(name, in variant);
        }
        finally
        {
            _ = PInvoke.VariantClear(&variant);
        }
    }

    public uint GetUInt32(string name)
    {
        var variant = Get(name, VARENUM.VT_I4);
        return unchecked((uint)variant.lVal);
    }

    public uint[] GetUInt32Array(string name)
    {
        var variant = Get(name, VARENUM.VT_ARRAY | VARENUM.VT_I4);
        try
        {
            var psa = variant.parray;
            WmiConnection.ThrowIfFailed(PInvoke.SafeArrayGetLBound(psa, 1, out var lower));
            WmiConnection.ThrowIfFailed(PInvoke.SafeArrayGetUBound(psa, 1, out var upper));
            WmiConnection.ThrowIfFailed(PInvoke.SafeArrayAccessData(psa, out var data));
            try
            {
                return new ReadOnlySpan<uint>(data, upper - lower + 1).ToArray();
            }
            finally
            {
                _ = PInvoke.SafeArrayUnaccessData(psa);
            }
        }
        finally
        {
            _ = PInvoke.VariantClear(&variant);
        }
    }

    public void Dispose() => WmiConnection.Release(ref pointer);

    private void Put(string name, in VARIANT variant)
    {
        ObjectDisposedException.ThrowIf(pointer is null, this);
        WmiConnection.ThrowIfFailed(pointer->Put(name, 0, in variant, 0));
    }

    /// <summary>Reads a property that has to be of <paramref name="type"/>: WMI hands a CIM_UINT32 over as VT_I4, as it takes one.</summary>
    private VARIANT Get(string name, VARENUM type)
    {
        ObjectDisposedException.ThrowIf(pointer is null, this);

        VARIANT variant = default;
        WmiConnection.ThrowIfFailed(pointer->Get(name, 0, ref variant));
        if (variant.vt == type)
            return variant;

        var actual = variant.vt;
        _ = PInvoke.VariantClear(&variant);
        throw new COMException($"WMI property '{name}' has VARIANT type 0x{(ushort)actual:X}, not 0x{(ushort)type:X}.");
    }
}
