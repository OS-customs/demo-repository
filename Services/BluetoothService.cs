using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace TopIsland.Services;

public enum BtDeviceKind { Generic, Headphones, Phone, Laptop }

/// <summary>Сопряжённое Bluetooth-устройство (объединённая запись Classic + BLE).</summary>
public sealed class BtDevice
{
    public string Id = "";
    public string Name = "";
    public string Address = "";
    public bool IsConnected;
    public bool AepConnected;
    public bool IsAudio;
    public bool IsBleOnly;
    public BtDeviceKind Kind = BtDeviceKind.Generic;
    public Guid ContainerId;
    public int CodMajor;
    public int CodMinor;
    public List<string> AudioFilterIds = new();
}

/// <summary>
/// Сопряжённые Bluetooth-устройства и переключение между ними средствами Windows:
/// список и состояние — через WinRT DeviceInformation / BluetoothAdapter,
/// подключение и отключение аудиоустройств (A2DP / Hands-Free) — через KSPROPSETID_BtAudio
/// ONESHOT_RECONNECT / ONESHOT_DISCONNECT (Core Audio + KS, без прав администратора).
/// Радиомодуль переключается отдельно через ControlCenterService (WinRT Radio).
/// </summary>
public sealed class BluetoothService : IDisposable
{
    private const string PropConnected = "System.Devices.Aep.IsConnected";
    private const string PropAddress = "System.Devices.Aep.DeviceAddress";
    private const string PropContainer = "System.Devices.Aep.ContainerId";
    private const string PropCodMajor = "System.Devices.Aep.Bluetooth.Cod.Major";
    private const string PropCodMinor = "System.Devices.Aep.Bluetooth.Cod.Minor";

    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _timer;
    private bool _disposed;
    private bool _active;
    private bool _btOn;
    private bool _refreshing;
    private DateTime _lastQueryAt = DateTime.MinValue;
    private int _failLogs;

    // текущая операция подключения/отключения устройства
    private bool _busy;
    private string _pendingId = "";
    private string _pendingName = "";
    private bool _pendingConnect;
    private DateTime _pendingDeadline = DateTime.MinValue;

    // последняя ошибка (показывается несколько секунд)
    private string _error = "";
    private string _errorDeviceId = "";
    private DateTime _errorUntil = DateTime.MinValue;

    public List<BtDevice> Devices { get; private set; } = new();
    public string AdapterName { get; private set; } = "";
    public string AdapterAddress { get; private set; } = "";
    public bool ClassicSupported { get; private set; }
    public bool LeSupported { get; private set; }
    public bool HasQueried { get; private set; }
    public bool LastQueryOk { get; private set; }
    public string LastError { get; private set; } = "";

    public bool Busy => _busy;
    public string PendingDeviceId => _busy ? _pendingId : "";
    public string PendingName => _busy ? _pendingName : "";
    public bool PendingIsConnect => _busy && _pendingConnect;
    public string Error => DateTime.UtcNow < _errorUntil ? _error : "";
    public string ErrorDeviceId => DateTime.UtcNow < _errorUntil ? _errorDeviceId : "";

    /// <summary>Обновление списка/состояний (UI-поток).</summary>
    public event Action? Updated;

    public BluetoothService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    // ---------------- публичное API (вызывается с UI-потока) ----------------

    /// <summary>Экран Bluetooth открыт и радиомодуль включён — можно опрашивать устройства.</summary>
    public void SetActive(bool active, bool btOn)
    {
        if (_disposed) return;
        bool changed = _active != active || _btOn != btOn;
        bool becameActive = active && btOn && (!_active || !_btOn);
        _active = active;
        _btOn = btOn;

        if (!btOn)
        {
            if (Devices.Count > 0 || HasQueried || AdapterName.Length > 0 || AdapterAddress.Length > 0 || LastError.Length > 0)
            {
                Devices = new List<BtDevice>();
                AdapterName = "";
                AdapterAddress = "";
                ClassicSupported = false;
                LeSupported = false;
                HasQueried = false;
                LastQueryOk = false;
                LastError = "";
                changed = true;
            }
            if (_busy) CancelPending();
        }

        // Опрашивать устройства заново нужно только в момент открытия экрана или включения радиомодуля,
        // а не на каждый повторный SetActive(true) от периодических обновлений центра управления.
        if (becameActive)
        {
            _lastQueryAt = DateTime.MinValue;
            _ = RefreshAsync();
        }

        if ((active && btOn) || _busy) EnsureTimer(); else StopTimer();
        if (changed) RaiseUpdated();
    }

