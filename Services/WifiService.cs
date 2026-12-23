using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace TopIsland.Services;

/// <summary>Видимая Wi‑Fi сеть (объединённая запись из WlanGetAvailableNetworkList).</summary>
public sealed class WifiNetwork
{
    public string Ssid = "";
    public string ProfileName = "";
    public bool HasProfile;
    public bool Connected;
    public bool Connectable = true;
    public bool Secured;
    public int Quality;
    public uint AuthAlgorithm;

    public bool IsSaved => HasProfile && !string.IsNullOrEmpty(ProfileName);
    public bool IsWpa3 => AuthAlgorithm == 8 || AuthAlgorithm == 9; // DOT11_AUTH_ALGO_WPA3 / WPA3_SAE
    public bool IsEnterprise => AuthAlgorithm == 3 || AuthAlgorithm == 6 || AuthAlgorithm == 11; // WPA / RSNA / WPA3-Enterprise
    public bool IsOwe => AuthAlgorithm == 10; // OWE (Enhanced Open)
}

/// <summary>
/// Список Wi‑Fi сетей и переключение между ними через штатный WLAN API Windows (wlanapi.dll).
/// Без прав администратора, без драйверов вендора: только сканирование, чтение текущего
/// подключения, подключение по сохранённому профилю или по новому профилю с паролем.
/// </summary>
public sealed class WifiService : IDisposable
{
    private const uint ClientVersion = 2;
    private const uint OpcodeCurrentConnection = 7;
    private const uint StateConnected = 1;
    private const uint StateDisconnected = 4;
    private const uint FlagConnected = 0x1;

    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _timer;
    private bool _disposed;
    private bool _active;
    private bool _wifiOn;
    private bool _refreshing;
    private DateTime _lastQueryAt = DateTime.MinValue;
    private DateTime _lastScanAt = DateTime.MinValue;
    private DateTime _lastScanAttemptAt = DateTime.MinValue;
    private DateTime _scanBurstUntil = DateTime.MinValue;
    private bool _scanPending;
    private int _failLogs;

    // текущее подключение к другой сети (в процессе)
    private bool _busy;
    private string _pendingSsid = "";
    private string _pendingProfile = "";
    private bool _pendingCreatedProfile;
    private bool _pendingSawProgress;
    private int _pendingDisconnected;
    private DateTime _pendingSince = DateTime.MinValue;
    private DateTime _pendingDeadline = DateTime.MinValue;

    // последняя ошибка (показывается несколько секунд)
    private string _error = "";
    private string _errorSsid = "";
    private DateTime _errorUntil = DateTime.MinValue;

    public List<WifiNetwork> Networks { get; private set; } = new();
    public string CurrentSsid { get; private set; } = "";
    public string CurrentProfile { get; private set; } = "";
    public int CurrentQuality { get; private set; }
    public bool Connected { get; private set; }
    public uint InterfaceState { get; private set; } = StateDisconnected;
    public uint LastListError { get; private set; }
    public string AdapterName { get; private set; } = "";
    public string IPv4 { get; private set; } = "";
    public string Gateway { get; private set; } = "";
    public string MacAddress { get; private set; } = "";

    public bool Busy => _busy;
    public string ConnectingSsid => _busy && _pendingDeadline != DateTime.MinValue ? _pendingSsid : "";
    public string Error => DateTime.UtcNow < _errorUntil ? _error : "";
    public string ErrorSsid => DateTime.UtcNow < _errorUntil ? _errorSsid : "";

    /// <summary>Обновляться (UI-поток).</summary>
    public event Action? Updated;
    /// <summary>Сменилась текущая сеть/состояние подключения (UI-поток).</summary>
    public event Action? ConnectionChanged;

    public WifiService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    // ---------------- публичное API (вызывается с UI-потока) ----------------

