using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TopIsland.Services;

public sealed class StatsService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _timer;
    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _hasPrev;
    private int _tick;
    private double _diskPercent, _diskUsedGb, _diskTotalGb;
    private int _pingBusy;

    // GPU: НЕ вызываем nvml.dll из процесса — на этой машине его вызовы роняли приложение
    // с access violation после выхода из сна/гибернации будильника. Используем безопасные
    // счётчики производительности Windows (PDH), а температуру и резервные данные берём из CCU MECHREVO.
    private IntPtr _gpuQuery, _gpuEngineCounter, _gpuMemCounter;
    private bool _gpuTried, _gpuOk, _gpuMemOk, _ccuGpuSeen;
    private DateTime _nextGpuTry = DateTime.MinValue;
    private string _gpuName = "";
    private double _gpuMemTotalMb;
    private double _ccuGpuUtil;
    private IntPtr _gpuEngineBuf, _gpuMemBuf;
    private int _gpuEngineBufCap, _gpuMemBufCap;
    private readonly Dictionary<int, bool> _pidIgnored = new();

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    /// <summary>Снимок CCU MECHREVO (температура GPU; резервный источник загрузки GPU, если PDH недоступен).</summary>
    public Func<CcuSnapshot>? CcuProvider { get; set; }

    public StatsSnapshot Current { get; private set; } = new();
    public event Action? Updated;

    public StatsService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), _dispatcher);
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        try
        {
            UpdateCpu();
            UpdateMemory();
            if (_tick % 15 == 0) UpdateDisk();
            UpdateBattery();
            UpdateGpu();
            _tick++;
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Статистика ПК", ex);
        }
    }

    private void UpdateCpu()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user)) return;
        ulong i = idle.ToU64(), k = kernel.ToU64(), u = user.ToU64();
        if (_hasPrev)
        {
            ulong di = i - _prevIdle, dk = k - _prevKernel, du = u - _prevUser;
            ulong total = dk + du;
            if (total > 0)
                Current.Cpu = Math.Clamp((1.0 - (double)di / total) * 100.0, 0, 100);
        }
        _prevIdle = i; _prevKernel = k; _prevUser = u; _hasPrev = true;
    }

    private void UpdateMemory()
    {
        var m = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref m)) return;
        double totalGb = m.ullTotalPhys / 1073741824.0;
        Current.RamTotalGb = totalGb;
        Current.RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
        Current.RamPercent = m.dwMemoryLoad;
    }

    private void UpdateDisk()
    {
        try
        {
            var d = new DriveInfo("C");
            if (!d.IsReady) return;
            _diskTotalGb = d.TotalSize / 1073741824.0;
            double free = d.AvailableFreeSpace / 1073741824.0;
            _diskUsedGb = _diskTotalGb - free;
            _diskPercent = _diskTotalGb > 0 ? _diskUsedGb / _diskTotalGb * 100.0 : 0;
            Current.DiskPercent = _diskPercent;
            Current.DiskUsedGb = _diskUsedGb;
            Current.DiskTotalGb = _diskTotalGb;
        }
        catch { }
    }

    private void UpdateBattery()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var p)) return;
        bool noBattery = (p.BatteryFlag & 128) != 0 || p.BatteryFlag == 255;
        Current.HasBattery = !noBattery && p.BatteryLifePercent <= 100;
        Current.BatteryPercent = p.BatteryLifePercent <= 100 ? p.BatteryLifePercent : 0;
        Current.OnAc = p.ACLineStatus == 1;
    }

    // ---------------- GPU (PDH + CCU) ----------------

    /// <summary>Читает название дискретного адаптера и объём видеопамяти из реестра (безопасно, без драйверных вызовов).</summary>
    private void ReadAdapterInfo()
    {
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (baseKey == null) return;
            string bestName = "";
            double bestVram = 0;
            foreach (var sub in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var k = baseKey.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is not string desc || desc.Length == 0) continue;
                    double vram = k.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        int i => i,
                        uint u => u,
                        _ => 0,
                    };
                    // Адаптер с наибольшей собственной видеопамятью — это дискретная видеокарта,
                    // а не виртуальный монитор/базовый адаптер/встроенная графика.
                    if (vram > bestVram) { bestVram = vram; bestName = desc; }
                }
                catch { }
            }
            if (bestName.Length > 0) _gpuName = bestName;
            if (bestVram > 0) _gpuMemTotalMb = bestVram / 1048576.0;
        }
        catch { }
    }

    private void InitGpu()
    {
        _gpuTried = true;
        _nextGpuTry = DateTime.UtcNow.AddSeconds(30);
        if (_gpuName.Length == 0) ReadAdapterInfo();
        try
        {
            CloseGpuQuery();
            if (Pdh.PdhOpenQueryW(null, IntPtr.Zero, out _gpuQuery) != 0) { _gpuQuery = IntPtr.Zero; return; }
            bool okEngine = Pdh.PdhAddEnglishCounterW(_gpuQuery, @"\GPU Engine(*engtype_3D*)\Utilization Percentage", IntPtr.Zero, out _gpuEngineCounter) == 0;
            _gpuMemOk = Pdh.PdhAddEnglishCounterW(_gpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuMemCounter) == 0;
            if (!okEngine || Pdh.PdhCollectQueryData(_gpuQuery) != 0)
            {
                CloseGpuQuery();
                return;
            }
            _gpuOk = true;
        }
        catch
        {
            CloseGpuQuery();
        }
    }

    private void CloseGpuQuery()
    {
        if (_gpuQuery != IntPtr.Zero)
        {
            try { Pdh.PdhCloseQuery(_gpuQuery); } catch { }
            _gpuQuery = IntPtr.Zero;
        }
        _gpuEngineCounter = IntPtr.Zero;
        _gpuMemCounter = IntPtr.Zero;
        _gpuOk = false;
        _gpuMemOk = false;
        if (_gpuEngineBuf != IntPtr.Zero) { try { Marshal.FreeHGlobal(_gpuEngineBuf); } catch { } _gpuEngineBuf = IntPtr.Zero; _gpuEngineBufCap = 0; }
        if (_gpuMemBuf != IntPtr.Zero) { try { Marshal.FreeHGlobal(_gpuMemBuf); } catch { } _gpuMemBuf = IntPtr.Zero; _gpuMemBufCap = 0; }
        _pidIgnored.Clear();
    }

    private void UpdateGpu()
    {
        if (!_gpuTried || (!_gpuOk && DateTime.UtcNow >= _nextGpuTry)) InitGpu();
        CcuSnapshot? cs = null;
        try { cs = CcuProvider?.Invoke(); } catch { }
        if (cs != null && cs.HasGpu)
        {
            _ccuGpuSeen = true;
            _ccuGpuUtil = Math.Clamp(cs.GpuUsage, 0, 100);
            if (cs.GpuTemp > 0.5) Current.GpuTemp = cs.GpuTemp;
        }
        if (Current.GpuName.Length == 0)
        {
            if (_gpuName.Length > 0) Current.GpuName = _gpuName;
            else if (cs != null && cs.HasHardware && !string.IsNullOrWhiteSpace(cs.GraphicInfo)) Current.GpuName = cs.GraphicInfo.Trim();
        }
        if (_gpuOk)
        {
            try
            {
                if (Pdh.PdhCollectQueryData(_gpuQuery) == 0)
                {
                    if (ReadEngineUtil(out double util)) Current.GpuUtil = Math.Clamp(util, 0, 100);
                    if (_gpuMemOk && ReadDedicatedMem(out double usedMb))
                    {
                        Current.GpuMemUsedMb = _gpuMemTotalMb > 0 ? Math.Min(usedMb, _gpuMemTotalMb) : usedMb;
                        Current.GpuMemTotalMb = _gpuMemTotalMb;
                    }
                }
            }
            catch { }
            Current.HasGpu = true;
        }
        else if (_ccuGpuSeen)
        {
            Current.GpuUtil = _ccuGpuUtil;
            Current.HasGpu = true;
        }
        else
        {
            Current.HasGpu = false;
        }
    }

    private bool ReadEngineUtil(out double util)
    {
        util = 0;
        if (FillArray(_gpuEngineCounter, ref _gpuEngineBuf, ref _gpuEngineBufCap, out int count) != 0) return false;
        int itemSize = Marshal.SizeOf<PdhItem>();
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<PdhItem>(_gpuEngineBuf + i * itemSize);
            if (item.Value.CStatus > 1) continue;
            double v = item.Value.DoubleValue;
            if (v <= 0.05) continue;
            string? name = Marshal.PtrToStringUni(item.Name);
            if (name == null || !TryParseInstancePid(name, out int pid)) continue;
            // Композитор рабочего стола (dwm), оболочка и системные процессы не должны
            // выглядеть как «игра» и завышать загрузку GPU в пилюле/кольце.
            if (IsIgnoredPid(pid)) continue;
            sum += v;
        }
        util = sum;
        return true;
    }

    private bool ReadDedicatedMem(out double usedMb)
    {
        usedMb = 0;
        if (FillArray(_gpuMemCounter, ref _gpuMemBuf, ref _gpuMemBufCap, out int count) != 0) return false;
        int itemSize = Marshal.SizeOf<PdhItem>();
        double maxBytes = 0;
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<PdhItem>(_gpuMemBuf + i * itemSize);
            if (item.Value.CStatus > 1) continue;
            if (item.Value.DoubleValue > maxBytes) maxBytes = item.Value.DoubleValue;
        }
        usedMb = maxBytes / 1048576.0;
        return true;
    }

    private static uint FillArray(IntPtr counter, ref IntPtr buf, ref int cap, out int count)
    {
        count = 0;
        if (counter == IntPtr.Zero) return 1;
        uint size = 0, n = 0;
        uint r = Pdh.PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref n, IntPtr.Zero);
        if (r != PdhMoreData && r != 0) return r;
        if (size == 0 || n == 0) return 0;
        if ((int)size > cap)
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            buf = Marshal.AllocHGlobal((int)size);
            cap = (int)size;
        }
        r = Pdh.PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref n, buf);
        if (r != 0) return r;
        count = (int)n;
        return 0;
    }

    private static bool TryParseInstancePid(string name, out int pid)
    {
        pid = 0;
        if (!name.StartsWith("pid_", StringComparison.Ordinal)) return false;
        int start = 4, end = start;
        while (end < name.Length && name[end] != '_') end++;
        if (end == start) return false;
        return int.TryParse(name.AsSpan(start, end - start), out pid) && pid > 0;
    }

    private bool IsIgnoredPid(int pid)
    {
        if (_pidIgnored.TryGetValue(pid, out bool ignored)) return ignored;
        try
        {
            using var p = Process.GetProcessById(pid);
            string n = p.ProcessName;
            ignored = n.Equals("dwm", StringComparison.OrdinalIgnoreCase)
                || n.Equals("csrss", StringComparison.OrdinalIgnoreCase)
                || n.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                || n.Equals("System", StringComparison.OrdinalIgnoreCase)
                || n.Equals("Idle", StringComparison.OrdinalIgnoreCase)
                || n.Equals("Registry", StringComparison.OrdinalIgnoreCase)
                || n.Equals("MemCompression", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            ignored = true;
        }
        if (_pidIgnored.Count > 512) _pidIgnored.Clear();
        _pidIgnored[pid] = ignored;
        return ignored;
    }

    /// <summary>Асинхронно измеряет задержку до 1.1.1.1 и обновляет снимок.</summary>
    public void RequestPing()
    {
        if (System.Threading.Interlocked.Exchange(ref _pingBusy, 1) == 1) return;
        Task.Run(() =>
        {
            int ms = NativeMethods.PingMs("1.1.1.1", 1200);
            _dispatcher.BeginInvoke(new Action(() =>
            {
                Current.PingMs = ms;
                System.Threading.Interlocked.Exchange(ref _pingBusy, 0);
                Updated?.Invoke();
            }));
        });
    }

    public void ClearPing()
    {
        Current.PingMs = -1;
    }

    /// <summary>Сброс GPU-счётчиков после выхода из сна/гибернации (запрос PDH пересоздастся на следующем тике).</summary>
    public void OnResume()
    {
        CloseGpuQuery();
        _gpuTried = false;
        _nextGpuTry = DateTime.MinValue;
        _pidIgnored.Clear();
    }

    public void Dispose()
    {
        _timer?.Stop();
        CloseGpuQuery();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhItem
    {
        public IntPtr Name;
        public PdhValue Value;
    }

    private static class Pdh
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")]
        public static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr buffer);
        [DllImport("pdh.dll")]
        public static extern uint PdhCloseQuery(IntPtr query);
    }
}