    /// <summary>Ручное обновление списка (кнопка «Обновить»).</summary>
    public void RequestRefresh()
    {
        if (_disposed) return;
        _lastQueryAt = DateTime.MinValue;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_disposed || _refreshing) return;
        if (!_btOn && !_busy) return;
        _refreshing = true;
        _lastQueryAt = DateTime.UtcNow;
        try
        {
            QueryResult res = await Task.Run(async () => await QueryWorkerAsync());
            if (_disposed) return;
            if (!_btOn && !_busy) return; // радиомодуль выключили, пока шёл опрос — устаревший результат не применяем
            ApplyQuery(res);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            HasQueried = true;
            if (_failLogs++ < 5) Log.Error("Bluetooth: обновление списка", ex);
            EvaluatePending(DateTime.UtcNow);
            RaiseUpdated();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Подключиться к сопряжённому аудиоустройству (A2DP / Hands-Free).</summary>
    public async Task ConnectAsync(BtDevice dev)
    {
        if (_disposed || _busy || dev == null) return;
        if (!dev.IsAudio)
        {
            SetError("Подключение этого устройства недоступно из острова — используйте параметры Windows.", dev.Id);
            RaiseUpdated();
            return;
        }
        if (!_btOn)
        {
            SetError("Bluetooth выключен — включите его переключателем выше.", dev.Id);
            RaiseUpdated();
            return;
        }
        if (dev.IsConnected) return;

        _error = "";
        _errorDeviceId = "";
        _errorUntil = DateTime.MinValue;
        _busy = true;
        _pendingId = dev.Id;
        _pendingName = dev.Name;
        _pendingConnect = true;
        _pendingDeadline = DateTime.UtcNow.AddSeconds(12);
        EnsureTimer();
        RaiseUpdated();

        try
        {
            BtAudioNative.OneShotResult res = await Task.Run(() => BtAudioNative.SendOneShot(dev.AudioFilterIds, true));
            if (_disposed) return;
            if (!res.Ok)
            {
                Log.Info($"Bluetooth: подключение «{dev.Name}» отклонено Windows ({res.Errors})");
                FailPending($"Не удалось подключиться к «{dev.Name}». Убедитесь, что устройство включено и находится рядом.", dev.Id);
                return;
            }
            Log.Info($"Bluetooth: запрос подключения к «{dev.Name}» принят ({res.Succeeded}/{res.Total})");
            _lastQueryAt = DateTime.UtcNow.AddSeconds(-10);
            _ = RefreshAsync();
            RaiseUpdated();
        }
        catch (Exception ex)
        {
            Log.Error("Bluetooth: подключение", ex);
            FailPending($"Не удалось подключиться к «{dev.Name}».", dev.Id);
        }
    }

    /// <summary>Отключить сопряжённое аудиоустройство.</summary>
    public async Task DisconnectAsync(BtDevice dev)
    {
        if (_disposed || _busy || dev == null) return;
        if (!dev.IsAudio) return;
        if (!_btOn)
        {
            SetError("Bluetooth выключен — включите его переключателем выше.", dev.Id);
            RaiseUpdated();
            return;
        }
        if (!dev.IsConnected) return;

        _error = "";
        _errorDeviceId = "";
        _errorUntil = DateTime.MinValue;
        _busy = true;
        _pendingId = dev.Id;
        _pendingName = dev.Name;
        _pendingConnect = false;
        _pendingDeadline = DateTime.UtcNow.AddSeconds(7);
        EnsureTimer();
        RaiseUpdated();

        try
        {
            BtAudioNative.OneShotResult res = await Task.Run(() => BtAudioNative.SendOneShot(dev.AudioFilterIds, false));
            if (_disposed) return;
            if (!res.Ok)
            {
                Log.Info($"Bluetooth: отключение «{dev.Name}» отклонено Windows ({res.Errors})");
                FailPending($"Не удалось отключить «{dev.Name}».", dev.Id);
                return;
            }
            Log.Info($"Bluetooth: запрос отключения «{dev.Name}» принят ({res.Succeeded}/{res.Total})");
            _lastQueryAt = DateTime.UtcNow.AddSeconds(-10);
            _ = RefreshAsync();
            RaiseUpdated();
        }
        catch (Exception ex)
        {
            Log.Error("Bluetooth: отключение", ex);
            FailPending($"Не удалось отключить «{dev.Name}».", dev.Id);
        }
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
        if (!_active || !_btOn)
        {
            if (!_busy) { StopTimer(); return; }
        }
        double interval = _busy ? 0.65 : 2.5;
        if ((DateTime.UtcNow - _lastQueryAt).TotalSeconds < interval) return;
        _ = RefreshAsync();
    }

    private void ApplyQuery(QueryResult res)
    {
        DateTime now = DateTime.UtcNow;
        HasQueried = true;
        LastQueryOk = res.Ok;
        if (!res.Ok)
        {
            LastError = res.Error;
            if (_failLogs++ < 5) Log.Error("Bluetooth: список устройств — " + res.Error);
            EvaluatePending(now);
            RaiseUpdated();
            return;
        }

        LastError = "";
        Devices = res.Devices;
        AdapterName = res.AdapterName;
        AdapterAddress = res.AdapterAddress;
        ClassicSupported = res.ClassicSupported;
        LeSupported = res.LeSupported;

        EvaluatePending(now);
        RaiseUpdated();
    }

    private void EvaluatePending(DateTime now)
    {
        if (!_busy || _pendingDeadline == DateTime.MinValue) return;

        var target = Devices.FirstOrDefault(d => d.Id == _pendingId);
        if (target == null && LastQueryOk)
        {
            FailPending($"Устройство «{_pendingName}» больше не найдено среди сопряжённых.", _pendingId);
            return;
        }

        if (target != null && _pendingConnect && target.IsConnected)
        {
            string id = target.Id;
            Log.Info($"Bluetooth: устройство «{target.Name}» подключено");
            _busy = false;
            ClearPending();
            _lastQueryAt = DateTime.UtcNow.AddSeconds(-10);
            // Переключение: после успешного подключения нового аудиоустройства отключаем предыдущее.
            var others = Devices.Where(d => d.IsAudio && d.IsConnected && d.Id != id).ToList();
            if (others.Count > 0) _ = DisconnectOthersAsync(others);
            return;
        }

        if (target != null && !_pendingConnect && !target.IsConnected)
        {
            Log.Info($"Bluetooth: устройство «{target.Name}» отключено");
            _busy = false;
            ClearPending();
            _lastQueryAt = DateTime.UtcNow.AddSeconds(-10);
            return;
        }

        if (now >= _pendingDeadline)
        {
            string name = _pendingName;
            string id = _pendingId;
            bool wasConnect = _pendingConnect;
            _busy = false;
            ClearPending();
            SetError(wasConnect
                ? $"Не удалось подключиться к «{name}». Устройство не отвечает — проверьте, что оно включено и находится рядом."
                : $"Не удалось отключить «{name}».", id);
            Log.Info($"Bluetooth: таймаут {(wasConnect ? "подключения" : "отключения")} — «{name}»");
        }
    }

    private async Task DisconnectOthersAsync(List<BtDevice> others)
    {
        try
        {
            var snapshot = others.Select(d => (d.Name, Filters: d.AudioFilterIds.ToList())).ToList();
            var results = await Task.Run(() => snapshot.Select(x => (x.Name, Res: BtAudioNative.SendOneShot(x.Filters, false))).ToList());
            if (_disposed) return;
            foreach (var r in results)
                Log.Info($"Bluetooth: переключение — отключение «{r.Name}»: {(r.Res.Ok ? "принято" : "отклонено (" + r.Res.Errors + ")")}");
            _lastQueryAt = DateTime.UtcNow.AddSeconds(-10);
        }
        catch (Exception ex) { Log.Error("Bluetooth: переключение устройств", ex); }
    }

    private void FailPending(string message, string deviceId = "")
    {
        if (!_busy) return;
        _busy = false;
        ClearPending();
        SetError(message, deviceId);
        RaiseUpdated();
    }

    private void CancelPending()
    {
        _busy = false;
        ClearPending();
    }

    private void ClearPending()
    {
        _pendingId = "";
        _pendingName = "";
        _pendingConnect = false;
        _pendingDeadline = DateTime.MinValue;
    }

    private void SetError(string message, string deviceId = "")
    {
        _error = message ?? "";
        _errorDeviceId = deviceId ?? "";
        _errorUntil = DateTime.UtcNow.AddSeconds(12);
    }

    private void RaiseUpdated()
    {
        if (_disposed) return;
        try { Updated?.Invoke(); } catch (Exception ex) { Log.Error("Bluetooth: Updated", ex); }
    }

    // ---------------- рабочий поток: перечисление устройств ----------------

    private sealed class QueryResult
    {
        public bool Ok;
        public string Error = "";
        public List<BtDevice> Devices = new();
        public string AdapterName = "";
        public string AdapterAddress = "";
        public bool ClassicSupported;
        public bool LeSupported;
    }

    private static async Task<QueryResult> QueryWorkerAsync()
    {
        var res = new QueryResult();
        var devices = new List<BtDevice>();
        string[] props = { PropConnected, PropAddress, PropContainer, PropCodMajor, PropCodMinor };

        try
        {
            var classic = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true), props, DeviceInformationKind.AssociationEndpoint);
            var seenContainers = new HashSet<Guid>();
            var seenAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var di in classic)
            {
                var d = MakeDevice(di, bleOnly: false);
                if (d == null) continue;
                devices.Add(d);
                if (d.ContainerId != Guid.Empty) seenContainers.Add(d.ContainerId);
                if (d.Address.Length > 0) seenAddresses.Add(d.Address);
            }