    /// <summary>Панель Wi‑Fi открыта и радиомодуль включён — можно сканировать и обновлять список.</summary>
    public void SetActive(bool active, bool wifiOn)
    {
        if (_disposed) return;
        bool changed = _active != active || _wifiOn != wifiOn;
        bool becameActive = active && wifiOn && (!_active || !_wifiOn);
        _active = active;
        _wifiOn = wifiOn;

        if (!wifiOn)
        {
            if (Networks.Count > 0 || Connected || CurrentSsid.Length > 0 || CurrentProfile.Length > 0)
            {
                Networks = new List<WifiNetwork>();
                Connected = false;
                CurrentSsid = "";
                CurrentProfile = "";
                CurrentQuality = 0;
                InterfaceState = StateDisconnected;
                AdapterName = "";
                IPv4 = "";
                Gateway = "";
                MacAddress = "";
                changed = true;
            }
            if (_busy) FailPending("Wi‑Fi выключен.");
        }

        // Сканировать и опрашивать список заново нужно только в момент открытия экрана или включения радиомодуля,
        // а не на каждый повторный SetActive(true) от периодических обновлений центра управления.
        if (becameActive)
        {
            _scanPending = true;
            _scanBurstUntil = DateTime.UtcNow.AddSeconds(1);
            if ((DateTime.UtcNow - _lastQueryAt).TotalMilliseconds > 250) _ = RefreshAsync(false);
        }

        if ((active && wifiOn) || _busy) EnsureTimer(); else StopTimer();
        if (changed) RaiseUpdated();
    }

    /// <summary>Ручное обновление списка (кнопка «Обновить»).</summary>
    public void RequestScan()
    {
        if (_disposed) return;
        _scanPending = true;
        _lastQueryAt = DateTime.MinValue;
        bool scanNow = _active && _wifiOn && (DateTime.UtcNow - _lastScanAttemptAt).TotalSeconds >= 4.0;
        _ = RefreshAsync(scanNow);
    }

    public async Task RefreshAsync(bool scan = false)
    {
        if (_disposed || _refreshing) return;
        if (!_wifiOn && !_busy) return;
        _refreshing = true;
        try
        {
            bool scanWanted = scan && _wifiOn;
            QueryResult res = await Task.Run(() => QueryWorker(scanWanted));
            if (_disposed) return;
            ApplyQuery(res);
        }
        catch (Exception ex)
        {
            if (_failLogs++ < 5) Log.Error("Wi‑Fi: обновление списка", ex);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Подключиться к сети. Для сети без сохранённого профиля нужен пароль (кроме открытых сетей).</summary>
    public async Task ConnectAsync(WifiNetwork net, string? password = null)
    {
        if (_disposed || _busy || net == null) return;
        if (Connected && CurrentSsid == net.Ssid && CurrentSsid.Length > 0) return;
        if (!_wifiOn)
        {
            SetError("Wi‑Fi выключен. Включите переключатель выше.");
            RaiseUpdated();
            return;
        }
        if (net.Secured && !net.IsOwe && !net.HasProfile && string.IsNullOrEmpty(password)) return;

        ClearPending();
        _error = "";
        _errorSsid = "";
        _errorUntil = DateTime.MinValue;
        _busy = true;
        _pendingSsid = net.Ssid;
        _pendingProfile = net.HasProfile && !string.IsNullOrEmpty(net.ProfileName) ? net.ProfileName : net.Ssid;
        _pendingDeadline = DateTime.MinValue;
        EnsureTimer();
        RaiseUpdated();

        try
        {
            ConnectResult res = await Task.Run(() => ConnectWorker(net, password));
            if (_disposed) return;
            if (!res.Ok)
            {
                _busy = false;
                string failSsid = _pendingSsid;
                ClearPending();
                SetError(res.Error, failSsid);
                RaiseUpdated();
                return;
            }
            _pendingProfile = res.ProfileName;
            _pendingCreatedProfile = res.CreatedProfile;
            _pendingSawProgress = false;
            _pendingDisconnected = 0;
            _pendingSince = DateTime.UtcNow;
            _pendingDeadline = DateTime.UtcNow.AddSeconds(18);
            _ = RefreshAsync(false);
            RaiseUpdated();
        }
        catch (Exception ex)
        {
            Log.Error("Wi‑Fi: подключение", ex);
            string ssid = _pendingSsid;
            _busy = false;
            ClearPending();
            SetError($"Не удалось подключиться к «{ssid}».", ssid);
            RaiseUpdated();
        }
    }

    public async Task DisconnectAsync()
    {
        if (_disposed || _busy) return;
        _busy = true;
        ClearPending();
        _error = "";
        _errorSsid = "";
        _errorUntil = DateTime.MinValue;
        EnsureTimer();
        RaiseUpdated();
        try
        {
            uint res = await Task.Run(() => DisconnectWorker());
            if (res != 0) Log.Info($"Wi‑Fi: WlanDisconnect вернул код {res}");
        }
        catch (Exception ex)
        {
            Log.Error("Wi‑Fi: отключение", ex);
        }
        if (_disposed) return;
        _busy = false;
        await RefreshAsync(false);
        RaiseUpdated();
    }

    public void Dispose()
    {
        _disposed = true;
        try { StopTimer(); } catch { }
    }

    // ---------------- таймер и применение результатов ----------------

    private void EnsureTimer()
    {
        if (_disposed) return;
        if (_timer == null)
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => OnTimerTick(), _dispatcher);
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer != null && _timer.IsEnabled) _timer.Stop();
    }

