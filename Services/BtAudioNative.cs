using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace TopIsland.Services;

/// <summary>
/// Минимальный COM-доступ к Core Audio / Kernel Streaming для Bluetooth-аудио.
/// Перечисляет аудио-эндпоинты, подключённые к Bluetooth-фильтрам (BTHENUM / BTHHFENUM),
/// и отправляет штатные запросы KSPROPSETID_BtAudio ONESHOT_RECONNECT / ONESHOT_DISCONNECT —
/// тот же механизм, которым пользуется кнопка «Подключиться» в параметрах Windows.
/// </summary>
internal static class BtAudioNative
{
    private static readonly Guid PropertySetBtAudio = new("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");
    private const uint KsPropertyTypeGet = 0x1;
    private const uint OneShotReconnect = 0;
    private const uint OneShotDisconnect = 1;

    private static readonly Guid ClsidMmDeviceEnumerator = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid IidDeviceTopology = new("2a07407e-6497-4a18-9787-32f79bd0d98f");
    private static readonly Guid IidKsControl = new("28f54685-06fd-11d2-b27a-00a0c9223196");
    private const uint ClsCtxAll = 0x17;
    private const uint StgmRead = 0;

    private static readonly PropertyKey DeviceContainerIdKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    internal sealed class Endpoint
    {
        public string FilterId = "";
        public Guid? ContainerId;
        public bool IsActive;
    }

    internal sealed class OneShotResult
    {
        public bool Ok;
        public int Succeeded;
        public int Total;
        public string Errors = "";
    }

    private enum EDataFlow { Render = 0, Capture = 1, All = 2 }

