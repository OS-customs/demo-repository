using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Top Island — удаление")]
[assembly: AssemblyDescription("Удаление Top Island и док-панели в стиле macOS")]
[assembly: AssemblyProduct("Top Island")]
[assembly: AssemblyCompany("Top Island")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace TopIslandSetupTool
{
    internal static class UninstallProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "TopIslandUninstall_Mutex_v1", out created))
            {
                if (!created)
                {
                    MessageBox.Show("Удаление Top Island уже выполняется.", "Top Island", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    MessageBox.Show("Непредвиденная ошибка удаления:\n" + e.Exception.Message, "Top Island", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                Application.Run(new UninstallForm());
                return 0;
            }
        }
    }

    internal sealed class UninstallForm : Form
    {
        private Label _lblStatus;
        private TextBox _txtLog;
        private ProgressBar _bar;
        private CheckBox _chkWindhawk;
        private Button _btnUninstall;
        private Button _btnClose;
        private readonly bool _forceRemoveWindhawk;
        private volatile bool _running;
        private string _pendingSelfDeleteDir;

        public UninstallForm()
        {
            Dictionary<string, object> marker = Marker.Read();
            bool bySetup = Marker.GetBool(marker, "WindhawkInstalledBySetup");
            bool whInstalled = WindhawkUtil.IsInstalled();
            _forceRemoveWindhawk = bySetup && whInstalled;

            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9f);
            Text = "Удаление Top Island";
            ClientSize = new Size(690, 518);
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = true;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            BackColor = Color.FromArgb(250, 248, 247);

            Label title = new Label();
            title.Text = "Удаление Top Island";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = new Point(22, 14);
            Controls.Add(title);

            Label desc = new Label();
            desc.Text =
                "Будут удалены приложение Top Island, его автозапуск, настройки, данные таймера и заметок, а также док-панель в стиле macOS.\r\n" +
                "Действие необратимо: сохранённые настройки и заметки Top Island восстановить не получится.";
            desc.Location = new Point(24, 58);
            desc.Size = new Size(642, 58);
            desc.AutoSize = false;
            Controls.Add(desc);

            Label dockNote = new Label();
            if (whInstalled && _forceRemoveWindhawk)
                dockNote.Text = "Windhawk был установлен вместе с Top Island и тоже будет удалён — панель задач вернётся к обычному виду.";
            else if (whInstalled)
                dockNote.Text = "Windhawk уже был установлен на этом компьютере. Будет удалена только док-панель; сам Windhawk сохранится, если не отметить пункт ниже.";
            else
                dockNote.Text = "Windhawk на этом компьютере не найден — удалять док-панель не требуется.";
            dockNote.Location = new Point(24, 122);
            dockNote.Size = new Size(642, 38);
            dockNote.AutoSize = false;
            dockNote.ForeColor = Color.FromArgb(80, 80, 80);
            Controls.Add(dockNote);

            _chkWindhawk = new CheckBox();
            _chkWindhawk.Text = "Удалить также Windhawk (если он больше не нужен)";
            _chkWindhawk.Checked = _forceRemoveWindhawk;
            _chkWindhawk.AutoSize = true;
            _chkWindhawk.Location = new Point(24, 166);
            _chkWindhawk.Visible = whInstalled && !_forceRemoveWindhawk;
            Controls.Add(_chkWindhawk);

            _bar = new ProgressBar();
            _bar.Location = new Point(24, 198);
            _bar.Size = new Size(642, 18);
            _bar.Minimum = 0;
            _bar.Maximum = 100;
            _bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_bar);

            _lblStatus = new Label();
            _lblStatus.Text = "Готово к удалению.";
            _lblStatus.Location = new Point(24, 222);
            _lblStatus.Size = new Size(642, 22);
            _lblStatus.AutoEllipsis = true;
            _lblStatus.ForeColor = Color.FromArgb(80, 80, 80);
            _lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_lblStatus);

            _txtLog = new TextBox();
            _txtLog.Location = new Point(24, 250);
            _txtLog.Size = new Size(642, 196);
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.BackColor = Color.White;
            _txtLog.Font = new Font("Consolas", 9f);
            _txtLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_txtLog);

            _btnUninstall = new Button();
            _btnUninstall.Text = "Удалить";
            _btnUninstall.Location = new Point(500, 464);
            _btnUninstall.Size = new Size(166, 36);
            _btnUninstall.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _btnUninstall.Click += delegate { StartUninstall(); };
            Controls.Add(_btnUninstall);

            _btnClose = new Button();
            _btnClose.Text = "Отмена";
            _btnClose.Location = new Point(324, 464);
            _btnClose.Size = new Size(166, 36);
            _btnClose.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);

            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (_running) e.Cancel = true;
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            UiScale.Apply(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            string dir = _pendingSelfDeleteDir;
            if (!string.IsNullOrEmpty(dir))
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + dir + "\"");
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    Process.Start(psi);
                }
                catch
                {
                }
            }
        }

        private void StartUninstall()
        {
            if (_running) return;
            _running = true;
            _btnUninstall.Enabled = false;
            _btnClose.Enabled = false;
            _chkWindhawk.Enabled = false;
            _bar.Value = 0;
            _lblStatus.ForeColor = Color.FromArgb(80, 80, 80);
            _lblStatus.Text = "Идёт удаление…";
            _txtLog.Clear();
            bool removeWindhawk = _forceRemoveWindhawk || (_chkWindhawk.Visible && _chkWindhawk.Checked);
            Thread t = new Thread(delegate() { UninstallWorker(removeWindhawk); });
            t.IsBackground = true;
            t.Start();
        }

        private void Log(string text)
        {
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

        private static bool IsUnder(string path, string dir)
        {
            string p = Path.GetFullPath(path);
            string d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }

        private void TryDeleteDirectory(string path, string label, List<string> problems)
        {
            if (!Directory.Exists(path))
            {
                Log(label + ": уже отсутствует.");
                return;
            }
            try
            {
                FsUtil.DeleteDirectory(path, 8);
                Log(label + ": удалено.");
            }
            catch (Exception ex)
            {
                problems.Add(label + ": " + ex.Message);
                Log("Не удалось удалить " + label + ": " + ex.Message);
            }
        }

        private void DeleteInstallDirExceptSelf(string dir, List<string> problems)
        {
            string self = Path.GetFullPath(Application.ExecutablePath);
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (string.Equals(Path.GetFullPath(f), self, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        File.SetAttributes(f, FileAttributes.Normal);
                        File.Delete(f);
                    }
                    catch (Exception ex)
                    {
                        problems.Add("Файл " + Path.GetFileName(f) + ": " + ex.Message);
                    }
                }
                foreach (string d in Directory.GetDirectories(dir))
                {
                    try { FsUtil.DeleteDirectory(d, 3); }
                    catch (Exception ex) { problems.Add("Папка " + Path.GetFileName(d) + ": " + ex.Message); }
                }
                _pendingSelfDeleteDir = dir;
                Log("Файлы приложения удалены; папка приложения будет удалена после закрытия окна.");
            }
            catch (Exception ex)
            {
                problems.Add("Папка приложения: " + ex.Message);
                Log("Не удалось очистить папку приложения: " + ex.Message);
            }
        }

        private void UninstallWorker(bool removeWindhawk)
        {
            List<string> problems = new List<string>();
            try
            {
                if (!IsAdmin()) throw new Exception("Удалителю нужны права администратора.");

                SetStatus("Остановка Top Island…");
                Log("Остановка Top Island…");
                try
                {
                    ProcessUtil.StopTopIsland();
                    Log("Запущенные копии Top Island остановлены.");
                }
                catch (Exception ex)
                {
                    problems.Add("Остановка Top Island: " + ex.Message);
                    Log("Предупреждение: " + ex.Message);
                }
                SetProgress(12);

                SetStatus("Удаление автозапуска…");
                if (RegUtil.DeleteRunValue("TopIsland")) Log("Автозапуск Top Island удалён.");
                else Log("Запись автозапуска уже отсутствует.");
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall", true))
                    {
                        if (k != null)
                        {
                            using (RegistryKey sub = k.OpenSubKey("TopIsland", false))
                            {
                                if (sub != null)
                                {
                                    sub.Close();
                                    k.DeleteSubKeyTree("TopIsland", false);
                                    Log("Запись в «Приложениях и возможностях» удалена.");
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    problems.Add("Запись в списке программ: " + ex.Message);
                }
                SetProgress(24);

                SetStatus("Удаление приложения…");
                if (Directory.Exists(Paths.InstallDir))
                {
                    if (IsUnder(Application.ExecutablePath, Paths.InstallDir))
                    {
                        DeleteInstallDirExceptSelf(Paths.InstallDir, problems);
                    }
                    else
                    {
                        TryDeleteDirectory(Paths.InstallDir, "Папка приложения", problems);
                    }
                }
                else
                {
                    Log("Папка приложения уже отсутствует.");
                }
                SetProgress(38);

                SetStatus("Удаление настроек и данных…");
                TryDeleteDirectory(Paths.RoamingDir, "Настройки и данные (%APPDATA%\\TopIsland)", problems);
                TryDeleteDirectory(Paths.LocalDataDir, "Локальные данные (%LOCALAPPDATA%\\TopIsland)", problems);
                try
                {
                    string payloadTmp = Path.Combine(Path.GetTempPath(), "TopIslandSetupPayload");
                    if (Directory.Exists(payloadTmp))
                    {
                        bool tmpOk = FsUtil.DeleteDirectoryQuiet(payloadTmp);
                        Log(tmpOk ? "Временные файлы установщика удалены." : "Временные файлы установщика удалить не удалось.");
                    }
                }
                catch
                {
                }
                SetProgress(52);

                SetStatus("Удаление док-панели…");
                if (WindhawkUtil.IsInstalled())
                {
                    if (removeWindhawk)
                    {
                        Log("Удаление дока и Windhawk…");
                        WindhawkUtil.RemoveModKeys();
                        bool gone = WindhawkUtil.UninstallWindhawk(Log);
                        if (!gone) problems.Add("Windhawk удалён не полностью");
                        SetProgress(86);
                    }
                    else
                    {
                        Log("Удаление дока из Windhawk…");
                        bool keys = WindhawkUtil.RemoveModKeys();
                        Log(keys ? "Настройки мода удалены из реестра." : "Настройки мода уже отсутствовали.");
                        WindhawkUtil.StopService(Log);
                        WindhawkUtil.RestartExplorer(Log);
                        bool dlls = WindhawkUtil.DeleteModDlls(Log);
                        if (!dlls)
                        {
                            Thread.Sleep(1200);
                            dlls = WindhawkUtil.DeleteModDlls(Log);
                        }
                        if (!dlls) problems.Add("Не все файлы мода удалось удалить");
                        WindhawkUtil.EnsureServiceRunning(Log);
                        Thread.Sleep(1500);
                        SetProgress(86);
                    }
                }
                else
                {
                    Log("Windhawk не установлен — док-панель уже отсутствует.");
                    SetProgress(86);
                }

                SetStatus("Проверка панели задач…");
                bool taskbarOk = WindhawkUtil.WaitTaskbarRestored(12000, Log);
                if (!taskbarOk)
                {
                    WindhawkUtil.RestartExplorer(Log);
                    taskbarOk = WindhawkUtil.WaitTaskbarRestored(10000, Log);
                }
                if (taskbarOk) Log("Панель задач в штатном режиме.");
                else problems.Add("Панель задач не вернулась в штатный режим — перезагрузите компьютер.");

                if (problems.Count == 0)
                {
                    TryDeleteDirectory(Paths.MarkerDir, "Служебные данные установщика", problems);
                    SetProgress(100);
                    if (problems.Count == 0)
                    {
                        Log("Удаление завершено. Все компоненты Top Island удалены.");
                        FinishSuccess();
                        return;
                    }
                }

                SetProgress(100);
                Log("Удаление завершено с замечаниями:");
                for (int i = 0; i < problems.Count; i++) Log("  • " + problems[i]);
                FinishProblems();
            }
            catch (Exception ex)
            {
                Log("ОШИБКА: " + ex.Message);
                problems.Add(ex.Message);
                FinishProblems();
            }
        }

        private void FinishSuccess()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(FinishSuccess)); } catch { }
                return;
            }
            _running = false;
            SetStatus("Готово. Все компоненты Top Island удалены.");
            _lblStatus.ForeColor = Color.FromArgb(24, 118, 58);
            _btnUninstall.Visible = false;
            _btnClose.Text = "Закрыть";
            _btnClose.Enabled = true;
            _btnClose.Focus();
            _chkWindhawk.Enabled = true;
        }

        private void FinishProblems()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(FinishProblems)); } catch { }
                return;
            }
            _running = false;
            SetStatus("Удаление выполнено с замечаниями — подробности в журнале.");
            _lblStatus.ForeColor = Color.FromArgb(170, 90, 20);
            _btnUninstall.Text = "Повторить";
            _btnUninstall.Enabled = true;
            _btnClose.Enabled = true;
            _chkWindhawk.Enabled = true;
        }
    }
}