    private void OnTimerTick()
    {
        if (_disposed || _refreshing) return;
        DateTime now = DateTime.UtcNow;
        if (!_active || !_wifiOn)
        {
            if (!_busy) { StopTimer(); return; }
        }
        bool scanning = now < _scanBurstUntil;
        double interval = (_busy || scanning) ? 550 : 1500;
        bool queryDue = (now - _lastQueryAt).TotalMilliseconds >= interval;
        bool scanAllowed = _active && _wifiOn && (now - _lastScanAttemptAt).TotalSeconds >= 4.0;
        bool periodicScan = _active && _wifiOn && (now - _lastScanAt).TotalSeconds >= 10.0;
        bool scanDue = scanAllowed && (_scanPending || periodicScan);
        if (!queryDue && !scanDue) return;
        _ = RefreshAsync(scanDue);
    }

    private void ApplyQuery(QueryResult res)
    {
        DateTime now = DateTime.UtcNow;
        _lastQueryAt = now;
        if (res.ScanAttempted)
        {
            _lastScanAttemptAt = now;
            if (res.ScanStarted)
            {
                _lastScanAt = now;
                _scanPending = false;
                _scanBurstUntil = now.AddSeconds(4.5);
            }
        }
        if (!res.Ok)
        {
            if (res.OpenError != 0)
            {
                LastListError = res.OpenError;
                if (_failLogs++ < 5) Log.Info($"Wi‑Fi: WLAN API недоступен (код {res.OpenError})");
            }
            if (_busy && _pendingDeadline != DateTime.MinValue && now >= _pendingDeadline) FailPending($"Не удалось подключиться к «{_pendingSsid}».");
            RaiseUpdated();
            return;
        }

        LastListError = res.ListError;
        bool prevConnected = Connected;
        string prevSsid = CurrentSsid;
        Connected = res.Connected;
        CurrentSsid = res.CurrentSsid;
        CurrentProfile = res.CurrentProfile;
        CurrentQuality = res.CurrentQuality;
        InterfaceState = res.InterfaceState;
        AdapterName = res.AdapterName;
        IPv4 = res.IPv4;
        Gateway = res.Gateway;
        MacAddress = res.MacAddress;
        Networks = res.Networks;
        foreach (var n in Networks) n.Connected = Connected && n.Ssid == CurrentSsid;

        EvaluatePending(now);

        if (prevConnected != Connected || !string.Equals(prevSsid, CurrentSsid, StringComparison.Ordinal))
        {
            _scanBurstUntil = now.AddSeconds(3);
            try { ConnectionChanged?.Invoke(); } catch (Exception ex) { Log.Error("Wi‑Fi: ConnectionChanged", ex); }
        }
        RaiseUpdated();
    }

