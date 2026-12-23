using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TopIsland.Services;

/// <summary>Одно устройство вывода или ввода звука (Core Audio endpoint).</summary>
public sealed class AudioEndpointInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsRender { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; }
    public string StateLabel { get; set; } = "";
}

/// <summary>Снимок маршрутизации звука: куда идёт выход и откуда берётся вход.</summary>
public sealed class AudioRoutingInfo
{
    public List<AudioEndpointInfo> Outputs { get; } = new();
    public List<AudioEndpointInfo> Inputs { get; } = new();

    public AudioEndpointInfo? DefaultOutput
    {
        get { foreach (var e in Outputs) if (e.IsDefault) return e; return null; }
    }

    public AudioEndpointInfo? DefaultInput
    {
        get { foreach (var e in Inputs) if (e.IsDefault) return e; return null; }
    }
}

public sealed class AudioService
{
    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _vol;
    private string _deviceId = "";
    private DateTime _lastEndpointCheck = DateTime.MinValue;
    private bool _warned;

    private readonly object _routeLock = new();
    private AudioRoutingInfo _routing = new();
    private DateTime _routingAt = DateTime.MinValue;
    private bool _routeWarned;

    private const int FlowRender = 0;
    private const int FlowCapture = 1;
    private const int RoleConsole = 0;
    private const int RoleMultimedia = 1;
    private const int RoleCommunications = 2;
    private const uint StateMaskActiveDisabled = 0x1 | 0x2;

    private static readonly PropertyKey PkeyDeviceFriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    public bool Available => _vol != null;

    /// <summary>Последний снимок маршрутизации звука (без принудительного опроса Core Audio).</summary>
    public AudioRoutingInfo Routing
    {
        get { lock (_routeLock) return _routing; }
    }

    public AudioService()
    {
        EnsureEndpoint(force: true);
        RefreshRouting(force: true);
    }

