using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace TopIsland.Services;

public sealed class WeatherService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly HttpClient _http;
    private DispatcherTimer? _timer;
    private DispatcherTimer? _retryTimer;
    private bool _busy;
    private static readonly (string Desc, string Cat)[] _codes = Array.Empty<(string, string)>();

    public WeatherInfo Current { get; private set; } = new();
    public event Action? Updated;

    public WeatherService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TopIsland/1.0");
    }

    public void Start()
    {
        _ = RefreshAsync();
        _timer = new DispatcherTimer(TimeSpan.FromMinutes(15), DispatcherPriority.Background, async (_, _) => await RefreshAsync(), _dispatcher);
        _timer.Start();
    }

    public async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        bool ok = false;
        try
        {
            const string url = "https://api.open-meteo.com/v1/forecast?latitude=59.9343&longitude=30.3351&current=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m&timezone=Europe%2FMoscow";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var cur = doc.RootElement.GetProperty("current");
            double temp = cur.GetProperty("temperature_2m").GetDouble();
            int code = cur.GetProperty("weather_code").GetInt32();
            var (desc, cat) = MapCode(code);
            Current = new WeatherInfo
            {
                HasData = true,
                Temp = temp,
                Code = code,
                Description = desc,
                Category = cat,
                UpdatedUtc = DateTime.UtcNow,
            };
            ok = true;
        }
        catch (Exception ex)
        {
            Log.Error("Погода: не удалось обновить", ex);
        }
        finally
        {
            _busy = false;
        }

        if (ok)
        {
            _dispatcher.BeginInvoke(new Action(() => Updated?.Invoke()));
        }
        else if (!Current.HasData)
        {
            // Быстрый повтор при стартовой ошибке: один переиспользуемый таймер вместо нового на каждую неудачу.
            if (_retryTimer == null)
            {
                _retryTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(45) };
                _retryTimer.Tick += async (_, _) =>
                {
                    _retryTimer?.Stop();
                    await RefreshAsync();
                };
            }
            _retryTimer.Start();
        }
    }

    public static (string Desc, string Cat) MapCode(int code) => code switch
    {
        0 => ("ясно", "sun"),
        1 => ("преимущественно ясно", "sun"),
        2 => ("переменная облачность", "partly"),
        3 => ("пасмурно", "cloud"),
        45 or 48 => ("туман", "fog"),
        51 or 53 or 55 or 56 or 57 => ("морось", "rain"),
        61 or 63 or 65 or 66 or 67 => ("дождь", "rain"),
        71 or 73 or 75 or 77 => ("снег", "snow"),
        80 or 81 or 82 => ("ливень", "rain"),
        85 or 86 => ("снегопад", "snow"),
        95 or 96 or 99 => ("гроза", "thunder"),
        _ => ("облачно", "cloud"),
    };

    public void Dispose()
    {
        _timer?.Stop();
        _retryTimer?.Stop();
        _http.Dispose();
    }
}