    private void EvaluatePending(DateTime now)
    {
        if (!_busy || _pendingDeadline == DateTime.MinValue) return;
        bool onTarget = Connected && (CurrentSsid == _pendingSsid
            || (CurrentSsid.Length == 0 && _pendingProfile.Length > 0 && CurrentProfile == _pendingProfile));
        if (onTarget)
        {
            _busy = false;
            ClearPending();
            _error = "";
            _errorSsid = "";
            _errorUntil = DateTime.MinValue;
            _scanPending = true;
            _scanBurstUntil = now.AddSeconds(3);
            return;
        }

        uint st = InterfaceState;
        if (st == 2 || st == 3 || st == 5 || st == 6 || st == 7)
        {
            _pendingSawProgress = true;
            _pendingDisconnected = 0;
        }
        else if (st == StateDisconnected || st == 0)
        {
            if (_pendingSawProgress) _pendingDisconnected++;
            else if ((now - _pendingSince).TotalSeconds >= 6.0) _pendingDisconnected = 99;
        }
        else if (st == StateConnected)
        {
            // всё ещё подключены к другой сети и за 6 секунд не перешли к целевому подключению
            if (!_pendingSawProgress && (now - _pendingSince).TotalSeconds >= 6.0) _pendingDisconnected = 99;
        }

        if ((_pendingSawProgress && _pendingDisconnected >= 3) || _pendingDisconnected >= 99 || now >= _pendingDeadline)
        {
            string failed = _pendingSsid;
            _busy = false;
            FailPending($"Не удалось подключиться к «{failed}». Проверьте пароль и доступность сети.");
        }
    }

    private void FailPending(string message)
    {
        if (!_busy) return;
        bool rollback = _pendingCreatedProfile;
        string prof = _pendingProfile;
        string failedSsid = _pendingSsid;
        _busy = false;
        ClearPending();
        if (rollback) _ = RollbackProfileAsync(prof);
        SetError(message, failedSsid);
        RaiseUpdated();
    }

    private void ClearPending()
    {
        _pendingSsid = "";
        _pendingProfile = "";
        _pendingCreatedProfile = false;
        _pendingSawProgress = false;
        _pendingDisconnected = 0;
        _pendingSince = DateTime.MinValue;
        _pendingDeadline = DateTime.MinValue;
    }

    private void SetError(string message, string ssid = "")
    {
        _error = message ?? "";
        _errorSsid = ssid ?? "";
        _errorUntil = DateTime.UtcNow.AddSeconds(10);
    }

    private void RaiseUpdated()
    {
        if (_disposed) return;
        try { Updated?.Invoke(); } catch (Exception ex) { Log.Error("Wi‑Fi: Updated", ex); }
    }