    [Flags]
    private enum DeviceState : uint
    {
        Active = 0x1,
        Disabled = 0x2,
        NotPresent = 0x4,
        Unplugged = 0x8,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
        public PropertyKey(Guid formatId, uint propertyId) { FormatId = formatId; PropertyId = propertyId; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort VarType;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Value;
        public IntPtr Value2;

        private const ushort VT_LPWSTR = 31;
        private const ushort VT_CLSID = 72;

        public readonly string? AsString() => VarType == VT_LPWSTR ? Marshal.PtrToStringUni(Value) : null;
        public readonly Guid? AsGuid() => VarType == VT_CLSID && Value != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(Value) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(EDataFlow dataFlow, DeviceState stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice endpoint);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr client);
        void UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out DeviceState state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [ComImport, Guid("2a07407e-6497-4a18-9787-32f79bd0d98f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        void GetConnectorCount(out uint count);
        void GetConnector(uint index, out IConnector connector);
        void GetSubunitCount(out uint count);
        void GetSubunit(uint index, out IntPtr subunit);
        void GetPartById(uint id, out IntPtr part);
        void GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSignalPath(IntPtr from, IntPtr to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IntPtr parts);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        void GetConnectorType(out int type);
        void GetDataFlow(out int flow);
        void ConnectTo(IConnector connectTo);
        void Disconnect();
        void IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        void GetConnectedTo(out IConnector connectedTo);
        void GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("28f54685-06fd-11d2-b27a-00a0c9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig]
        int KsProperty(ref KsProperty property, uint propertyLength, IntPtr propertyData, uint dataLength, out uint bytesReturned);
        [PreserveSig]
        int KsMethod(IntPtr method, uint methodLength, IntPtr methodData, uint dataLength, out uint bytesReturned);
        [PreserveSig]
        int KsEvent(IntPtr ksEvent, uint eventLength, IntPtr eventData, uint dataLength, out uint bytesReturned);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    // ---------------- перечисление Bluetooth-аудиоэндпоинтов ----------------

    /// <summary>Аудиоэндпоинты, подключённые к Bluetooth-фильтрам (A2DP / Hands-Free), с их container id.</summary>
    public static List<Endpoint> GetEndpoints()
    {
        var list = new List<Endpoint>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            enumerator.EnumAudioEndpoints(EDataFlow.All, DeviceState.Active | DeviceState.Unplugged, out collection);
            if (collection == null) return list;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? ep = null;
                IPropertyStore? store = null;
                try
                {
                    collection.Item(i, out ep);
                    if (ep == null) continue;
                    string? filterId = GetConnectedFilterId(ep);
                    if (filterId == null || !IsBluetoothFilter(filterId)) continue;
                    ep.GetState(out DeviceState state);
                    ep.OpenPropertyStore(StgmRead, out store);
                    Guid? cid = store != null ? ReadGuid(store, DeviceContainerIdKey) : null;
                    list.Add(new Endpoint { FilterId = filterId, ContainerId = cid, IsActive = state == DeviceState.Active });
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
                finally
                {
                    Release(store);
                    Release(ep);
                }
            }
        }
        catch (Exception) { }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
        return list;
    }

    /// <summary>Отправляет ONESHOT_RECONNECT (connect=true) или ONESHOT_DISCONNECT на все фильтры устройства.</summary>
    public static OneShotResult SendOneShot(IReadOnlyList<string> filterIds, bool connect)
    {
        var result = new OneShotResult();
        var filters = filterIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        result.Total = filters.Count;
        if (result.Total == 0) { result.Errors = "нет аудио-профилей"; return result; }

        uint propertyId = connect ? OneShotReconnect : OneShotDisconnect;
        var errors = new List<string>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = CreateEnumerator();
            foreach (string filterId in filters)
            {
                IMMDevice? filterDevice = null;
                object? instance = null;
                try
                {
                    enumerator.GetDevice(filterId, out filterDevice);
                    if (filterDevice == null) { errors.Add("нет устройства"); continue; }
                    Guid iid = IidKsControl;
                    filterDevice.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out instance);
                    var ks = (IKsControl)instance;
                    var property = new KsProperty { Set = PropertySetBtAudio, Id = propertyId, Flags = KsPropertyTypeGet };
                    int hr = ks.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _);
                    if (hr >= 0) result.Succeeded++;
                    else errors.Add("0x" + hr.ToString("X8"));
                }
                catch (COMException ex) { errors.Add("0x" + ex.HResult.ToString("X8")); }
                catch (InvalidCastException) { errors.Add("нет KS-интерфейса"); }
                finally
                {
                    Release(instance);
                    Release(filterDevice);
                }
            }
        }
        catch (COMException ex) { errors.Add("0x" + ex.HResult.ToString("X8")); }
        catch (Exception ex) { errors.Add(ex.GetType().Name); }
        finally { Release(enumerator); }

        result.Ok = result.Succeeded > 0;
        result.Errors = string.Join(", ", errors.Distinct());
        return result;
    }

    // ---------------- вспомогательное ----------------

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator, throwOnError: true)!;
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static string? GetConnectedFilterId(IMMDevice endpoint)
    {
        object? instance = null;
        IConnector? connector = null;
        try
        {
            Guid iid = IidDeviceTopology;
            endpoint.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out instance);
            var topology = (IDeviceTopology)instance;
            topology.GetConnector(0, out connector);
            if (connector == null) return null;
            connector.GetDeviceIdConnectedTo(out string filterId);
            return filterId;
        }
        catch (COMException) { return null; }
        catch (InvalidCastException) { return null; }
        finally
        {
            Release(connector);
            Release(instance);
        }
    }

    private static bool IsBluetoothFilter(string filterId) =>
        filterId.Contains(@"\\?\bthenum", StringComparison.OrdinalIgnoreCase)
        || filterId.Contains(@"\\?\bthhfenum", StringComparison.OrdinalIgnoreCase);

    private static Guid? ReadGuid(IPropertyStore store, PropertyKey key) => ReadValue(store, key, v => v.AsGuid());

    private static T? ReadValue<T>(IPropertyStore store, PropertyKey key, Func<PropVariant, T?> read)
    {
        try
        {
            store.GetValue(ref key, out PropVariant value);
            try { return read(value); }
            finally { _ = PropVariantClear(ref value); }
        }
        catch (COMException) { return default; }
    }

    private static void Release(object? o)
    {
        if (o == null) return;
        try { if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
    }
}
