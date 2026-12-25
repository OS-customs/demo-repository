using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace TopIsland.Services;

/// <summary>Снимок живых данных центра управления MECHREVO (брокер 127.0.0.1:13688).</summary>
public sealed class CcuSnapshot
{
    public bool Connected { get; set; }

    // System/CpuInfo
    public bool HasCpu { get; set; }
    public double CpuUsage { get; set; }
    public double CpuTemp { get; set; }
    public double CpuFreqMhz { get; set; }
    public double CpuBaseMhz { get; set; }

    // System/GpuInfo
    public bool HasGpu { get; set; }
    public double GpuUsage { get; set; }
    public double GpuTemp { get; set; }
    public double GpuCoreMhz { get; set; }
    public double GpuMemMhz { get; set; }
    public double GpuMemMb { get; set; }
    public double GpuPState { get; set; }

    // System/MemoryInfo
    public bool HasMem { get; set; }
    public double MemTotalGb { get; set; }
    public double MemUsedGb { get; set; }
    public double MemUsage { get; set; }

    // System/FanInfo
    public bool HasFan { get; set; }
    public double CpuFanRpm { get; set; }
    public double GpuFanRpm { get; set; }
    public double CpuFanDuty { get; set; }
    public double GpuFanDuty { get; set; }

    // System/HardwareInfo
    public bool HasHardware { get; set; }
    public string ProcessorInfo { get; set; } = "";
    public string GraphicInfo { get; set; } = "";
    public string MemoryInfo { get; set; } = "";
    public string BiosInfo { get; set; } = "";
    public string EcInfo { get; set; } = "";
    public string ProductInfo { get; set; } = "";

    // System/BatteryInfo
    public bool HasBatteryInfo { get; set; }
    public int BatteryPercent { get; set; }
    public int BatteryCycleCount { get; set; }

    // Fan/Status
    public bool HasFanStatus { get; set; }
    public int OperatingMode { get; set; } = -1; // 0 Офис, 1 Баланс, 2 Турбо, 3 Пользовательский
    public bool FanBoost { get; set; }
    public bool OverClocking { get; set; }
    public bool TurboGpuOc { get; set; }
    public int CustomProfileIndex { get; set; }
    public bool IsAc { get; set; } = true;
    public double CpuPl1 { get; set; }
    public double CpuPl2 { get; set; }
    public double TjMax { get; set; }
    public double GpuCoreOffsetOc { get; set; }
    public string ProfileName { get; set; } = "";
    public bool FanBoostSupported { get; set; } = true;
    public bool TurboSupported { get; set; } = true;

    // Settings/DeviceSwitchItemStatus (синхронизация с окном «Быстрые переключатели» MECHREVO Control Center)
    public bool HasDeviceSwitch { get; set; }
    public int ScreenBrightness { get; set; } = -1;
    public bool WifiEnable { get; set; } = true;
    public bool BtEnable { get; set; } = true;
    public DateTime DeviceSwitchUpdatedUtc { get; set; }

    // Состояние команды смены режима (не из телеметрии): -1 — нет ожидающей подтверждения команды.
    public int PendingMode { get; set; } = -1;
    public DateTime PendingSinceUtc { get; set; }
    public string ModeError { get; set; } = "";
    public DateTime ModeErrorAtUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public CcuSnapshot Clone() => (CcuSnapshot)MemberwiseClone();
}

/// <summary>
/// Лёгкий MQTT 3.1.1 клиент к локальному брокеру центра управления MECHREVO (GCUBridge, 127.0.0.1:13688).
/// Только чтение телеметрии и отправка штатных команд (режимы, ускорение вентилятора) валидным JSON через QoS 2.
/// </summary>
public sealed class CcuService : IDisposable
{
    private const string BrokerHost = "127.0.0.1";
    private const int BrokerPort = 13688;
    private const int ClientNum = 8; // свободный слот UWPClient_N (CCUWinUI занимает 5)

    private sealed class Cmd
    {
        public string Topic = "";
        public string Payload = "";
        public int Qos = 2;
    }

    private readonly object _lock = new();
    private CcuSnapshot _snap = new();
    private volatile bool _active;
    private volatile bool _stop;
    private Thread? _thread;
    private readonly ConcurrentQueue<Cmd> _commands = new();
    private int _statusNow; // 1 = запросить Fan/Status немедленно

