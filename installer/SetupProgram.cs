using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Top Island — установка")]
[assembly: AssemblyDescription("Установщик Top Island и док-панели в стиле macOS")]
[assembly: AssemblyProduct("Top Island")]
[assembly: AssemblyCompany("Top Island")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace TopIslandSetupTool
{
    internal static class SetupProgram
    {
        internal static string LogPath
        {
            get { return Path.Combine(Paths.LocalAppData, "TopIslandSetup.log"); }
        }

        internal static void WriteLog(string text)
        {
            try
            {
                Directory.CreateDirectory(Paths.LocalAppData);
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + text + "\r\n";
                lock (typeof(SetupProgram))
                {
                    File.AppendAllText(LogPath, line, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string exePath = "";
            try { exePath = Process.GetCurrentProcess().MainModule.FileName; } catch { }
            WriteLog("--- Запуск установщика: " + exePath + "; пользователь: " + Environment.UserName + "; ОС: " + Environment.OSVersion.VersionString + " ---");
            bool created;
            using (Mutex mutex = new Mutex(true, "TopIslandSetup_Mutex_v1", out created))
            {
                if (!created)
                {
                    WriteLog("Установщик уже запущен — второй экземпляр не открывается.");
                    MessageBox.Show("Установщик Top Island уже запущен.", "Top Island", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    WriteLog("НЕОБРАБОТАННОЕ ИСКЛЮЧЕНИЕ: " + Convert.ToString(e.ExceptionObject));
                };
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    WriteLog("НЕОБРАБОТАННОЕ ИСКЛЮЧЕНИЕ UI: " + e.Exception.ToString());
                    MessageBox.Show("Непредвиденная ошибка установщика:\n" + e.Exception.Message + "\n\nПодробный журнал:\n" + LogPath, "Top Island", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                Application.Run(new SetupForm());
                return 0;
            }
        }
    }

    internal sealed class SetupForm : Form
    {
        private const string PayloadResource = "TopIslandSetupTool.payload.zip";
        private const string UninstallerResource = "TopIslandSetupTool.TopIslandUninstall.exe";

        private Label _lblStatus;
        private TextBox _txtLog;
        private ProgressBar _bar;
        private CheckBox _chkLaunch;
        private Button _btnInstall;
        private Button _btnClose;
        private volatile bool _running;

        public SetupForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9f);
            Text = "Установка Top Island";
            ClientSize = new Size(690, 626);
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = true;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            BackColor = Color.FromArgb(250, 248, 247);

            Label title = new Label();
            title.Text = "Установка Top Island";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = new Point(22, 14);
            Controls.Add(title);

            Label desc = new Label();
            desc.Text =
                "Будут установлены:\r\n" +
                "• Top Island — виджет для рабочего стола (с автозапуском при входе в Windows);\r\n" +
                "• готовая конфигурация и тема Sunset;\r\n" +
                "• док-панель в стиле macOS (мод Windhawk; если Windhawk не установлен, он будет установлен из комплекта).\r\n\r\n" +
                "Существующие настройки Top Island не перезаписываются. Во время установки Проводник будет перезапущен — открытые программы останутся работать.";
            desc.Location = new Point(24, 56);
            desc.Size = new Size(642, 126);
            desc.AutoSize = false;
            Controls.Add(desc);

            _chkLaunch = new CheckBox();
            _chkLaunch.Text = "Запустить Top Island после установки";
            _chkLaunch.Checked = true;
            _chkLaunch.AutoSize = true;
            _chkLaunch.Location = new Point(24, 190);
            Controls.Add(_chkLaunch);

            _bar = new ProgressBar();
            _bar.Location = new Point(24, 218);
            _bar.Size = new Size(642, 18);
            _bar.Minimum = 0;
            _bar.Maximum = 100;
            _bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_bar);

            _lblStatus = new Label();
            _lblStatus.Text = "Готов к установке.";
            _lblStatus.Location = new Point(24, 242);
            _lblStatus.Size = new Size(642, 22);
            _lblStatus.AutoEllipsis = true;
            _lblStatus.ForeColor = Color.FromArgb(80, 80, 80);
            _lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_lblStatus);

            _txtLog = new TextBox();
            _txtLog.Location = new Point(24, 268);
            _txtLog.Size = new Size(642, 290);
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.BackColor = Color.White;
            _txtLog.Font = new Font("Consolas", 9f);
            _txtLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_txtLog);

            _btnInstall = new Button();
            _btnInstall.Text = "Установить";
            _btnInstall.Location = new Point(500, 572);
            _btnInstall.Size = new Size(166, 36);
            _btnInstall.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _btnInstall.Click += delegate { StartInstall(); };
            Controls.Add(_btnInstall);

            _btnClose = new Button();
            _btnClose.Text = "Отмена";
            _btnClose.Location = new Point(324, 572);
            _btnClose.Size = new Size(166, 36);
            _btnClose.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);

            AcceptButton = _btnInstall;
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (_running) e.Cancel = true;
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            UiScale.Apply(this);
            SetupProgram.WriteLog("Окно установщика открыто. Права администратора: " + (IsAdmin() ? "да" : "нет") + ". Папка установки: " + Paths.InstallDir + ". Свободно на диске C: " + GetFreeSpaceMb() + " МБ.");
        }

        private static string GetFreeSpaceMb()
        {
            try
            {
                string root = Path.GetPathRoot(Paths.LocalAppData);
                if (string.IsNullOrEmpty(root)) return "?";
                return (new DriveInfo(root).AvailableFreeSpace / (1024 * 1024)).ToString();
            }
            catch
            {
                return "?";
            }
        }

        private void StartInstall()
        {
            if (_running) return;
            SetupProgram.WriteLog("Нажата кнопка «Установить».");
            _running = true;
            _btnInstall.Enabled = false;
            _btnClose.Enabled = false;
            _chkLaunch.Enabled = false;
            _bar.Value = 0;
            _lblStatus.Text = "Идёт установка…";
            _txtLog.Clear();
            Thread t = new Thread(InstallWorker);
            t.IsBackground = true;
            t.Start();
        }

        private void Log(string text)
        {
            SetupProgram.WriteLog(text);
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(Log), text); } catch { }
                return;
            }
            _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + "\r\n");
        }

        private void SetProgress(int value)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<int>(SetProgress), value); } catch { }
                return;
            }
            if (value < 0) value = 0;
            if (value > 100) value = 100;
            _bar.Value = value;
        }

        private void SetStatus(string text)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(SetStatus), text); } catch { }
                return;
            }
            _lblStatus.Text = text;
        }

        private static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private void InstallWorker()
        {
            string payload = Path.Combine(Path.GetTempPath(), "TopIslandSetupPayload");
            bool appInstalled = false;
            bool dockInstalled = false;
            bool windhawkBySetup = false;
            string dockWarning = null;
            try
            {
                SetupProgram.WriteLog("Начало установки. Администратор: " + (IsAdmin() ? "да" : "нет") + "; временная папка: " + payload + "; свободно МБ: " + GetFreeSpaceMb());
                if (!IsAdmin()) throw new Exception("Установщику нужны права администратора.");
                bool whBefore = WindhawkUtil.IsInstalled();
                bool whBySetupBefore = Marker.GetBool(Marker.Read(), "WindhawkInstalledBySetup");
                windhawkBySetup = whBySetupBefore;

                Log("Подготовка к установке…");
                SetStatus("Распаковка архива установки…");
                if (Directory.Exists(payload)) FsUtil.DeleteDirectory(payload, 3);
                ExtractPayload(payload);
                SetProgress(42);

                string appSrc = Path.Combine(payload, "app");
                string cfgSrc = Path.Combine(payload, "config");
                string dockSrc = Path.Combine(payload, "dock");
                if (!Directory.Exists(appSrc)) throw new Exception("В архиве установки нет приложения Top Island.");

                SetStatus("Установка приложения…");
                ProcessUtil.StopTopIsland();
                Log("Запущенные копии Top Island остановлены.");
                if (Directory.Exists(Paths.InstallDir)) FsUtil.DeleteDirectory(Paths.InstallDir, 8);
                FsUtil.CopyDirectory(appSrc, Paths.InstallDir);
                if (!File.Exists(Paths.InstallExe)) throw new Exception("Не удалось установить TopIsland.exe.");
                appInstalled = true;
                SetProgress(50);
                Log("Приложение установлено: " + Paths.InstallDir);

                SetStatus("Установка конфигурации…");
                bool? autostartWanted = ReadAutostartPreference(Path.Combine(Paths.RoamingDir, "settings.json"));
                Directory.CreateDirectory(Paths.RoamingDir);
                Directory.CreateDirectory(Paths.LocalDataDir);
                InstallConfigFile(Path.Combine(cfgSrc, "settings.json"), Path.Combine(Paths.RoamingDir, "settings.json"), "Настройки (settings.json)");
                InstallConfigFile(Path.Combine(cfgSrc, "data.json"), Path.Combine(Paths.RoamingDir, "data.json"), "Данные таймера и заметок (data.json)");
                InstallConfigFile(Path.Combine(cfgSrc, "theme.ini"), Path.Combine(Paths.LocalDataDir, "theme.ini"), "Тема для дока (theme.ini)");

                if (autostartWanted == false)
                {
                    Log("В существующих настройках автозапуск отключён — оставляю его выключенным.");
                }
                else
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    {
                        if (k == null) throw new Exception("Не удалось открыть ключ автозапуска.");
                        k.SetValue("TopIsland", "\"" + Paths.InstallExe + "\" --watchdog", RegistryValueKind.String);
                    }
                    try
                    {
                        using (RegistryKey ap = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true))
                        {
                            if (ap != null) ap.DeleteValue("TopIsland", false);
                        }
                    }
                    catch
                    {
                    }
                    Log("Автозапуск при входе в Windows включён.");
                }

                InstallUninstaller();
                SetProgress(56);

                SetStatus("Проверка совместимости дока…");
                Log("Проверка совместимости док-панели…");
                List<string> compatReasons = DockPreflight.Check();
                if (compatReasons.Count > 0)
                {
                    Log("Док-панель пропущена: среда не подходит для мода «macos-style-dock»:");
                    for (int i = 0; i < compatReasons.Count; i++) Log("  • " + compatReasons[i]);
                    dockWarning = "док-панель пропущена: " + string.Join("; ", compatReasons.ToArray());
                    SetProgress(94);
                }
                else
                {
                    Log("Проверка совместимости дока пройдена.");
                    SetStatus("Установка дока (Windhawk)…");
                    bool freshWh = !whBefore;
                    bool modAttempted = false;
                    try
                    {
                        if (freshWh)
                        {
                            string whSetup = Path.Combine(payload, @"redist\windhawk_setup_offline_1.7.3.exe");
                            if (!File.Exists(whSetup)) throw new Exception("В архиве установки нет дистрибутива Windhawk.");
                            Log("Установка Windhawk 1.7.3 (тихий режим, может занять до минуты)…");
                            int code = ProcessUtil.RunAndWait(whSetup, "/S /STANDARD", 300000, Log);
                            Log("Установщик Windhawk завершился с кодом " + code + ".");
                            if (!WindhawkUtil.WaitInstalled(90000))
                                throw new Exception("Windhawk не установился (код установщика " + code + ").");
                            windhawkBySetup = true;
                            Thread.Sleep(1200);
                            WindhawkUtil.EnsureServiceRunning(Log);
                            if (!WindhawkUtil.WaitEngineReady(90000, Log))
                            {
                                WindhawkUtil.EnsureServiceRunning(Log);
                                if (!WindhawkUtil.WaitEngineReady(30000, Log))
                                    throw new Exception("Windhawk установлен, но его служба не готова к работе.");
                            }
                            // Только для Windhawk, установленного установщиком: не даём ему внедряться
                            // в процессы вне оболочки Windows (свежая установка = других модов нет).
                            WindhawkUtil.ApplyProcessScoping(Log);
                            Log("Windhawk 1.7.3 установлен и ограничен процессами оболочки Windows.");
                        }
                        else
                        {
                            Log("Windhawk уже установлен — использую существующую установку.");
                        }
                        SetProgress(68);

                        WindhawkUtil.EnsureServiceRunning(Log);
                        Thread.Sleep(800);
                        WindhawkUtil.StopService(Log);
                        Thread.Sleep(400);
                        string dockDll = Path.Combine(dockSrc, "macos-style-dock_1.2.7_500085_final8.dll");
                        string dockJson = Path.Combine(dockSrc, "dock-settings.json");
                        if (!File.Exists(dockDll) || !File.Exists(dockJson))
                            throw new Exception("В архиве установки не хватает файлов дока.");
                        modAttempted = true;
                        string usedDll = WindhawkUtil.ApplyMod(Log, dockDll, dockJson);
                        Log("Док-панель настроена (" + usedDll + ").");
                        SetProgress(82);

                        SetStatus("Применение дока…");
                        WindhawkUtil.RestartService(Log);
                        if (!WindhawkUtil.RestartExplorer(Log))
                            throw new Exception("Не удалось перезапустить Проводник.");
                        SetStatus("Проверка дока…");
                        Log("Проверка загрузки дока и панели задач…");
                        if (!WindhawkUtil.WaitDockHealthy(usedDll, 25000, Log))
                            throw new Exception("док-панель не загрузилась или панель задач не в порядке.");
                        dockInstalled = true;
                        Log("Док-панель работает, панель задач в порядке.");
                        SetProgress(94);
                    }
                    catch (Exception dockEx)
                    {
                        Log("Док-панель не установлена: " + dockEx.Message);
                        dockWarning = "док-панель не установлена: " + dockEx.Message;
                        SetupProgram.WriteLog("ДОК: откат после ошибки: " + dockEx.ToString());
                        SetStatus("Откат дока…");
                        bool rollbackOk = true;
                        try
                        {
                            if (freshWh)
                            {
                                if (WindhawkUtil.IsInstalled())
                                {
                                    bool gone = WindhawkUtil.UninstallWindhawk(Log);
                                    if (gone)
                                    {
                                        windhawkBySetup = false;
                                    }
                                    else
                                    {
                                        windhawkBySetup = true;
                                        rollbackOk = false;
                                    }
                                }
                                else
                                {
                                    windhawkBySetup = false;
                                }
                            }
                            else if (modAttempted)
                            {
                                WindhawkUtil.RemoveModKeys();
                                WindhawkUtil.StopService(Log);
                                WindhawkUtil.RestartExplorer(Log);
                                WindhawkUtil.DeleteModDlls(Log);
                                WindhawkUtil.EnsureServiceRunning(Log);
                            }
                            if (freshWh || modAttempted)
                            {
                                if (!WindhawkUtil.WaitTaskbarRestored(15000, Log))
                                {
                                    WindhawkUtil.RestartExplorer(Log);
                                    if (!WindhawkUtil.WaitTaskbarRestored(10000, Log))
                                    {
                                        rollbackOk = false;
                                        Log("Не удалось автоматически вернуть панель задач — перезагрузите компьютер.");
                                    }
                                }
                            }
                        }
                        catch (Exception rbEx)
                        {
                            rollbackOk = false;
                            Log("Ошибка отката дока: " + rbEx.Message);
                            SetupProgram.WriteLog("ДОК: ошибка отката: " + rbEx.ToString());
                        }
                        if (!rollbackOk)
                        {
                            dockWarning = dockWarning + "; откат выполнен не полностью — проверьте панель задач или перезагрузите компьютер";
                        }
                        SetProgress(94);
                    }
                }

                Marker.Write(appInstalled, dockInstalled, windhawkBySetup);
                SetStatus("Завершение…");
                try { FsUtil.DeleteDirectoryQuiet(payload); } catch { }
                if (_chkLaunch.Checked)
                {
                    Log("Запуск Top Island…");
                    ProcessUtil.LaunchAsShellUser(Paths.InstallExe, "--watchdog");
                }
                SetProgress(100);
                Log("Установка завершена успешно.");
                if (!string.IsNullOrEmpty(dockWarning))
                {
                    Log("Примечание: Top Island установлен, но " + dockWarning + ".");
                    SetupProgram.WriteLog("Установка завершена с примечанием: " + dockWarning);
                }
                Finish(true, null, dockWarning);
            }
            catch (Exception ex)
            {
                SetupProgram.WriteLog("КРИТИЧЕСКАЯ ОШИБКА: " + ex.ToString());
                Log("ОШИБКА: " + ex.Message);
                if (appInstalled || dockInstalled || windhawkBySetup)
                {
                    try { Marker.Write(appInstalled, dockInstalled, windhawkBySetup); } catch { }
                }
                try
                {
                    if (Directory.Exists(payload)) FsUtil.DeleteDirectoryQuiet(payload);
                }
                catch
                {
                }
                Finish(false, ex.Message, null);
            }
        }

        private void Finish(bool ok, string error, string warning)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<bool, string, string>(Finish), ok, error, warning); } catch { }
                return;
            }
            _running = false;
            if (ok)
            {
                if (string.IsNullOrEmpty(warning))
                {
                    _lblStatus.ForeColor = Color.FromArgb(24, 118, 58);
                    _lblStatus.Text = "Установка завершена. Top Island готов к работе.";
                }
                else
                {
                    _lblStatus.ForeColor = Color.FromArgb(170, 90, 20);
                    _lblStatus.Text = "Установка завершена. Top Island готов к работе; док-панель не установлена — подробности в журнале.";
                }
                _btnInstall.Visible = false;
                _btnClose.Text = "Закрыть";
                _btnClose.Enabled = true;
                _btnClose.Focus();
            }
            else
            {
                _lblStatus.ForeColor = Color.FromArgb(170, 40, 30);
                _lblStatus.Text = "Установка не завершена: " + (error ?? "неизвестная ошибка");
                _btnInstall.Text = "Повторить";
                _btnInstall.Enabled = true;
                _btnClose.Enabled = true;
            }
            _chkLaunch.Enabled = true;
            if (!ok)
            {
                SetupProgram.WriteLog("Установка не завершена: " + (error ?? "неизвестная ошибка"));
                try
                {
                    MessageBox.Show(this,
                        "Установка не завершена:\r\n" + (error ?? "неизвестная ошибка") +
                        "\r\n\r\nПодробный журнал установки:\r\n" + SetupProgram.LogPath,
                        "Top Island — установка", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch
                {
                }
            }
        }

        private void ExtractPayload(string destDir)
        {
            Directory.CreateDirectory(destDir);
            string fullDest = Path.GetFullPath(destDir);
            try
            {
                string driveRoot = Path.GetPathRoot(fullDest);
                if (!string.IsNullOrEmpty(driveRoot))
                {
                    long free = new DriveInfo(driveRoot).AvailableFreeSpace;
                    if (free < 700L * 1024 * 1024)
                        throw new InvalidOperationException("Недостаточно свободного места на диске " + driveRoot + ": нужно около 700 МБ, свободно " + (free / (1024 * 1024)) + " МБ. Освободите место и нажмите «Повторить».");
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch
            {
            }
            string root = fullDest.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource))
            {
                if (res == null) throw new Exception("Встроенный архив установки не найден.");
                using (ZipArchive zip = new ZipArchive(res, ZipArchiveMode.Read))
                {
                    long total = 0;
                    foreach (ZipArchiveEntry e in zip.Entries) total += e.Length;
                    long done = 0;
                    int lastPct = -1;
                    byte[] buf = new byte[131072];
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string rel = e.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string target = Path.GetFullPath(Path.Combine(fullDest, rel));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                            throw new Exception("Некорректный путь в архиве установки.");
                        if (e.FullName.EndsWith("/"))
                        {
                            Directory.CreateDirectory(target);
                            continue;
                        }
                        string dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        using (Stream src = e.Open())
                        using (FileStream dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                dst.Write(buf, 0, n);
                                done += n;
                                if (total > 0)
                                {
                                    int pct = (int)(done * 40 / total);
                                    if (pct != lastPct)
                                    {
                                        lastPct = pct;
                                        SetProgress(pct);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            SetProgress(40);
            Log("Архив установки распакован.");
        }

        /// <summary>Если у пользователя уже есть settings.json, уважаем его выбор автозапуска.</summary>
        private static bool? ReadAutostartPreference(string settingsPath)
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;
                string text = File.ReadAllText(settingsPath, Encoding.UTF8);
                Match m = Regex.Match(text, "\"StartWithWindows\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                if (!m.Success) return null;
                return string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return null;
            }
        }

        private void InstallConfigFile(string source, string target, string label)
        {
            if (!File.Exists(source)) throw new Exception("В архиве установки нет файла: " + Path.GetFileName(source));
            if (File.Exists(target))
            {
                Log(label + ": уже существует — оставляю текущий файл.");
                return;
            }
            File.Copy(source, target, true);
            Log(label + ": установлен готовый файл.");
        }

        private void InstallUninstaller()
        {
            string target = Path.Combine(Paths.InstallDir, "TopIslandUninstall.exe");
            using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream(UninstallerResource))
            {
                if (res == null)
                {
                    Log("Встроенный деинсталлятор не найден — удаление доступно отдельным приложением.");
                    return;
                }
                using (FileStream fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    res.CopyTo(fs);
                }
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\TopIsland"))
            {
                if (key != null)
                {
                    key.SetValue("DisplayName", "Top Island", RegistryValueKind.String);
                    key.SetValue("DisplayVersion", "1.0.0", RegistryValueKind.String);
                    key.SetValue("Publisher", "Top Island", RegistryValueKind.String);
                    key.SetValue("InstallLocation", Paths.InstallDir, RegistryValueKind.String);
                    key.SetValue("DisplayIcon", Paths.InstallExe, RegistryValueKind.String);
                    key.SetValue("UninstallString", "\"" + target + "\"", RegistryValueKind.String);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("EstimatedSize", 180000, RegistryValueKind.DWord);
                }
            }
            Log("Деинсталлятор установлен и добавлен в «Приложения и возможности» Windows.");
        }
    }
}