    /// <summary>Если профиль был создан из введённого пароля, а подключение не удалось — убираем его,
    /// чтобы можно было повторить попытку с другим паролем (иначе сеть осталась бы «сохранённой» с неверным паролем).</summary>
    private async Task RollbackProfileAsync(string profileName)
    {
        if (string.IsNullOrEmpty(profileName)) return;
        try
        {
            await Task.Run(() =>
            {
                uint r = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out IntPtr h);
                if (r != 0) return;
                try
                {
                    if (TryGetInterface(h, out Guid guid, out _, out _))
                        WlanDeleteProfile(h, ref guid, profileName, IntPtr.Zero);
                }
                finally { WlanCloseHandle(h, IntPtr.Zero); }
            });
        }
        catch (Exception ex) { Log.Error("Wi‑Fi: удаление профиля", ex); }
        _scanPending = true;
    }

    // ---------------- рабочие потоки: WLAN API ----------------

    private sealed class QueryResult
    {
        public bool Ok;
        public uint OpenError;
        public uint ListError;
        public bool ScanAttempted;
        public bool ScanStarted;
        public uint InterfaceState = StateDisconnected;
        public string CurrentSsid = "";
        public string CurrentProfile = "";
        public int CurrentQuality;
        public bool Connected;
        public string AdapterName = "";
        public string IPv4 = "";
        public string Gateway = "";
        public string MacAddress = "";
        public List<WifiNetwork> Networks = new();
    }

    private sealed class ConnectResult
    {
        public bool Ok;
        public bool CreatedProfile;
        public string ProfileName = "";
        public string Error = "";
    }

    private static unsafe QueryResult QueryWorker(bool scan)
    {
        var res = new QueryResult();
        uint r = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out IntPtr h);
        if (r != 0) { res.OpenError = r; return res; }
        try
        {
            if (!TryGetInterface(h, out Guid guid, out uint initialState, out uint enumErr))
            {
                res.OpenError = enumErr;
                return res;
            }
            res.Ok = true;
            res.InterfaceState = initialState;

            if (scan)
            {
                res.ScanAttempted = true;
                res.ScanStarted = WlanScan(h, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0;
            }

            // текущее подключение
            uint qr = WlanQueryInterface(h, ref guid, OpcodeCurrentConnection, IntPtr.Zero, out uint size, out IntPtr data, out _);
            if (qr == 0 && data != IntPtr.Zero)
            {
                try
                {
                    if (size >= 24)
                    {
                        var ca = (WlanConnectionAttributes*)data;
                        res.InterfaceState = ca->isState;
                        res.CurrentProfile = new string(ca->strProfileName) ?? "";
                        res.CurrentSsid = SsidToString(&ca->wlanAssociationAttributes.dot11Ssid);
                        res.CurrentQuality = (int)Math.Min(100u, ca->wlanAssociationAttributes.wlanSignalQuality);
                        res.Connected = ca->isState == StateConnected;
                    }
                }
                finally { WlanFreeMemory(data); }
            }

            // доступные сети (кэш последнего сканирования)
            uint ar = WlanGetAvailableNetworkList(h, ref guid, 0, IntPtr.Zero, out IntPtr nlPtr);
            res.ListError = ar;
            if (ar == 0 && nlPtr != IntPtr.Zero)
            {
                try
                {
                    var list = (WlanAvailableNetworkList*)nlPtr;
                    uint count = Math.Min(list->dwNumberOfItems, 128u);
                    var map = new Dictionary<string, WifiNetwork>(StringComparer.Ordinal);
                    for (uint i = 0; i < count; i++)
                    {
                        var nw = &list->Network + i;
                        string ssid = SsidToString(&nw->dot11Ssid);
                        if (ssid.Length == 0) continue;
                        string prof = new string(nw->strProfileName) ?? "";
                        bool conn = (nw->dwFlags & FlagConnected) != 0;
                        bool secured = nw->bSecurityEnabled != 0;
                        int quality = (int)Math.Min(100u, nw->wlanSignalQuality);
                        if (!map.TryGetValue(ssid, out var item))
                        {
                            item = new WifiNetwork
                            {
                                Ssid = ssid,
                                ProfileName = prof,
                                HasProfile = prof.Length > 0,
                                Connected = conn,
                                Connectable = nw->bNetworkConnectable != 0,
                                Secured = secured,
                                Quality = quality,
                                AuthAlgorithm = nw->dot11DefaultAuthAlgorithm,
                            };
                            map[ssid] = item;
                        }
                        else
                        {
                            if (prof.Length > 0 && !item.HasProfile)
                            {
                                item.HasProfile = true;
                                item.ProfileName = prof;
                                item.AuthAlgorithm = nw->dot11DefaultAuthAlgorithm;
                            }
                            item.Connected |= conn;
                            item.Connectable |= nw->bNetworkConnectable != 0;
                            if (quality > item.Quality) item.Quality = quality;
                        }
                    }
                    res.Networks = map.Values.ToList();
                }
                finally { WlanFreeMemory(nlPtr); }
            }

            foreach (var n in res.Networks) n.Connected = res.Connected && n.Ssid == res.CurrentSsid;
            ReadIpParams(res);
            res.Networks.Sort((a, b) =>
            {
                int c = b.Connected.CompareTo(a.Connected);
                if (c != 0) return c;
                c = b.HasProfile.CompareTo(a.HasProfile);
                if (c != 0) return c;
                c = b.Quality.CompareTo(a.Quality);
                if (c != 0) return c;
                return string.Compare(a.Ssid, b.Ssid, StringComparison.OrdinalIgnoreCase);
            });
            return res;
        }
        finally
        {
            WlanCloseHandle(h, IntPtr.Zero);
        }
    }

    /// <summary>Параметры текущего беспроводного подключения: адаптер, IPv4, шлюз, MAC (через штатный System.Net.NetworkInformation).</summary>
    private static void ReadIpParams(QueryResult res)
    {
        try
        {
            NetworkInterface? best = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var ip = ni.GetIPProperties();
                bool hasV4 = false;
                foreach (var ua in ip.UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ua.Address)) { hasV4 = true; break; }
                if (!hasV4) continue;
                best = ni;
                break;
            }
            if (best == null && !res.Connected) return;
            if (best == null)
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && ni.OperationalStatus == OperationalStatus.Up) { best = ni; break; }
            }
            if (best == null) return;
            res.AdapterName = (best.Description ?? "").Trim();
            res.MacAddress = FormatMac(best.GetPhysicalAddress()?.ToString() ?? "");
            var props = best.GetIPProperties();
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ua.Address))
                {
                    res.IPv4 = ua.Address.ToString();
                    break;
                }
            }
            foreach (var gw in props.GatewayAddresses)
            {
                if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.Any.Equals(gw.Address))
                {
                    res.Gateway = gw.Address.ToString();
                    break;
                }
            }
        }
        catch { }
    }

    private static string FormatMac(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length < 12) return raw;
        var sb = new StringBuilder(17);
        for (int i = 0; i + 1 < raw.Length; i += 2)
        {
            if (sb.Length > 0) sb.Append(':');
            sb.Append(raw[i]).Append(raw[i + 1]);
        }
        return sb.ToString();
    }

    private static unsafe ConnectResult ConnectWorker(WifiNetwork net, string? password)
    {
        var res = new ConnectResult { ProfileName = net.HasProfile && !string.IsNullOrEmpty(net.ProfileName) ? net.ProfileName : net.Ssid };
        uint r = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out IntPtr h);
        if (r != 0) { res.Error = $"Служба WLAN недоступна (код {r})."; return res; }
        try
        {
            if (!TryGetInterface(h, out Guid guid, out _, out uint enumErr))
            {
                res.Error = $"Wi‑Fi адаптер не найден (код {enumErr}).";
                return res;
            }

            bool created = false;
            string profileName = res.ProfileName;
            if (!(net.HasProfile && !string.IsNullOrEmpty(net.ProfileName)))
            {
                profileName = net.Ssid;
                res.ProfileName = profileName;
                string xml = BuildProfileXml(net, password);
                // WLAN_PROFILE_USER (0x2): профиль сохраняется для текущего пользователя и не требует прав администратора.
                const uint WlanProfileUser = 0x2;
                uint pr = WlanSetProfile(h, ref guid, WlanProfileUser, xml, IntPtr.Zero, false, out uint reason, IntPtr.Zero);
                if (pr != 0)
                {
                    Log.Info($"Wi‑Fi: WlanSetProfile не удался для «{net.Ssid}»: код {pr}, причина 0x{reason:x8}");
                    res.Error = $"Не удалось сохранить параметры сети «{net.Ssid}» (код 0x{reason:x8}).";
                    return res;
                }
                created = true;
            }

            // DOT11_SSID + WLAN_CONNECTION_PARAMETERS (режим профиля)
            Dot11Ssid ssid = default;
            byte[] sb = Encoding.UTF8.GetBytes(net.Ssid);
            if (sb.Length > 32) { Array.Resize(ref sb, 32); }
            ssid.uSSIDLength = (uint)sb.Length;
            Dot11Ssid* pSsid = &ssid;
            for (int i = 0; i < sb.Length; i++) pSsid->ucSSID[i] = sb[i];

            IntPtr profPtr = Marshal.StringToHGlobalUni(profileName);
            try
            {
                var pars = new WlanConnectionParameters
                {
                    wlanConnectionMode = 0, // wlan_connection_mode_profile
                    strProfile = profPtr,
                    pDot11Ssid = (IntPtr)pSsid,
                    pDesiredBssidList = IntPtr.Zero,
                    dot11BssType = 1, // dot11_BSS_type_infrastructure
                    dwFlags = 0,
                };
                uint cr = WlanConnect(h, ref guid, ref pars, IntPtr.Zero);
                if (cr != 0)
                {
                    if (created) { try { WlanDeleteProfile(h, ref guid, profileName, IntPtr.Zero); } catch { } }
                    Log.Info($"Wi‑Fi: WlanConnect не удался для «{net.Ssid}»: код {cr}");
                    res.Error = $"Не удалось подключиться к «{net.Ssid}» (код {cr}).";
                    return res;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(profPtr);
            }

            res.Ok = true;
            res.CreatedProfile = created;
            return res;
        }
        catch (Exception ex)
        {
            Log.Error("Wi‑Fi: подключение (WLAN API)", ex);
            res.Error = $"Не удалось подключиться к «{net.Ssid}».";
            return res;
        }
        finally
        {
            WlanCloseHandle(h, IntPtr.Zero);
        }
    }

    private static uint DisconnectWorker()
    {
        uint r = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out IntPtr h);
        if (r != 0) return r;
        try
        {
            if (!TryGetInterface(h, out Guid guid, out _, out uint enumErr)) return enumErr;
            return WlanDisconnect(h, ref guid, IntPtr.Zero);
        }
        finally
        {
            WlanCloseHandle(h, IntPtr.Zero);
        }
    }

    private static string BuildProfileXml(WifiNetwork net, string? password)
    {
        string ssid = XmlEscape(net.Ssid);
        string auth, enc, key = "";
        if (!net.Secured || net.IsOwe)
        {
            auth = net.IsOwe ? "OWE" : "open";
            enc = net.IsOwe ? "AES" : "none";
        }
        else
        {
            if (net.AuthAlgorithm == 4) { auth = "WPAPSK"; enc = "AES"; }       // WPA-Personal
            else if (net.IsWpa3) { auth = "WPA3SAE"; enc = "AES"; }              // WPA3-Personal
            else { auth = "WPA2PSK"; enc = "AES"; }                              // WPA2-Personal (и смешанный режим)
            string pw = XmlEscape(password ?? "");
            key = $"<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{pw}</keyMaterial></sharedKey>";
        }
        return "<?xml version=\"1.0\"?>"
            + "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">"
            + $"<name>{ssid}</name>"
            + $"<SSIDConfig><SSID><name>{ssid}</name></SSID><nonBroadcast>false</nonBroadcast></SSIDConfig>"
            + "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode>"
            + "<MSM><security>"
            + $"<authEncryption><authentication>{auth}</authentication><encryption>{enc}</encryption><useOneX>false</useOneX></authEncryption>{key}"
            + "</security></MSM></WLANProfile>";
    }

    private static string XmlEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 16);
        foreach (char c in s)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    // ---------------- обёртки WLAN API ----------------

    private static unsafe bool TryGetInterface(IntPtr h, out Guid guid, out uint state, out uint err)
    {
        guid = Guid.Empty;
        state = StateDisconnected;
        err = 0;
        uint r = WlanEnumInterfaces(h, IntPtr.Zero, out IntPtr pl);
        if (r != 0 || pl == IntPtr.Zero) { err = r != 0 ? r : 1168; return false; }
        try
        {
            var list = (WlanInterfaceInfoList*)pl;
            uint count = Math.Min(list->dwNumberOfItems, 16u);
            if (count == 0) { err = 1168; return false; }
            WlanInterfaceInfo* best = null;
            int bestScore = -1;
            for (uint i = 0; i < count; i++)
            {
                var info = &list->InterfaceInfo + i;
                // предпочитаем подключённый/активный интерфейс, если их несколько
                int score = info->isState == StateConnected ? 3 : info->isState == StateDisconnected ? 2 : info->isState == 0 ? 0 : 1;
                if (score > bestScore) { bestScore = score; best = info; }
            }
            if (best == null) { err = 1168; return false; }
            guid = best->InterfaceGuid;
            state = best->isState;
            return true;
        }
        finally
        {
            WlanFreeMemory(pl);
        }
    }

    private static unsafe string SsidToString(Dot11Ssid* ssid)
    {
        int len = (int)ssid->uSSIDLength;
        if (len <= 0) return "";
        if (len > 32) len = 32;
        byte[] b = new byte[len];
        Marshal.Copy((IntPtr)ssid->ucSSID, b, 0, len);
        return Encoding.UTF8.GetString(b);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Dot11Ssid
    {
        public uint uSSIDLength;
        public fixed byte ucSSID[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WlanInterfaceInfo
    {
        public Guid InterfaceGuid;
        public fixed char strInterfaceDescription[256];
        public uint isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WlanInterfaceInfoList
    {
        public uint dwNumberOfItems;
        public uint dwIndex;
        public WlanInterfaceInfo InterfaceInfo; // первый элемент массива (дальше — по указателю)
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct WlanAvailableNetwork
    {
        public fixed char strProfileName[256];
        public Dot11Ssid dot11Ssid;
        public uint dot11BssType;
        public uint uNumberOfBssids;
        public int bNetworkConnectable;
        public uint wlanNotConnectableReason;
        public uint uNumberOfPhyTypes;
        public fixed uint dot11PhyTypes[8];
        public int bMorePhyTypes;
        public uint wlanSignalQuality;
        public int bSecurityEnabled;
        public uint dot11DefaultAuthAlgorithm;
        public uint dot11DefaultCipherAlgorithm;
        public uint dwFlags;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WlanAvailableNetworkList
    {
        public uint dwNumberOfItems;
        public uint dwIndex;
        public WlanAvailableNetwork Network; // первый элемент массива
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WlanAssociationAttributes
    {
        public Dot11Ssid dot11Ssid;
        public uint dot11BssType;
        public fixed byte dot11Bssid[6];
        public uint dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WlanConnectionAttributes
    {
        public uint isState;
        public uint wlanConnectionMode;
        public fixed char strProfileName[256];
        public WlanAssociationAttributes wlanAssociationAttributes;
        // далее wlanSecurityAttributes (16 байт) — не используются
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanConnectionParameters
    {
        public uint wlanConnectionMode;
        public IntPtr strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public uint dot11BssType;
        public uint dwFlags;
    }

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanScan(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint opCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, out uint pWlanOpcodeValueType);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanConnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, ref WlanConnectionParameters pConnectionParameters, IntPtr pReserved);

    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanDisconnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pReserved);

    [DllImport("wlanapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint WlanSetProfile(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, [MarshalAs(UnmanagedType.LPWStr)] string strProfileXml, IntPtr strAllUserProfileSecurity, [MarshalAs(UnmanagedType.Bool)] bool bOverwrite, out uint pdwReasonCode, IntPtr pReserved);

    [DllImport("wlanapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint WlanDeleteProfile(IntPtr hClientHandle, ref Guid pInterfaceGuid, [MarshalAs(UnmanagedType.LPWStr)] string strProfileName, IntPtr pReserved);
}
