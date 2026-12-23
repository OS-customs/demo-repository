using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace TopIsland.Services;

public enum PowerMode { Saver = 0, Balanced = 1, Performance = 2 }

/// <summary>
/// Центр управления: громкость, яркость, Wi‑Fi, Bluetooth, авиарежим, режим питания, блокировка.
/// Все операции — стандартные средства Windows, без административных прав и без драйверов вендора.
/// </summary>
public sealed class ControlCenterService : IDisposable
{
    private static readonly Guid GuidSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid GuidBalanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid GuidPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _timer;
    private bool _refreshing;
    private bool _radioInit;
    private bool _initializing;
    private DateTime _radioRetryAt = DateTime.MinValue;
    private int _failLogs;

    private Radio? _wifi;
    private Radio? _bt;
    private RadioAccessStatus _radioAccess = RadioAccessStatus.Unspecified;

    private object? _wmiService;
    private object? _wmiMethods;
    private bool _wmiInit;
    private DateTime _wmiRetryAt = DateTime.MinValue;
    private DateTime _brightnessReadAt = DateTime.MinValue;
    private bool _fast;
    private string _lastEmitSig = "";

    public bool WifiKnown { get; private set; }
    public bool BluetoothKnown { get; private set; }
    public bool WifiOn { get; private set; }
    public bool BluetoothOn { get; private set; }
    public string WifiName { get; private set; } = "";
    public bool RadioBusy { get; private set; }
    public bool RadioReady => _radioInit;
    public bool WifiAvailable => _radioInit && _wifi != null;
    public bool BluetoothAvailable => _radioInit && _bt != null;

    public bool BrightnessSupported { get; private set; }
    public int Brightness { get; private set; } = 100;
    public PowerMode ActivePower { get; private set; } = PowerMode.Balanced;
    public bool PowerSupported { get; private set; } = true;

    public event Action? Updated;