    // ресурсы сетевого потока (используются только в Run())
    private TcpClient? _client;
    private NetworkStream? _stream;
    private byte[] _buf = new byte[65536];
    private int _bufLen;
    private int _pid;
    private bool _connAck;
    private byte _connAckCode = 0xFF;

    public event Action? Updated;

    public CcuSnapshot Snapshot
    {
        get { lock (_lock) return _snap; }
    }

    public void Start()
    {
        if (_thread != null) return;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "CcuMqtt" };
        _thread.Start();
    }

    /// <summary>Активен ли опрос: пока открыта вкладка «Центр управления» с дашбордом.</summary>
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active) Interlocked.Exchange(ref _statusNow, 1);
    }

    public bool Active => _active;

    /// <summary>
    /// Переключение режима работы: 0 Офис, 1 Баланс, 2 Турбо, 3 Пользовательский.
    /// Возвращает false, если штатный центр MECHREVO недоступен (команда не отправлена).
    /// Режим в снимке не меняется «оптимистично»: чипы показывают ожидание, пока Fan/Status
    /// не подтвердит реальный OperatingMode (или не сработает таймаут с сообщением об ошибке).
    /// </summary>
    public bool SelectMode(int mode, int customProfileIndex)
    {
        if (mode < 0 || mode > 3) return false;
        DateTime now = DateTime.UtcNow;
        lock (_lock)
        {
            if (!_snap.Connected) return false;
            var s = _snap.Clone();
            s.PendingMode = mode;
            s.PendingSinceUtc = now;
            s.ModeError = "";
            s.ModeErrorAtUtc = default;
            _snap = s;
        }
        int profile = mode == 3 ? Math.Max(0, customProfileIndex) : 0;
        string action = mode switch
        {
            0 => "OPERATING_OFFICE_MODE",
            1 => "OPERATING_GAMING_MODE",
            2 => "OPERATING_TURBO_MODE",
            _ => "OPERATING_CUSTOM_MODE",
        };
        Enqueue("Fan/Control", "{\"Action\":\"" + action + "\",\"ProfileIndex\":" + profile + "}");
        if (mode == 3) Enqueue("LCHWOC/Control", "{\"IsCustomRun\":true}");
        else Enqueue("LCHWOC/Control", "{\"IsNormalRun\":" + mode + "}");
        Interlocked.Exchange(ref _statusNow, 1);
        try { Updated?.Invoke(); } catch { }
        return true;
    }

    public void SetFanBoost(bool on)
    {
        Enqueue("Fan/Control", on ? "{\"Action\":\"FAN_BOOST_ON\"}" : "{\"Action\":\"FAN_BOOST_OFF\"}");
        Interlocked.Exchange(ref _statusNow, 1);
        ApplyOptimistic(s => s.FanBoost = on);
    }

    public void RequestStatus() => Interlocked.Exchange(ref _statusNow, 1);

    private void Enqueue(string topic, string payload)
    {
        _commands.Enqueue(new Cmd { Topic = topic, Payload = payload, Qos = 2 });
    }

    private void ApplyOptimistic(Action<CcuSnapshot> mutate)
    {
        lock (_lock)
        {
            if (!_snap.Connected) return;
            var s = _snap.Clone();
            mutate(s);
            s.UpdatedUtc = DateTime.UtcNow;
            _snap = s;
        }
        try { Updated?.Invoke(); } catch { }
    }

    // ---------------- сетевой поток ----------------

    private void Run()
    {
        int backoff = 1500;
        bool wasConnected = false;
        while (!_stop)
        {
            TcpClient? client = null;
            try
            {
                client = new TcpClient();
                var ar = client.BeginConnect(BrokerHost, BrokerPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1200))
                    throw new IOException("таймаут подключения");
                client.EndConnect(ar);
                client.NoDelay = true;
                _client = client;
                _stream = client.GetStream();
                _bufLen = 0;
                _connAck = false;
                _connAckCode = 0xFF;

                SendConnect();
                DateTime ackUntil = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < ackUntil && !_stop)
                {
                    ProcessRead(40);
                    if (_connAck) break;
                }
                if (!_connAck || _connAckCode != 0)
                    throw new IOException("CONNACK: код " + _connAckCode);

                if (!wasConnected) Log.Info("CCU MECHREVO: подключено к локальному брокеру");
                wasConnected = true;
                backoff = 1500;

                // подписки QoS 0 — только нужные топики
                foreach (var topic in new[]
                         {
                             "System/CpuInfo", "System/GpuInfo", "System/MemoryInfo", "System/FanInfo",
                             "System/HardwareInfo", "System/BatteryInfo", "Fan/Status", "Setting/Status",
                             "Settings/DeviceSwitchItemStatus",
                         })
                    SendSubscribe(topic);

                SetConnected(true);
                DateTime lastPing = DateTime.UtcNow;
                DateTime nextSystemOn = DateTime.MinValue;
                DateTime nextStatusPoll = DateTime.UtcNow.AddMilliseconds(500);
                DateTime nextSettingPoll = DateTime.UtcNow.AddMilliseconds(500);

                while (!_stop)
                {
                    DateTime now = DateTime.UtcNow;
                    ExpirePendingMode(now);
                    bool pending = HasPendingMode();
                    if (_active)
                    {
                        if (now >= nextSystemOn)
                        {
                            Publish("System/Control", "{\"Action\":\"System_ON\"}", 2);
                            nextSystemOn = now.AddSeconds(4);
                        }
                    }
                    bool forced = Interlocked.Exchange(ref _statusNow, 0) == 1;
                    if (_active)
                    {
                        if (forced || now >= nextSettingPoll)
                        {
                            // тот же запрос, что шлёт CCUWinUI: в ответ приходят Setting/Status и DeviceSwitchItemStatus
                            Publish("Setting/Control", "{\"Action\":\"GETSTATUS\"}", 2);
                            nextSettingPoll = now.AddSeconds(4);
                        }
                    }
                    // Fan/Status опрашиваем, пока открыта карточка острова или пока ждём подтверждения смены режима.
                    // Пока команда в пути — чаще (раз в ~0.8 с), чтобы подтверждение пришло без задержки.
                    if (_active || pending)
                    {
                        if (forced || now >= nextStatusPoll)
                        {
                            Publish("Fan/Control", "{\"Action\":\"GETSTATUS\"}", 2);
                            nextStatusPoll = now.AddMilliseconds(pending ? 800 : 3000);
                        }
                    }
                    while (_commands.TryDequeue(out var cmd))
                    {
                        Publish(cmd.Topic, cmd.Payload, cmd.Qos);
                        // после команды чуть позже перечитываем статус, чтобы интерфейс подтвердил результат
                        nextStatusPoll = DateTime.UtcNow.AddMilliseconds(650);
                        nextSettingPoll = DateTime.UtcNow.AddMilliseconds(650);
                        nextSystemOn = DateTime.UtcNow.AddSeconds(4);
                    }
                    if ((now - lastPing).TotalSeconds >= 20)
                    {
                        SendRaw(0xC0, Array.Empty<byte>()); // PINGREQ
                        lastPing = now;
                    }
                    ProcessRead(30);
                }
            }
            catch (Exception ex)
            {
                if (wasConnected) Log.Info("CCU MECHREVO: связь с брокером потеряна (" + ex.Message + ")");
                wasConnected = false;
                _commands.Clear();
                SetConnected(false);
            }
            finally
            {
                try { _stream?.Dispose(); } catch { }
                try { _client?.Close(); } catch { }
                _stream = null;
                _client = null;
            }
            if (_stop) break;
            // ожидание перед переподключением (прерывается при остановке)
            int waited = 0;
            while (waited < backoff && !_stop) { Thread.Sleep(100); waited += 100; }
            backoff = Math.Min(10000, backoff * 2);
        }
    }

    private void SetConnected(bool connected)
    {
        bool changed;
        lock (_lock)
        {
            changed = _snap.Connected != connected;
            if (changed)
            {
                if (!connected)
                {
                    // Связь потеряна — ожидающая команда уже не подтвердится.
                    var c = _snap.Clone();
                    c.PendingMode = -1;
                    c.PendingSinceUtc = default;
                    _snap = c;
                }
                var s = _snap.Clone();
                s.Connected = connected;
                _snap = s;
            }
        }
        if (changed)
        {
            try { Updated?.Invoke(); } catch { }
        }
    }

    private bool HasPendingMode()
    {
        lock (_lock) return _snap.Connected && _snap.PendingMode >= 0;
    }

    private void ExpirePendingMode(DateTime now)
    {
        bool expired = false;
        lock (_lock)
        {
            if (_snap.Connected && _snap.PendingMode >= 0 && (now - _snap.PendingSinceUtc).TotalMilliseconds >= 6000)
            {
                var s = _snap.Clone();
                s.PendingMode = -1;
                s.PendingSinceUtc = default;
                s.ModeError = "Центр MECHREVO не подтвердил смену режима";
                s.ModeErrorAtUtc = now;
                _snap = s;
                expired = true;
            }
        }
        if (expired)
        {
            Interlocked.Exchange(ref _statusNow, 1);
            try { Updated?.Invoke(); } catch { }
        }
    }

    // ---------------- чтение и разбор пакетов ----------------

    private void ProcessRead(int waitMs)
    {
        var sock = _client?.Client;
        if (sock == null || _stream == null) throw new IOException("нет соединения");
        bool ready;
        try { ready = sock.Poll(Math.Max(1, waitMs) * 1000, System.Net.Sockets.SelectMode.SelectRead); }
        catch (SocketException) { throw new IOException("сокет закрыт"); }
        if (!ready) return;
        int free = _buf.Length - _bufLen;
        if (free <= 0) throw new IOException("переполнение буфера");
        int n;
        try { n = sock.Receive(_buf, _bufLen, free, SocketFlags.None); }
        catch (SocketException ex) { throw new IOException("ошибка чтения: " + ex.SocketErrorCode); }
        if (n <= 0) throw new IOException("соединение закрыто брокером");
        _bufLen += n;

        while (TryParsePacket(out int type, out byte flags, out byte[] body, out int consumed))
        {
            if (consumed < _bufLen)
                Buffer.BlockCopy(_buf, consumed, _buf, 0, _bufLen - consumed);
            _bufLen -= consumed;
            HandlePacket(type, flags, body);
        }
    }

    private bool TryParsePacket(out int type, out byte flags, out byte[] body, out int consumed)
    {
        type = 0; flags = 0; body = Array.Empty<byte>(); consumed = 0;
        if (_bufLen < 2) return false;
        int mult = 1, rem = 0, i = 1;
        while (true)
        {
            if (i >= _bufLen) return false;
            byte b = _buf[i];
            rem += (b & 0x7F) * mult;
            mult *= 128;
            i++;
            if ((b & 0x80) == 0) break;
            if (i > 5) throw new IOException("некорректная длина MQTT-пакета");
        }
        if (_bufLen < i + rem) return false;
        type = _buf[0] >> 4;
        flags = (byte)(_buf[0] & 0x0F);
        body = new byte[rem];
        Buffer.BlockCopy(_buf, i, body, 0, rem);
        consumed = i + rem;
        return true;
    }

    private void HandlePacket(int type, byte flags, byte[] body)
    {
        switch (type)
        {
            case 2: // CONNACK
                if (body.Length >= 2) { _connAck = true; _connAckCode = body[1]; }
                break;
            case 3: // PUBLISH
            {
                if (body.Length < 2) break;
                int tl = (body[0] << 8) | body[1];
                if (2 + tl > body.Length) break;
                string topic = Encoding.UTF8.GetString(body, 2, tl);
                int off = 2 + tl;
                int qos = (flags >> 1) & 0x03;
                if (qos > 0)
                {
                    if (off + 2 > body.Length) break;
                    int pid = (body[off] << 8) | body[off + 1];
                    off += 2;
                    if (qos == 1) SendRaw(0x40, PidBytes(pid));
                    else if (qos == 2) SendRaw(0x50, PidBytes(pid));
                }
                if (off <= body.Length)
                {
                    string payload = Encoding.UTF8.GetString(body, off, body.Length - off);
                    Apply(topic, payload);
                }
                break;
            }
            case 4: // PUBACK
                break;
            case 5: // PUBREC → PUBREL
                if (body.Length >= 2) SendRaw(0x62, new[] { body[0], body[1] });
                break;
            case 6: // PUBREL → PUBCOMP
                if (body.Length >= 2) SendRaw(0x70, new[] { body[0], body[1] });
                break;
            case 7: // PUBCOMP
                break;
            case 9: // SUBACK
                break;
            case 13: // PINGRESP
                break;
        }
    }

    // ---------------- отправка ----------------

    private static byte[] PidBytes(int pid) => new[] { (byte)((pid >> 8) & 0xFF), (byte)(pid & 0xFF) };

    private int NextPid() => _pid = (_pid % 60000) + 1;

    private static byte[] EncodeString(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        var r = new byte[2 + b.Length];
        r[0] = (byte)((b.Length >> 8) & 0xFF);
        r[1] = (byte)(b.Length & 0xFF);
        Buffer.BlockCopy(b, 0, r, 2, b.Length);
        return r;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int len = 0;
        foreach (var p in parts) len += p.Length;
        var r = new byte[len];
        int off = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, r, off, p.Length); off += p.Length; }
        return r;
    }

    private static byte[] Frame(byte header, byte[] body)
    {
        var lenBytes = new System.Collections.Generic.List<byte>(4);
        int n = body.Length;
        do
        {
            byte d = (byte)(n % 128);
            n /= 128;
            if (n > 0) d |= 0x80;
            lenBytes.Add(d);
        } while (n > 0);
        var pkt = new byte[1 + lenBytes.Count + body.Length];
        pkt[0] = header;
        for (int i = 0; i < lenBytes.Count; i++) pkt[1 + i] = lenBytes[i];
        Buffer.BlockCopy(body, 0, pkt, 1 + lenBytes.Count, body.Length);
        return pkt;
    }

    private void SendRaw(byte header, byte[] body)
    {
        var stream = _stream ?? throw new IOException("нет соединения");
        var pkt = Frame(header, body);
        stream.Write(pkt, 0, pkt.Length);
        stream.Flush();
    }

    private void SendConnect()
    {
        string clientId = "UWPClient_" + ClientNum;
        string user = "UWPClient_User_" + ClientNum;
        string pwd = "UWPClient_Pwd888881772688_" + ClientNum;
        var vh = Concat(
            EncodeString("MQTT"),
            new byte[] { 4, 0xC2, 0, 60 }); // уровень 4, флаги: username+password+clean session, keepalive 60 с
        var pl = Concat(EncodeString(clientId), EncodeString(user), EncodeString(pwd));
        SendRaw(0x10, Concat(vh, pl));
    }

    private void SendSubscribe(string topic)
    {
        int pid = NextPid();
        var body = Concat(new[] { (byte)(pid >> 8), (byte)(pid & 0xFF) }, EncodeString(topic), new byte[] { 0 });
        SendRaw(0x82, body);
    }

    private void Publish(string topic, string payload, int qos)
    {
        int pid = qos > 0 ? NextPid() : 0;
        var parts = new System.Collections.Generic.List<byte[]> { EncodeString(topic) };
        if (qos > 0) parts.Add(new[] { (byte)(pid >> 8), (byte)(pid & 0xFF) });
        parts.Add(Encoding.UTF8.GetBytes(payload));
        byte header = (byte)(0x30 | ((qos & 3) << 1));
        SendRaw(header, Concat(parts.ToArray()));
    }

    // ---------------- разбор телеметрии ----------------

    private void Apply(string topic, string payload)
    {
        bool changed = false;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var e = doc.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return;
            lock (_lock)
            {
                var s = _snap.Clone();
                switch (topic)
                {
                    case "System/CpuInfo":
                        s.CpuUsage = Num(e, "CpuUsage", s.CpuUsage);
                        s.CpuTemp = Num(e, "CpuTemperature", s.CpuTemp);
                        s.CpuFreqMhz = Num(e, "CpuFrequency", s.CpuFreqMhz);
                        s.CpuBaseMhz = Num(e, "CpuMaxFrequency", s.CpuBaseMhz);
                        s.HasCpu = true; changed = true; break;
                    case "System/GpuInfo":
                        s.GpuUsage = Num(e, "GpuUsage", s.GpuUsage);
                        s.GpuTemp = Num(e, "GpuTemperature", s.GpuTemp);
                        s.GpuCoreMhz = Num(e, "GpuCoreFreq", s.GpuCoreMhz);
                        s.GpuMemMhz = Num(e, "GpuMemFreq", s.GpuMemMhz);
                        s.GpuMemMb = Num(e, "GpuMem", s.GpuMemMb);
                        s.GpuPState = Num(e, "GpuPState", s.GpuPState);
                        s.HasGpu = true; changed = true; break;
                    case "System/MemoryInfo":
                        s.MemTotalGb = Num(e, "TotalMemory", s.MemTotalGb);
                        s.MemUsedGb = Num(e, "TotalUsingMemory", s.MemUsedGb);
                        s.MemUsage = Num(e, "MemoryUsage", s.MemUsage);
                        s.HasMem = true; changed = true; break;
                    case "System/FanInfo":
                        s.CpuFanRpm = Num(e, "CpuFanRpm", s.CpuFanRpm);
                        s.GpuFanRpm = Num(e, "GpuFanRpm", s.GpuFanRpm);
                        s.CpuFanDuty = Num(e, "CpuFanDuty", s.CpuFanDuty);
                        s.GpuFanDuty = Num(e, "GpuFanDuty", s.GpuFanDuty);
                        s.HasFan = true; changed = true; break;
                    case "System/HardwareInfo":
                        s.ProcessorInfo = Str(e, "ProcessorInfo", s.ProcessorInfo);
                        s.GraphicInfo = Str(e, "GraphicInfo", s.GraphicInfo);
                        s.MemoryInfo = Str(e, "MemoryUsableInfo", s.MemoryInfo);
                        s.BiosInfo = Str(e, "BIOSInfo", s.BiosInfo);
                        s.EcInfo = Str(e, "ECInfo", s.EcInfo);
                        s.ProductInfo = Str(e, "SystemProductInfo", s.ProductInfo);
                        s.HasHardware = true; changed = true; break;
                    case "System/BatteryInfo":
                        s.BatteryPercent = (int)Num(e, "BatteryLifePercent", s.BatteryPercent);
                        s.BatteryCycleCount = (int)Num(e, "BatteryCycleCount", s.BatteryCycleCount);
                        s.HasBatteryInfo = true; changed = true; break;
                    case "Fan/Status":
                    {
                        int newMode = (int)Math.Round(Num(e, "OperatingMode", s.OperatingMode));
                        s.OperatingMode = newMode;
                        if (s.PendingMode >= 0 && newMode == s.PendingMode)
                        {
                            // Реальный ответ контроллера подтвердил выбранный режим.
                            s.PendingMode = -1;
                            s.PendingSinceUtc = default;
                            s.ModeError = "";
                            s.ModeErrorAtUtc = default;
                        }
                        s.FanBoost = Flag(e, "FanBoostEnable", s.FanBoost);
                        s.OverClocking = Flag(e, "OverClockingSwitch", s.OverClocking);
                        s.TurboGpuOc = Flag(e, "TurboGPUOCEnabled", s.TurboGpuOc);
                        s.CustomProfileIndex = (int)Num(e, "CustomProfileIndex", s.CustomProfileIndex);
                        s.IsAc = Flag(e, "IsAC", s.IsAc);
                        s.CpuPl1 = Num(e, "CPU_PL1", s.CpuPl1);
                        s.CpuPl2 = Num(e, "CPU_PL2", s.CpuPl2);
                        s.TjMax = Num(e, "TjMax", s.TjMax);
                        s.GpuCoreOffsetOc = Num(e, "GPU_CoreClockOffsetOC", s.GpuCoreOffsetOc);
                        s.ProfileName = Str(e, "ProfileName", s.ProfileName);
                        s.FanBoostSupported = Flag(e, "FanBoostBtnSupport", s.FanBoostSupported);
                        s.TurboSupported = Flag(e, "TurboModeOption", s.TurboSupported);
                        s.HasFanStatus = true;
                        changed = true;
                        break;
                    }
                    case "Settings/DeviceSwitchItemStatus":
                    {
                        double br = Num(e, "ScreenBrightness", s.ScreenBrightness);
                        s.ScreenBrightness = (int)Math.Round(Math.Clamp(br, 0, 100));
                        s.WifiEnable = Flag(e, "WIFIEnable", s.WifiEnable);
                        s.BtEnable = Flag(e, "BTEnable", s.BtEnable);
                        s.HasDeviceSwitch = true;
                        s.DeviceSwitchUpdatedUtc = DateTime.UtcNow;
                        changed = true;
                        break;
                    }
                    case "Setting/Status":
                        changed = true; // отметка свежести ответа на Setting/Control GETSTATUS
                        break;
                }
                if (changed)
                {
                    if (s.Connected) s.UpdatedUtc = DateTime.UtcNow;
                    _snap = s;
                }
            }
        }
        catch (JsonException) { return; }
        catch (Exception ex) { Log.Error("CCU MECHREVO: разбор данных", ex); return; }
        if (changed)
        {
            try { Updated?.Invoke(); } catch { }
        }
    }

    private static double Num(JsonElement e, string name, double def)
    {
        if (!e.TryGetProperty(name, out var v)) return def;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                return v.TryGetDouble(out double d) ? d : def;
            case JsonValueKind.String:
                return double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ds) ? ds : def;
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            default: return def;
        }
    }

    private static string Str(JsonElement e, string name, string def = "")
    {
        if (!e.TryGetProperty(name, out var v)) return def;
        switch (v.ValueKind)
        {
            case JsonValueKind.String: return v.GetString() ?? def;
            case JsonValueKind.Number: return v.GetRawText();
            case JsonValueKind.True: return "1";
            case JsonValueKind.False: return "0";
            default: return def;
        }
    }

    private static bool Flag(JsonElement e, string name, bool def)
    {
        if (!e.TryGetProperty(name, out var v)) return def;
        switch (v.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number: return v.TryGetDouble(out double d) && Math.Abs(d) > 0.5;
            case JsonValueKind.String:
                string s = (v.GetString() ?? "").Trim();
                return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("on", StringComparison.OrdinalIgnoreCase);
            default: return def;
        }
    }

    // ---------------- радар эффективности (таблица вендора) ----------------

    // Порядок осей: Мощность, Процессор, ГП, Шум, Температура.
    // Строки: [ключ][индекс: (OverClocking ? 2 : 0) + (FanBoost ? 1 : 0)] (жидкостное охлаждение отсутствует).
    private static readonly double[][][] RadarTable =
    {
        new[] { new[] { 0.4, 0.4, 0.5, 0.4, 0.4 }, new[] { 0.4, 0.4, 0.5, 1.0, 0.3 }, new[] { 0.4, 0.4, 0.5, 0.2, 0.2 }, new[] { 0.4, 0.4, 0.5, 1.0, 0.1 } }, // Office
        new[] { new[] { 0.5, 0.5, 0.7, 0.5, 0.5 }, new[] { 0.5, 0.5, 0.7, 1.0, 0.4 }, new[] { 0.5, 0.5, 0.7, 0.4, 0.4 }, new[] { 0.5, 0.5, 0.7, 1.0, 0.3 } }, // Balance
        new[] { new[] { 0.7, 0.7, 0.9, 0.7, 0.7 }, new[] { 0.7, 0.7, 0.9, 1.0, 0.6 }, new[] { 0.7, 0.7, 0.9, 0.5, 0.5 }, new[] { 0.7, 0.7, 0.9, 1.0, 0.4 } }, // Turbo43
        new[] { new[] { 0.7, 0.7, 1.0, 0.7, 0.7 }, new[] { 0.7, 0.7, 1.0, 1.0, 0.6 }, new[] { 0.7, 0.7, 1.0, 0.5, 0.5 }, new[] { 0.7, 0.7, 1.0, 1.0, 0.4 } }, // Turbo43OC
        new[] { new[] { 0.8, 0.8, 0.9, 0.8, 0.9 }, new[] { 0.8, 0.8, 0.9, 1.0, 0.8 }, new[] { 1.0, 1.0, 0.9, 0.7, 0.8 }, new[] { 1.0, 1.0, 0.9, 1.0, 0.7 } }, // Turbo46
        new[] { new[] { 0.8, 0.8, 1.0, 0.8, 0.9 }, new[] { 0.8, 0.8, 1.0, 1.0, 0.8 }, new[] { 1.0, 1.0, 1.0, 0.7, 0.8 }, new[] { 1.0, 1.0, 1.0, 1.0, 0.7 } }, // Turbo46OC
    };

    public static double[] RadarFor(int operatingMode, bool overClocking, bool gpuOc, bool fanBoost)
    {
        int row;
        switch (operatingMode)
        {
            case 0: row = 0; break;
            case 1: row = 1; break;
            case 2: row = overClocking ? (gpuOc ? 5 : 4) : (gpuOc ? 3 : 2); break;
            default: return new[] { 0.5, 0.5, 0.5, 0.5, 0.5 };
        }
        int idx = (overClocking ? 2 : 0) + (fanBoost ? 1 : 0);
        return RadarTable[row][idx];
    }

    /// <summary>Принудительно переподключиться к локальному брокеру (например, после выхода из сна).</summary>
    public void RequestReconnect()
    {
        if (_stop) return;
        try { _stream?.Dispose(); } catch { }
        try { _client?.Close(); } catch { }
    }

    public void Dispose()
    {
        _stop = true;
        try { _stream?.Dispose(); } catch { }
        try { _client?.Close(); } catch { }
        try { _thread?.Join(600); } catch { }
    }
}