    /// <summary>
    /// Следит за устройством воспроизведения по умолчанию: при подключении/отключении наушников
    /// или смене вывода громкость и mute должны управлять новым устройством, а не старым.
    /// </summary>
    private void EnsureEndpoint(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && _vol != null && (now - _lastEndpointCheck).TotalMilliseconds < 1500) return;
        _lastEndpointCheck = now;
        try
        {
            _enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (_enumerator.GetDefaultAudioEndpoint(FlowRender, RoleConsole, out var dev) != 0 || dev == null) return;
            string id = "";
            try { dev.GetId(out id); } catch { id = ""; }
            if (_vol != null && id.Length > 0 && id == _deviceId)
            {
                // Устройство по умолчанию не изменилось — оставляем уже открытый интерфейс.
                Release(dev);
                return;
            }
            var iid = typeof(IAudioEndpointVolume).GUID;
            int hr = dev.Activate(ref iid, 23, IntPtr.Zero, out var obj);
            Release(dev);
            if (hr != 0 || obj is not IAudioEndpointVolume vol) return;
            Release(_vol);
            _vol = vol;
            _deviceId = id;
        }
        catch (Exception ex)
        {
            if (!_warned)
            {
                _warned = true;
                Log.Error("CoreAudio недоступен", ex);
            }
        }
    }

    public bool IsMuted
    {
        get
        {
            try
            {
                EnsureEndpoint();
                if (_vol != null && _vol.GetMute(out bool m) == 0) return m;
            }
            catch { }
            return false;
        }
    }

    public float Volume
    {
        get
        {
            try
            {
                EnsureEndpoint();
                if (_vol != null && _vol.GetMasterVolumeLevelScalar(out float v) == 0) return v;
            }
            catch { }
            return 0.5f;
        }
    }

    public void ToggleMute()
    {
        try
        {
            EnsureEndpoint(force: true);
            if (_vol == null) return;
            if (_vol.GetMute(out bool m) == 0)
            {
                var g = Guid.Empty;
                _vol.SetMute(!m, ref g);
            }
        }
        catch (Exception ex) { Log.Error("Звук: переключение mute", ex); }
    }

    public void SetVolume(float v)
    {
        try
        {
            EnsureEndpoint(force: true);
            if (_vol == null) return;
            var g = Guid.Empty;
            _vol.SetMasterVolumeLevelScalar(Math.Clamp(v, 0f, 1f), ref g);
        }
        catch { }
    }

    // ---------------- маршрутизация: выход и вход ----------------

    /// <summary>
    /// Перечисляет активные (и отключённые) устройства вывода и ввода Core Audio, отмечая
    /// устройство по умолчанию для роли «мультимедиа/консоль». Результат кэшируется на 2,5 с.
    /// </summary>
    public AudioRoutingInfo RefreshRouting(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _routingAt).TotalMilliseconds < 2500)
        {
            lock (_routeLock) return _routing;
        }
        lock (_routeLock)
        {
            if (force || (DateTime.UtcNow - _routingAt).TotalMilliseconds >= 2500)
            {
                try
                {
                    _routing = EnumerateRouting();
                }
                catch (Exception ex)
                {
                    if (!_routeWarned)
                    {
                        _routeWarned = true;
                        Log.Error("Звук: перечисление устройств", ex);
                    }
                }
                _routingAt = DateTime.UtcNow;
            }
            return _routing;
        }
    }

    /// <summary>
    /// Делает активное устройство вывода или ввода устройством по умолчанию для всех ролей
    /// (мультимедиа, консоль, связь). После переключения принудительно обновляет маршрутизацию
    /// и заново открывает регулятор громкости уже на новом устройстве вывода.
    /// </summary>
    public bool SetDefaultEndpoint(string id, bool render, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(id))
        {
            error = "Устройство не выбрано";
            return false;
        }
        try
        {
            if (!TryApplyDefaultEndpoint(id, out int hr, out string applyError))
            {
                error = applyError;
                Log.Error("Звук: не удалось переключить устройство по умолчанию :: " + error);
                return false;
            }

            AudioEndpointInfo? nowDefault = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                _routingAt = DateTime.MinValue;
                var routing = RefreshRouting(force: true);
                nowDefault = render ? routing.DefaultOutput : routing.DefaultInput;
                if (nowDefault != null && string.Equals(nowDefault.Id, id, StringComparison.Ordinal)) break;
                System.Threading.Thread.Sleep(70);
            }
            if (nowDefault == null || !string.Equals(nowDefault.Id, id, StringComparison.Ordinal))
            {
                error = "Windows не применила новое устройство по умолчанию";
                Log.Error("Звук: " + error + " (HRESULT 0x" + hr.ToString("X8") + ")");
                return false;
            }

            if (render)
            {
                // Громкость и mute должны сразу управлять новым устройством вывода.
                Release(_vol);
                _vol = null;
                _deviceId = "";
                EnsureEndpoint(force: true);
            }
            Log.Info("Звук: устройство по умолчанию переключено — " + (render ? "вывод" : "ввод") + " «" + nowDefault.Name + "»");
            return true;
        }
        catch (Exception ex)
        {
            error = "Ошибка переключения устройства";
            Log.Error("Звук: переключение устройства по умолчанию", ex);
            return false;
        }
    }

    private static bool TryApplyDefaultEndpoint(string id, out int lastHr, out string error)
    {
        lastHr = 0;
        error = "";
        // Современный IPolicyConfig (Windows 7–11); если интерфейс недоступен — пробуем Vista-вариант.
        try
        {
            var cfg = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                foreach (int role in new[] { RoleConsole, RoleMultimedia, RoleCommunications })
                {
                    int hr = cfg.SetDefaultEndpoint(id, role);
                    if (hr != 0)
                    {
                        lastHr = hr;
                        error = "Windows отклонила переключение (0x" + hr.ToString("X8") + ")";
                        return false;
                    }
                }
                return true;
            }
            finally { Release(cfg); }
        }
        catch (InvalidCastException) { }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80004002) || ex.HResult == unchecked((int)0x80040154))
        {
            lastHr = ex.HResult;
        }
        catch (COMException ex)
        {
            lastHr = ex.HResult;
            error = "Windows отклонила переключение (0x" + ex.HResult.ToString("X8") + ")";
            return false;
        }

        try
        {
            var cfg = (IPolicyConfigVista)new PolicyConfigClient();
            try
            {
                foreach (int role in new[] { RoleConsole, RoleMultimedia, RoleCommunications })
                {
                    int hr = cfg.SetDefaultEndpoint(id, role);
                    if (hr != 0)
                    {
                        lastHr = hr;
                        error = "Windows отклонила переключение (0x" + hr.ToString("X8") + ")";
                        return false;
                    }
                }
                return true;
            }
            finally { Release(cfg); }
        }
        catch (Exception ex)
        {
            if (lastHr == 0) lastHr = ex.HResult;
            error = "Не удалось получить доступ к настройкам звука Windows (0x" + lastHr.ToString("X8") + ")";
            return false;
        }
    }

    private AudioRoutingInfo EnumerateRouting()
    {
        var info = new AudioRoutingInfo();
        if (_enumerator == null)
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.GetDefaultAudioEndpoint(FlowRender, RoleConsole, out var probe);
            if (probe != null) Release(probe);
        }
        string defRender = GetDefaultId(FlowRender);
        string defCapture = GetDefaultId(FlowCapture);
        FillFlow(info.Outputs, FlowRender, true, defRender);
        FillFlow(info.Inputs, FlowCapture, false, defCapture);
        SortEndpoints(info.Outputs);
        SortEndpoints(info.Inputs);
        return info;
    }

    private string GetDefaultId(int flow)
    {
        IMMDevice? dev = null;
        try
        {
            if (_enumerator != null && _enumerator.GetDefaultAudioEndpoint(flow, RoleConsole, out dev) == 0 && dev != null)
            {
                if (dev.GetId(out string id) == 0 && id != null) return id;
            }
            return "";
        }
        catch { return ""; }
        finally { Release(dev); }
    }

    private void FillFlow(List<AudioEndpointInfo> target, int flow, bool render, string defaultId)
    {
        // Устройства без активного состояния (unplugged/not present) не показываем, чтобы не путать,
        // куда реально идёт звук; отключённые вручную оставляем приглушёнными.
        IMMDeviceCollection? col = null;
        try
        {
            if (_enumerator == null) return;
            int hr = _enumerator.EnumAudioEndpoints(flow, StateMaskActiveDisabled, out col);
            if (hr != 0 || col == null) return;
            if (col.GetCount(out uint count) != 0) return;
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                try
                {
                    if (col.Item(i, out dev) != 0 || dev == null) continue;
                    string id = "";
                    dev.GetId(out id);
                    uint state = 0;
                    dev.GetState(out state);
                    string name = "";
                    if (dev.OpenPropertyStore(0, out store) == 0 && store != null)
                        name = ReadFriendlyName(store);
                    if (string.IsNullOrWhiteSpace(name))
                        name = render ? "Устройство вывода" : "Устройство ввода";
                    bool active = state == 1;
                    target.Add(new AudioEndpointInfo
                    {
                        Id = id ?? "",
                        Name = name.Trim(),
                        IsRender = render,
                        IsDefault = !string.IsNullOrEmpty(id) && string.Equals(id, defaultId, StringComparison.Ordinal),
                        IsActive = active,
                        StateLabel = active ? "активно" : "отключено",
                    });
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
                finally
                {
                    Release(store);
                    Release(dev);
                }
            }
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
        finally { Release(col); }
    }

    private static void SortEndpoints(List<AudioEndpointInfo> list)
    {
        list.Sort((a, b) =>
        {
            int c = b.IsDefault.CompareTo(a.IsDefault);
            if (c != 0) return c;
            c = b.IsActive.CompareTo(a.IsActive);
            if (c != 0) return c;
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });
    }

    private static string ReadFriendlyName(IPropertyStore store)
    {
        try
        {
            var key = PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out PropVariant value) != 0) return "";
            try
            {
                if (value.VarType == 31 && value.Value != IntPtr.Zero) return Marshal.PtrToStringUni(value.Value) ?? "";
                if (value.VarType == 8 && value.Value != IntPtr.Zero) return Marshal.PtrToStringBSTR(value.Value) ?? "";
                return "";
            }
            finally { _ = PropVariantClear(ref value); }
        }
        catch (COMException) { return ""; }
    }

    private static void Release(object? o)
    {
        if (o == null) return;
        try { if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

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
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out int pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref int mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }

    [ComImport, Guid("568b9108-44bf-40b4-9006-86afe5b5a620"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigVista
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out int pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref int mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