    public ControlCenterService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        // В покое (карточка закрыта) состояние запрашивается редко; при открытой вкладке «Центр управления»
        // и после действий пользователя — чаще, через SetFast(true).
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(_fast ? 1200 : 4000) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    /// <summary>Ускоренный опрос, пока открыт центр управления (плитки, яркость, Wi‑Fi/Bluetooth).</summary>
    public void SetFast(bool fast)
    {
        if (_fast == fast) return;
        _fast = fast;
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(fast ? 1200 : 4000);
            _timer.Start();
        }
        if (fast) _ = RefreshAsync();
    }

    public async Task RefreshAsync(bool forceBrightness = false)
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            await EnsureRadiosAsync();
            if (_radioInit)
            {
                if (_wifi != null)
                {
                    WifiOn = _wifi.State == RadioState.On;
                    WifiKnown = true;
                }
                if (_bt != null)
                {
                    BluetoothOn = _bt.State == RadioState.On;
                    BluetoothKnown = true;
                }
                WifiName = "";
                if (WifiOn)
                {
                    try
                    {
                        var p = NetworkInformation.GetInternetConnectionProfile();
                        if (p != null && p.IsWlanConnectionProfile) WifiName = p.ProfileName ?? "";
                    }
                    catch { }
                }
            }

            ReadPowerScheme();

            // Яркость (WMI/COM) читаем только когда открыт центр управления или по явному запросу.
            if (forceBrightness || (_fast && (DateTime.UtcNow - _brightnessReadAt).TotalSeconds >= (BrightnessSupported ? 4.0 : 15.0)))
            {
                ReadBrightness();
            }

            string sig = $"{WifiKnown}|{WifiOn}|{BluetoothKnown}|{BluetoothOn}|{WifiName}|{WifiAvailable}|{BluetoothAvailable}|{RadioBusy}|{BrightnessSupported}|{Brightness}|{ActivePower}|{PowerSupported}";
            if (sig != _lastEmitSig)
            {
                _lastEmitSig = sig;
                Updated?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (_failLogs++ < 3) Log.Error("Центр управления: обновление", ex);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task EnsureRadiosAsync()
    {
        if (_radioInit || _initializing || DateTime.UtcNow < _radioRetryAt) return;
        _initializing = true;
        try
        {
            _radioAccess = await Radio.RequestAccessAsync();
            if (_radioAccess != RadioAccessStatus.Allowed)
            {
                // Отказ в доступе не исправится сам по себе — не дёргаем запрос каждую секунду.
                Log.Info("Центр управления: доступ к радиомодулям не разрешён (" + _radioAccess + ")");
                _radioInit = true;
                return;
            }
            var list = await Radio.GetRadiosAsync();
            _wifi = list.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            _bt = list.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            _radioInit = true;
            _radioRetryAt = DateTime.MinValue;
        }
        catch (Exception ex)
        {
            // Транзиентная ошибка WinRT не должна навсегда лишать центр управления радиомодулей:
            // оставляем _radioInit = false и повторяем попытку с небольшой задержкой.
            _radioRetryAt = DateTime.UtcNow.AddSeconds(5);
            if (_failLogs++ < 3) Log.Error("Центр управления: радиомодули", ex);
        }
        finally
        {
            _initializing = false;
        }
    }

    public async Task ToggleWifiAsync() => await SetRadioAsync(isWifi: true);

    public async Task ToggleBluetoothAsync() => await SetRadioAsync(isWifi: false);

    private async Task SetRadioAsync(bool isWifi)
    {
        if (RadioBusy) return;
        // Радиомодуль ищем уже после EnsureRadiosAsync: на старте _wifi/_bt ещё могут быть null.
        if (!_radioInit) await EnsureRadiosAsync();
        var radio = isWifi ? _wifi : _bt;
        if (radio == null) return;
        RadioBusy = true;
        try
        {
            bool on = radio.State == RadioState.On;
            var target = on ? RadioState.Off : RadioState.On;
            var res = await radio.SetStateAsync(target);
            if (res != RadioAccessStatus.Allowed) Log.Info($"Центр управления: {(isWifi ? "Wi-Fi" : "Bluetooth")} — состояние не изменено ({res})");
        }
        catch (Exception ex) { Log.Error("Центр управления: переключение радио", ex); }
        finally
        {
            RadioBusy = false;
            _brightnessReadAt = DateTime.MinValue;
        }
        await RefreshAsync();
    }

    public async Task ToggleAirplaneAsync()
    {
        if (RadioBusy) return;
        if (!_radioInit) await EnsureRadiosAsync();
        if (_wifi == null && _bt == null) return;
        bool bothOff = (_wifi == null || _wifi.State != RadioState.On) && (_bt == null || _bt.State != RadioState.On);
        RadioBusy = true;
        try
        {
            var target = bothOff ? RadioState.On : RadioState.Off;
            if (_bt != null) { try { await _bt.SetStateAsync(target); } catch (Exception ex) { Log.Error("Центр управления: Bluetooth (авиарежим)", ex); } }
            if (_wifi != null) { try { await _wifi.SetStateAsync(target); } catch (Exception ex) { Log.Error("Центр управления: Wi-Fi (авиарежим)", ex); } }
        }
        finally
        {
            RadioBusy = false;
            _brightnessReadAt = DateTime.MinValue;
        }
        await RefreshAsync();
    }

    // ---------------- Яркость (WMI root\WMI, COM без внешних зависимостей) ----------------

    private void EnsureWmi()
    {
        if (_wmiInit || DateTime.UtcNow < _wmiRetryAt) return;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType == null) { _wmiRetryAt = DateTime.UtcNow.AddSeconds(15); return; }
            object locator = Activator.CreateInstance(locatorType)!;
            object? svc = locatorType.InvokeMember("ConnectServer", BindingFlags.InvokeMethod, null, locator, new object?[] { ".", "root\\WMI" });
            if (svc == null) { _wmiRetryAt = DateTime.UtcNow.AddSeconds(15); return; }
            object? qm = svc.GetType().InvokeMember("ExecQuery", BindingFlags.InvokeMethod, null, svc, new object[] { "SELECT * FROM WmiMonitorBrightnessMethods" });
            if (qm == null) { _wmiRetryAt = DateTime.UtcNow.AddSeconds(15); return; }
            int count = Convert.ToInt32(qm.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, qm, null));
            if (count <= 0) { _wmiRetryAt = DateTime.UtcNow.AddSeconds(15); return; }
            _wmiService = svc;
            _wmiMethods = qm.GetType().InvokeMember("ItemIndex", BindingFlags.InvokeMethod, null, qm, new object[] { 0 });
            _wmiInit = true;
            _wmiRetryAt = DateTime.MinValue;
        }
        catch (Exception ex)
        {
            _wmiInit = false;
            _wmiRetryAt = DateTime.UtcNow.AddSeconds(15);
            if (_failLogs++ < 3) Log.Error("Центр управления: WMI яркости", ex);
        }
    }

    private void ReadBrightness()
    {
        _brightnessReadAt = DateTime.UtcNow;
        try
        {
            EnsureWmi();
            if (!_wmiInit || _wmiService == null) { BrightnessSupported = false; return; }
            object? q = _wmiService.GetType().InvokeMember("ExecQuery", BindingFlags.InvokeMethod, null, _wmiService, new object[] { "SELECT CurrentBrightness FROM WmiMonitorBrightness" });
            if (q == null) { BrightnessSupported = false; return; }
            int count = Convert.ToInt32(q.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, q, null));
            if (count <= 0) { BrightnessSupported = false; return; }
            object item = q.GetType().InvokeMember("ItemIndex", BindingFlags.InvokeMethod, null, q, new object[] { 0 })!;
            object cur = item.GetType().InvokeMember("CurrentBrightness", BindingFlags.GetProperty, null, item, null)!;
            Brightness = Math.Clamp(Convert.ToInt32(cur), 0, 100);
            BrightnessSupported = true;
        }
        catch (Exception ex)
        {
            BrightnessSupported = false;
            if (_failLogs++ < 3) Log.Error("Центр управления: чтение яркости", ex);
        }
    }

    public void SetBrightness(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        Brightness = percent;
        try
        {
            EnsureWmi();
            if (!_wmiInit || _wmiMethods == null) return;
            _wmiMethods.GetType().InvokeMember("WmiSetBrightness", BindingFlags.InvokeMethod, null, _wmiMethods, new object[] { 1, (byte)percent });
        }
        catch (Exception ex)
        {
            if (_failLogs++ < 3) Log.Error("Центр управления: установка яркости", ex);
        }
    }

    // ---------------- Режим питания ----------------

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private void ReadPowerScheme()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) { PowerSupported = false; return; }
            var g = Marshal.PtrToStructure<Guid>(p);
            LocalFree(p);
            PowerSupported = true;
            if (g == GuidSaver) ActivePower = PowerMode.Saver;
            else if (g == GuidPerformance) ActivePower = PowerMode.Performance;
            else ActivePower = PowerMode.Balanced;
        }
        catch { PowerSupported = false; }
    }

    public void SetPowerMode(PowerMode mode)
    {
        try
        {
            var g = mode switch
            {
                PowerMode.Saver => GuidSaver,
                PowerMode.Performance => GuidPerformance,
                _ => GuidBalanced,
            };
            uint r = PowerSetActiveScheme(IntPtr.Zero, ref g);
            if (r == 0 && ActivePower != mode)
            {
                ActivePower = mode;
                _lastEmitSig = "";
                Updated?.Invoke();
            }
        }
        catch (Exception ex) { Log.Error("Центр управления: режим питания", ex); }
    }

    [DllImport("user32.dll", EntryPoint = "LockWorkStation")]
    private static extern bool LockWorkStationNative();

    public void LockWorkStation()
    {
        try { LockWorkStationNative(); } catch (Exception ex) { Log.Error("Центр управления: блокировка", ex); }
    }

    public void Dispose()
    {
        try { _timer?.Stop(); } catch { }
    }
}
