using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TopIsland;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--watchdog") >= 0)
            return RunWatchdog();

        using var mutex = new Mutex(true, "TopIsland_SingleInstance_v1", out bool created);
        if (!created) return 0;

        int exitCode = 0;
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) => { Log.Error("Необработанное исключение UI", e.Exception); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Необработанное исключение", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Фоновая задача", e.Exception); e.SetObserved(); };

            var controller = new AppController(app.Dispatcher, app);
            app.Startup += (_, _) =>
            {
                try { controller.Start(); }
                catch (Exception ex)
                {
                    // Если запуск не удался, не остаёмся невидимым процессом без окон и трея:
                    // выходим с ненулевым кодом, чтобы сторож автозапуска повторил попытку.
                    Log.Error("Запуск приложения", ex);
                    exitCode = 2;
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { controller.Dispose(); } catch { }
                        try { app.Shutdown(2); } catch { }
                    }));
                }
            };
            app.Exit += (_, _) =>
            {
                try { controller.Dispose(); } catch { }
            };
            int runCode = app.Run();
            if (exitCode == 0) exitCode = runCode;
            try { controller.Dispose(); } catch { }
            try { mutex.ReleaseMutex(); } catch { }
        }
        catch (Exception ex)
        {
            Log.Error("Фатальная ошибка", ex);
            exitCode = 1;
        }
        return exitCode;
    }

    /// <summary>
    /// Сторож автозапуска: запускает приложение и перезапускает его после аварийного завершения
    /// (включая native crash в драйверном DLL, который невозможно перехватить в самом процессе).
    /// Штатный «Выход» из трея возвращает 0 — тогда сторож тоже завершается.
    /// </summary>
    private static int RunWatchdog()
    {
        using var wdMutex = new Mutex(true, "TopIsland_Watchdog_v1", out bool first);
        if (!first) return 0;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return 1;

        bool sessionEnding = false;
        try { Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => sessionEnding = true; } catch { }

        int delayMs = 1500;
        while (!sessionEnding && !Environment.HasShutdownStarted)
        {
            var started = DateTime.UtcNow;
            int code;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exe) ?? "",
                };
                using var p = Process.Start(psi);
                if (p == null)
                {
                    Log.Error("Сторож: не удалось запустить TopIsland");
                    code = -2;
                }
                else
                {
                    Log.Info($"Сторож: TopIsland запущен (PID {p.Id})");
                    p.WaitForExit();
                    code = p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Сторож: ошибка запуска TopIsland", ex);
                code = -2;
            }

            if (code == 0 || sessionEnding || Environment.HasShutdownStarted) return 0;

            double ranSec = (DateTime.UtcNow - started).TotalSeconds;
            delayMs = ranSec > 60 ? 1500 : Math.Min(delayMs * 2, 30000);
            Log.Info($"Сторож: TopIsland завершился аварийно (код 0x{code:X8}, проработал {ranSec:0} с) — перезапуск через {delayMs} мс");
            int waited = 0;
            while (waited < delayMs && !sessionEnding && !Environment.HasShutdownStarted)
            {
                Thread.Sleep(100);
                waited += 100;
            }
        }
        return 0;
    }
}