            // BLE-записи тех же устройств (совпадает container id или адрес) не дублируем.
            try
            {
                var ble = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), props, DeviceInformationKind.AssociationEndpoint);
                foreach (var di in ble)
                {
                    var d = MakeDevice(di, bleOnly: true);
                    if (d == null) continue;
                    if (d.ContainerId != Guid.Empty && seenContainers.Contains(d.ContainerId)) continue;
                    if (d.Address.Length > 0 && seenAddresses.Contains(d.Address)) continue;
                    if (d.ContainerId != Guid.Empty) seenContainers.Add(d.ContainerId);
                    if (d.Address.Length > 0) seenAddresses.Add(d.Address);
                    devices.Add(d);
                }
            }
            catch (Exception ex) { Log.Info("Bluetooth: перечисление BLE-устройств — " + ex.Message); }
        }
        catch (Exception ex)
        {
            res.Ok = false;
            res.Error = ex.Message;
            return res;
        }

        // Аудиоэндпоинты Bluetooth (A2DP / Hands-Free): привязка к устройствам по container id.
        try
        {
            var eps = BtAudioNative.GetEndpoints();
            var byContainer = new Dictionary<Guid, BtDevice>();
            foreach (var d in devices)
                if (d.ContainerId != Guid.Empty) byContainer[d.ContainerId] = d;

            var filters = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ep in eps)
            {
                if (ep.ContainerId == null || !byContainer.TryGetValue(ep.ContainerId.Value, out var dev)) continue;
                if (!filters.TryGetValue(dev.Id, out var fl)) { fl = new List<string>(); filters[dev.Id] = fl; }
                if (!fl.Contains(ep.FilterId, StringComparer.OrdinalIgnoreCase)) fl.Add(ep.FilterId);
                if (ep.IsActive) active.Add(dev.Id);
            }
            foreach (var d in devices)
            {
                // Подключать через KSPROPSETID_BtAudio имеет смысл только аудиоустройства (CoD Audio/Video)
                // и устройства с неизвестным классом, у которых есть Bluetooth-аудиоэндпоинты.
                // Ноутбук/ПК с A2DP-эндпоинтами (CoD Computer) так не подключаем — для него нужны параметры Windows.
                if (filters.TryGetValue(d.Id, out var fl))
                {
                    d.AudioFilterIds = fl;
                    d.IsAudio = !d.IsBleOnly && (d.CodMajor == 4 || d.CodMajor == 0);
                }
                d.IsConnected = d.IsAudio ? active.Contains(d.Id) : d.AepConnected;
                d.Kind = ClassifyKind(d);
            }
        }
        catch (Exception ex)
        {
            Log.Info("Bluetooth: аудиоэндпоинты — " + ex.Message);
            foreach (var d in devices) { d.IsConnected = d.AepConnected; d.Kind = ClassifyKind(d); }
        }

        res.Devices = devices
            .OrderByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.IsAudio)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // Адаптер: адрес и поддерживаемые режимы.
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter != null)
            {
                res.AdapterAddress = FormatBtAddress(adapter.BluetoothAddress);
                res.ClassicSupported = adapter.IsClassicSupported;
                res.LeSupported = adapter.IsLowEnergySupported;
            }
        }
        catch (Exception ex) { Log.Info("Bluetooth: адаптер — " + ex.Message); }

        // Имя адаптера из PnP (экземпляр устройства берём у BluetoothAdapter).
        try
        {
            var adapters = await DeviceInformation.FindAllAsync(BluetoothAdapter.GetDeviceSelector());
            foreach (var a in adapters)
            {
                if (a.Properties.TryGetValue("System.Devices.DeviceInstanceId", out var v) && v is string inst && inst.Length > 0)
                {
                    string name = ReadAdapterName(inst);
                    if (name.Length > 0) { res.AdapterName = name; break; }
                }
            }
        }
        catch (Exception ex) { Log.Info("Bluetooth: имя адаптера — " + ex.Message); }

        res.Ok = true;
        return res;
    }

    private static BtDevice? MakeDevice(DeviceInformation di, bool bleOnly)
    {
        try
        {
            if (di == null) return null;
            string name = (di.Name ?? "").Trim();
            string addr = ReadStringProp(di, PropAddress);
            if (name.Length == 0) name = addr.Length > 0 ? addr : "Устройство";
            var d = new BtDevice
            {
                Id = di.Id,
                Name = name,
                Address = FormatBtAddress(addr),
                IsBleOnly = bleOnly,
                ContainerId = ReadGuidProp(di, PropContainer),
                AepConnected = ReadBoolProp(di, PropConnected),
                CodMajor = ReadIntProp(di, PropCodMajor),
                CodMinor = ReadIntProp(di, PropCodMinor),
            };
            return d;
        }
        catch { return null; }
    }

    private static BtDeviceKind ClassifyKind(BtDevice d)
    {
        if (d.IsBleOnly) return BtDeviceKind.Generic;
        return d.CodMajor switch
        {
            4 => BtDeviceKind.Headphones, // Audio/Video (наушники, гарнитуры, колонки)
            2 => BtDeviceKind.Phone,      // Phone
            1 => BtDeviceKind.Laptop,     // Computer (ноутбук / ПК)
            _ => d.IsAudio ? BtDeviceKind.Headphones : BtDeviceKind.Generic,
        };
    }

    private static bool ReadBoolProp(DeviceInformation di, string key) =>
        di.Properties.TryGetValue(key, out var v) && v is bool b && b;

    private static string ReadStringProp(DeviceInformation di, string key) =>
        di.Properties.TryGetValue(key, out var v) && v is string s ? s.Trim() : "";

    private static Guid ReadGuidProp(DeviceInformation di, string key) =>
        di.Properties.TryGetValue(key, out var v) && v is Guid g ? g : Guid.Empty;

    private static int ReadIntProp(DeviceInformation di, string key)
    {
        try
        {
            if (!di.Properties.TryGetValue(key, out var v) || v == null) return 0;
            return Convert.ToInt32(v, CultureInfo.InvariantCulture);
        }
        catch { return 0; }
    }

    /// <summary>Приводит MAC-адрес к виду «48:73:CB:E3:89:D8».</summary>
    private static string FormatBtAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().Replace('-', ':').ToUpperInvariant();
        if (!s.Contains(':') && s.Length == 12)
        {
            var sb = new System.Text.StringBuilder(17);
            for (int i = 0; i < 12; i += 2)
            {
                if (i > 0) sb.Append(':');
                sb.Append(s, i, 2);
            }
            return sb.ToString();
        }
        return s;
    }

    private static string FormatBtAddress(ulong value)
    {
        if (value == 0) return "";
        // BluetoothAddress — 48-битный адрес в младших 6 байтах, младший байт — первый в памяти.
        var raw = BitConverter.GetBytes(value);
        var bytes = new byte[6];
        Array.Copy(raw, bytes, 6);
        Array.Reverse(bytes);
        return string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    /// <summary>Дружественное имя Bluetooth-адаптера из ветки Enum (FriendlyName / DeviceDesc).</summary>
    private static string ReadAdapterName(string instanceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId);
            if (key == null) return "";
            string? friendly = key.GetValue("FriendlyName") as string;
            if (!string.IsNullOrWhiteSpace(friendly)) return friendly.Trim();
            string? desc = key.GetValue("DeviceDesc") as string;
            if (!string.IsNullOrWhiteSpace(desc))
            {
                int i = desc.LastIndexOf(';');
                string name = (i >= 0 ? desc.Substring(i + 1) : desc).Trim();
                if (name.Length > 0) return name;
            }
        }
        catch { }
        return "";
    }
}
