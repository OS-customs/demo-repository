using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TopIslandSetupTool
{
    /// <summary>
    /// Ручное масштабирование простых диалогов под DPI текущего монитора
    /// (шрифты в пунктах масштабируются системой сами, координаты — здесь).
    /// </summary>
    internal static class UiScale
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        public static void Apply(Form form)
        {
            float factor = 1f;
            uint dpi = 0;
            try
            {
                if (form.IsHandleCreated) dpi = GetDpiForWindow(form.Handle);
            }
            catch
            {
                dpi = 0;
            }
            if (dpi > 0)
            {
                factor = dpi / 96f;
            }
            else
            {
                try
                {
                    using (Graphics g = form.CreateGraphics()) factor = g.DpiX / 96f;
                }
                catch
                {
                    factor = 1f;
                }
            }
            if (factor < 1.02f) return;

            form.SuspendLayout();
            try
            {
                int n = form.Controls.Count;
                Point[] locs = new Point[n];
                Size[] sizes = new Size[n];
                AnchorStyles[] anchors = new AnchorStyles[n];
                for (int i = 0; i < n; i++)
                {
                    Control c = form.Controls[i];
                    locs[i] = c.Location;
                    sizes[i] = c.Size;
                    anchors[i] = c.Anchor;
                    c.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                }
                form.ClientSize = new Size(
                    (int)Math.Round(form.ClientSize.Width * factor),
                    (int)Math.Round(form.ClientSize.Height * factor));
                for (int i = 0; i < n; i++)
                {
                    Control c = form.Controls[i];
                    c.Location = new Point((int)Math.Round(locs[i].X * factor), (int)Math.Round(locs[i].Y * factor));
                    c.Size = new Size((int)Math.Round(sizes[i].Width * factor), (int)Math.Round(sizes[i].Height * factor));
                    c.Anchor = anchors[i];
                }
            }
            finally
            {
                form.ResumeLayout(true);
            }
        }
    }

    internal static class Paths
    {
        public static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        public static readonly string CommonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        public static string InstallDir { get { return Path.Combine(LocalAppData, @"Programs\TopIsland"); } }
        public static string InstallExe { get { return Path.Combine(InstallDir, "TopIsland.exe"); } }
        public static string RoamingDir { get { return Path.Combine(RoamingAppData, "TopIsland"); } }
        public static string LocalDataDir { get { return Path.Combine(LocalAppData, "TopIsland"); } }

        public static string WindhawkDir { get { return Path.Combine(ProgramFiles, "Windhawk"); } }
        public static string WindhawkExe { get { return Path.Combine(WindhawkDir, "windhawk.exe"); } }
        public static string WindhawkUninstall { get { return Path.Combine(WindhawkDir, "uninstall.exe"); } }
        public static string WindhawkData { get { return Path.Combine(CommonData, "Windhawk"); } }
        public static string WindhawkMods64 { get { return Path.Combine(WindhawkData, @"Engine\Mods\64"); } }

        public static string MarkerDir { get { return Path.Combine(CommonData, "TopIslandSetup"); } }
        public static string MarkerFile { get { return Path.Combine(MarkerDir, "install.json"); } }

        public const string ModKeyPath = @"SOFTWARE\Windhawk\Engine\Mods\macos-style-dock";
        public const string ModWritableKeyPath = @"SOFTWARE\Windhawk\Engine\ModsWritable\macos-style-dock";
        public const string ModDllPrefix = "macos-style-dock_";
        public const string DockDllName = "macos-style-dock_1.2.7_500085_final8.dll";
    }

    internal static class FsUtil
    {
        public static void DeleteDirectory(string path, int attempts)
        {
            if (string.IsNullOrEmpty(path)) return;
            for (int i = 0; i < attempts; i++)
            {
                if (!Directory.Exists(path)) return;
                try
                {
                    ClearReadOnly(path);
                    Directory.Delete(path, true);
                }
                catch
                {
                }
                if (!Directory.Exists(path)) return;
                Thread.Sleep(400);
            }
            if (Directory.Exists(path)) throw new IOException("Не удалось удалить папку: " + path);
        }

        public static bool DeleteDirectoryQuiet(string path)
        {
            try
            {
                DeleteDirectory(path, 3);
                return !Directory.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static void ClearReadOnly(string dir)
        {
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        FileAttributes a = File.GetAttributes(f);
                        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        public static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(source.Length).TrimStart('\\');
                Directory.CreateDirectory(Path.Combine(dest, rel));
            }
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(source.Length).TrimStart('\\');
                string target = Path.Combine(dest, rel);
                string tdir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(tdir)) Directory.CreateDirectory(tdir);
                File.Copy(file, target, true);
            }
        }

        public static void BackupAndCopy(string sourceFile, string targetFile, Action<string> report)
        {
            string dir = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(targetFile))
            {
                string backup = targetFile + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(targetFile, backup, true);
                report("Сохранена резервная копия: " + Path.GetFileName(backup));
            }
            File.Copy(sourceFile, targetFile, true);
        }
    }

    internal static class RegUtil
    {
        private static RegistryKey Hklm()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        public static bool KeyExists(string path)
        {
            try
            {
                using (RegistryKey baseKey = Hklm())
                using (RegistryKey k = baseKey.OpenSubKey(path, false))
                {
                    return k != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool DeleteKeyTree(string path)
        {
            try
            {
                using (RegistryKey baseKey = Hklm())
                using (RegistryKey parent = baseKey.OpenSubKey(GetParent(path), true))
                {
                    if (parent == null) return false;
                    string leaf = GetLeaf(path);
                    using (RegistryKey existing = parent.OpenSubKey(leaf, false))
                    {
                        if (existing == null) return false;
                    }
                    parent.DeleteSubKeyTree(leaf, false);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool DeleteKeyTree32(string path)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (RegistryKey parent = baseKey.OpenSubKey(GetParent(path), true))
                {
                    if (parent == null) return false;
                    string leaf = GetLeaf(path);
                    using (RegistryKey existing = parent.OpenSubKey(leaf, false))
                    {
                        if (existing == null) return false;
                    }
                    parent.DeleteSubKeyTree(leaf, false);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string GetParent(string path)
        {
            int i = path.LastIndexOf('\\');
            return i <= 0 ? path : path.Substring(0, i);
        }

        private static string GetLeaf(string path)
        {
            int i = path.LastIndexOf('\\');
            return i < 0 ? path : path.Substring(i + 1);
        }

        public static object ReadValue(RegistryHive hive, RegistryView view, string path, string name)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey k = baseKey.OpenSubKey(path, false))
                {
                    if (k == null) return null;
                    return k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                }
            }
            catch
            {
                return null;
            }
        }

        public static string ReadString(RegistryHive hive, RegistryView view, string path, string name)
        {
            object v = ReadValue(hive, view, path, name);
            if (v == null) return null;
            string s = v as string;
            return s ?? Convert.ToString(v);
        }

        public static int ReadDword(RegistryHive hive, RegistryView view, string path, string name, int defaultValue)
        {
            object v = ReadValue(hive, view, path, name);
            if (v == null) return defaultValue;
            try
            {
                if (v is int) return (int)v;
                if (v is long) return unchecked((int)(long)v);
                return Convert.ToInt32(v);
            }
            catch
            {
                return defaultValue;
            }
        }

        public static bool KeyExists(RegistryHive hive, RegistryView view, string path)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey k = baseKey.OpenSubKey(path, false))
                {
                    return k != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string[] HklmSubKeyNames(string path)
        {
            try
            {
                using (RegistryKey baseKey = Hklm())
                using (RegistryKey k = baseKey.OpenSubKey(path, false))
                {
                    if (k == null) return new string[0];
                    return k.GetSubKeyNames();
                }
            }
            catch
            {
                return new string[0];
            }
        }

        public static bool DeleteRunValue(string valueName)
        {
            bool removed = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k != null && k.GetValue(valueName) != null)
                    {
                        k.DeleteValue(valueName, false);
                        removed = true;
                    }
                }
            }
            catch
            {
            }
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true))
                {
                    if (k != null && k.GetValue(valueName) != null)
                    {
                        k.DeleteValue(valueName, false);
                        removed = true;
                    }
                }
            }
            catch
            {
            }
            return removed;
        }

        public static bool RunValueExists(string valueName)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return k != null && k.GetValue(valueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class ProcessUtil
    {
        public static bool HasTopIsland()
        {
            return Process.GetProcessesByName("TopIsland").Length > 0;
        }

        public static void StopTopIsland()
        {
            for (int round = 0; round < 12; round++)
            {
                Process[] procs = Process.GetProcessesByName("TopIsland");
                if (procs.Length == 0) return;
                foreach (Process p in procs)
                {
                    try
                    {
                        if (!p.HasExited) p.Kill();
                    }
                    catch
                    {
                    }
                    try
                    {
                        p.WaitForExit(1500);
                    }
                    catch
                    {
                    }
                }
                Thread.Sleep(350);
            }
            if (Process.GetProcessesByName("TopIsland").Length > 0)
                throw new Exception("Не удалось остановить Top Island. Закройте его через меню в трее и повторите.");
        }

        public static bool WaitForExit(Process p, int timeoutMs)
        {
            try
            {
                return p.WaitForExit(timeoutMs);
            }
            catch
            {
                return false;
            }
        }

        public static int RunAndWait(string file, string args, int timeoutMs, Action<string> report)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Path.GetDirectoryName(file);
            using (Process p = Process.Start(psi))
            {
                if (p == null) return -1;
                if (!WaitForExit(p, timeoutMs))
                {
                    try
                    {
                        if (!p.HasExited) p.Kill();
                    }
                    catch
                    {
                    }
                    return -2;
                }
                return p.ExitCode;
            }
        }

        public static void LaunchAsShellUser(string exe, string args)
        {
            // Установщик запущен с правами администратора. Запускаем виджет через оболочку,
            // чтобы он работал с обычными правами пользователя, как при автозапуске.
            try
            {
                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType != null)
                {
                    object shell = Activator.CreateInstance(shellType);
                    if (shell != null)
                    {
                        try
                        {
                            object dir = Path.GetDirectoryName(exe);
                            shellType.InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, shell,
                                new object[] { exe, args, dir, "open", 1 });
                            return;
                        }
                        finally
                        {
                            try { Marshal.ReleaseComObject(shell); } catch { }
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = true;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(psi);
            }
            catch
            {
            }
        }

        public static bool IsServiceExists(string name)
        {
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    ServiceControllerStatus st = sc.Status;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsServiceRunning(string name)
        {
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    return sc.Status == ServiceControllerStatus.Running;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
    }

    internal static class DockStatus
    {
        private const uint ABM_GETSTATE = 0x00000004;

        public static bool IsTaskbarWindowPresent()
        {
            try
            {
                IntPtr hwnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
                if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd)) return false;
                NativeMethods.RECT rect;
                if (!NativeMethods.GetWindowRect(hwnd, out rect)) return false;
                return rect.Right > rect.Left && rect.Bottom > rect.Top;
            }
            catch
            {
                return false;
            }
        }

        public static int GetAutoHideState()
        {
            try
            {
                IntPtr hwnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
                if (hwnd == IntPtr.Zero) return 0;
                NativeMethods.APPBARDATA abd = new NativeMethods.APPBARDATA();
                abd.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.APPBARDATA));
                abd.hWnd = hwnd;
                UIntPtr result = NativeMethods.SHAppBarMessage(ABM_GETSTATE, ref abd);
                return unchecked((int)result.ToUInt64());
            }
            catch
            {
                return 0;
            }
        }

        public static bool ExplorerHasModule(string namePart)
        {
            if (string.IsNullOrEmpty(namePart)) return false;
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName("explorer");
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        ProcessModuleCollection modules = procs[i].Modules;
                        for (int j = 0; j < modules.Count; j++)
                        {
                            string name = modules[j].ModuleName ?? "";
                            if (name.IndexOf(namePart, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++)
                    {
                        try { procs[i].Dispose(); } catch { }
                    }
                }
            }
            return false;
        }
    }

    internal static class DockPreflight
    {
        public static List<string> Check()
        {
            List<string> reasons = new List<string>();
            try
            {
                string buildText = RegUtil.ReadString(RegistryHive.LocalMachine, RegistryView.Registry64,
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild");
                if (string.IsNullOrEmpty(buildText))
                    buildText = RegUtil.ReadString(RegistryHive.LocalMachine, RegistryView.Registry64,
                        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber");
                int build = 0;
                if (string.IsNullOrEmpty(buildText) || !int.TryParse(buildText.Trim(), out build))
                {
                    reasons.Add("Не удалось определить сборку Windows.");
                }
                else if (build < 26100 || build > 26999)
                {
                    reasons.Add("Нужна Windows 11 24H2/25H2/26H2 (сборка 26100–26999), обнаружена сборка " + build + ".");
                }

                string branch = RegUtil.ReadString(RegistryHive.LocalMachine, RegistryView.Registry64,
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "BuildBranch");
                string branchLow = (branch ?? "").ToLowerInvariant();
                int preview = RegUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    @"SOFTWARE\Microsoft\WindowsSelfHost\Applicability", "EnablePreviewBuilds", 0);
                if (preview == 0)
                    preview = RegUtil.ReadDword(RegistryHive.CurrentUser, RegistryView.Default,
                        @"Software\Microsoft\WindowsSelfHost\Applicability", "EnablePreviewBuilds", 0);
                if (preview == 1 || branchLow.Contains("prerelease") || branchLow.Contains("canary") ||
                    branchLow.Contains("insider") || branchLow.Contains("fbl_") || branchLow.Contains("dev"))
                {
                    reasons.Add("Windows Insider Preview не поддерживается док-панелью (ветка: " +
                        (string.IsNullOrEmpty(branch) ? "неизвестно" : branch) + ").");
                }

                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432");
                if (string.IsNullOrEmpty(arch)) arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
                if (!string.Equals(arch ?? "", "AMD64", StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add("Нужна 64-битная Windows для x64 (AMD64); обнаружена архитектура: " +
                        (string.IsNullOrEmpty(arch) ? "неизвестно" : arch) + ".");
                }

                const string advPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
                int taskbarSi = RegUtil.ReadDword(RegistryHive.CurrentUser, RegistryView.Default, advPath, "TaskbarSi", 1);
                if (taskbarSi == 0)
                {
                    reasons.Add("Включены маленькие кнопки панели задач — включите обычный размер.");
                }
                else if (taskbarSi != 1 && taskbarSi != 2)
                {
                    reasons.Add("Необычный размер панели задач (TaskbarSi=" + taskbarSi + ") — верните обычный размер.");
                }

                int taskbarAl = RegUtil.ReadDword(RegistryHive.CurrentUser, RegistryView.Default, advPath, "TaskbarAl", 1);
                if (taskbarAl == 0)
                    reasons.Add("Панель задач выровнена по левому краю — включите выравнивание по центру.");

                object rawRects = RegUtil.ReadValue(RegistryHive.CurrentUser, RegistryView.Default,
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3", "Settings");
                byte[] rects = rawRects as byte[];
                if (rects == null || rects.Length <= 12)
                {
                    reasons.Add("Не удалось определить положение панели задач Windows.");
                }
                else if (rects[12] != 3)
                {
                    string edge = rects[12] == 0 ? "слева" : rects[12] == 1 ? "сверху" :
                        rects[12] == 2 ? "справа" : ("код " + rects[12]);
                    reasons.Add("Панель задач должна быть закреплена внизу экрана (сейчас: " + edge + ").");
                }

                if (!DockStatus.IsTaskbarWindowPresent())
                {
                    reasons.Add("Панель задач Windows не найдена или скрыта.");
                }
                else
                {
                    int state = DockStatus.GetAutoHideState();
                    if ((state & 1) != 0 && !ExistingDockManagesAutoHide())
                        reasons.Add("Включено автоматическое скрытие панели задач Windows — отключите его в параметрах панели задач.");
                }

                int sac = RegUtil.ReadDword(RegistryHive.LocalMachine, RegistryView.Registry64,
                    @"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", 0);
                if (sac == 1)
                    reasons.Add("Включён Smart App Control в режиме блокировки — он не даёт Windhawk загружать моды.");

                HashSet<string> conflicts = FindConflicts();
                if (conflicts.Count > 0)
                {
                    List<string> names = new List<string>(conflicts);
                    names.Sort(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < names.Count; i++)
                        reasons.Add("Обнаружен несовместимый инструмент панели задач: " + names[i] + ".");
                }
            }
            catch (Exception ex)
            {
                reasons.Add("Ошибка проверки совместимости: " + ex.Message);
            }
            return reasons;
        }

        private static bool ExistingDockManagesAutoHide()
        {
            if (!RegUtil.KeyExists(RegistryHive.LocalMachine, RegistryView.Registry64, Paths.ModKeyPath)) return false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey k = baseKey.OpenSubKey(Paths.ModWritableKeyPath + @"\LocalStorage", false))
                {
                    if (k == null) return false;
                    string[] names = k.GetValueNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        if (!names[i].StartsWith("managingAutoHide_", StringComparison.OrdinalIgnoreCase)) continue;
                        object v = k.GetValue(names[i], null);
                        if (v == null) continue;
                        try
                        {
                            if (Convert.ToInt32(v) != 0) return true;
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static HashSet<string> FindConflicts()
        {
            HashSet<string> conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string pf = Paths.ProgramFiles;
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string[] dirs = new string[]
                {
                    Path.Combine(win, "ExplorerPatcher"),
                    Path.Combine(pf, "StartAllBack"), Path.Combine(pf86, "StartAllBack"),
                    Path.Combine(pf, "StartIsBack"), Path.Combine(pf86, "StartIsBack"),
                    Path.Combine(pf, @"Stardock\Start11"), Path.Combine(pf86, @"Stardock\Start11")
                };
                for (int i = 0; i < dirs.Length; i++)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(dirs[i]) && Directory.Exists(dirs[i]))
                        {
                            string tool = ConflictToolName(dirs[i]);
                            if (tool != null) conflicts.Add(tool);
                        }
                    }
                    catch
                    {
                    }
                }

                string[] keys = new string[]
                {
                    @"Software\ExplorerPatcher", @"Software\StartIsBack",
                    @"Software\StartAllBack", @"Software\Stardock\Start11"
                };
                RegistryHive[] hives = new RegistryHive[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine, RegistryHive.LocalMachine };
                RegistryView[] views = new RegistryView[] { RegistryView.Registry64, RegistryView.Registry64, RegistryView.Registry32 };
                for (int h = 0; h < hives.Length; h++)
                {
                    for (int k = 0; k < keys.Length; k++)
                    {
                        if (RegUtil.KeyExists(hives[h], views[h], keys[k]))
                        {
                            string tool = ConflictToolName(keys[k]);
                            if (tool != null) conflicts.Add(tool);
                        }
                    }
                }

                string[] uninstallPaths = new string[]
                {
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                };
                for (int h = 0; h < hives.Length; h++)
                {
                    for (int p = 0; p < uninstallPaths.Length; p++)
                    {
                        ScanUninstallKey(hives[h], views[h], uninstallPaths[p], conflicts);
                    }
                }

                if (DockStatus.ExplorerHasModule("ExplorerPatcher")) conflicts.Add("ExplorerPatcher");
                if (DockStatus.ExplorerHasModule("StartAllBack")) conflicts.Add("StartAllBack");
                if (DockStatus.ExplorerHasModule("StartIsBack")) conflicts.Add("StartIsBack");
                if (DockStatus.ExplorerHasModule("TaskbarX")) conflicts.Add("TaskbarX");
            }
            catch
            {
            }
            return conflicts;
        }

        private static void ScanUninstallKey(RegistryHive hive, RegistryView view, string path, HashSet<string> conflicts)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey un = baseKey.OpenSubKey(path, false))
                {
                    if (un == null) return;
                    string[] subs = un.GetSubKeyNames();
                    for (int i = 0; i < subs.Length; i++)
                    {
                        try
                        {
                            using (RegistryKey sk = un.OpenSubKey(subs[i], false))
                            {
                                if (sk == null) continue;
                                object dnObj = sk.GetValue("DisplayName", null);
                                string dn = dnObj == null ? "" : Convert.ToString(dnObj);
                                string tool = ConflictToolName(dn + " " + subs[i]);
                                if (tool != null) conflicts.Add(tool);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string ConflictToolName(string text)
        {
            string low = (text ?? "").ToLowerInvariant();
            if (low.Contains("explorerpatcher")) return "ExplorerPatcher";
            if (low.Contains("startallback")) return "StartAllBack";
            if (low.Contains("startisback")) return "StartIsBack";
            if (low.Contains("start11")) return "Start11";
            if (low.Contains("taskbarx")) return "TaskbarX";
            return null;
        }
    }

    internal static class Marker
    {
        public static Dictionary<string, object> Read()
        {
            try
            {
                if (File.Exists(Paths.MarkerFile))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(Paths.MarkerFile, Encoding.UTF8));
                    if (d != null) return d;
                }
            }
            catch
            {
            }
            return new Dictionary<string, object>();
        }

        public static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is bool) return (bool)v;
            return false;
        }

        public static void Write(bool appInstalled, bool dockInstalled, bool windhawkBySetup)
        {
            Directory.CreateDirectory(Paths.MarkerDir);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["Product"] = "TopIsland";
            d["Version"] = "1.0";
            d["InstalledAtUtc"] = DateTime.UtcNow.ToString("o");
            d["AppInstalled"] = appInstalled;
            d["DockInstalled"] = dockInstalled;
            d["WindhawkInstalledBySetup"] = windhawkBySetup;
            JavaScriptSerializer ser = new JavaScriptSerializer();
            File.WriteAllText(Paths.MarkerFile, ser.Serialize(d), new UTF8Encoding(false));
        }
    }

    internal static class WindhawkUtil
    {
        public const string ShellIncludeProcesses = "explorer.exe|StartMenuExperienceHost.exe|ShellExperienceHost.exe|ShellHost.exe|SearchHost.exe";

        public static bool IsInstalled()
        {
            return File.Exists(Paths.WindhawkExe) || Directory.Exists(Paths.WindhawkDir) || ProcessUtil.IsServiceExists("Windhawk");
        }

        public static bool ModKeyExists()
        {
            return RegUtil.KeyExists(Paths.ModKeyPath);
        }

        public static bool ModDllsExist()
        {
            try
            {
                return Directory.Exists(Paths.WindhawkMods64) &&
                       Directory.GetFiles(Paths.WindhawkMods64, Paths.ModDllPrefix + "*.dll").Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool WaitInstalled(int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(Paths.WindhawkExe)) return true;
                Thread.Sleep(500);
            }
            return File.Exists(Paths.WindhawkExe);
        }

        public static bool WaitEngineReady(int timeoutMs, Action<string> report)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(Paths.WindhawkExe) && RegUtil.KeyExists(@"SOFTWARE\Windhawk\Engine")) return true;
                Thread.Sleep(700);
            }
            if (report != null) report("Windhawk установлен, но его служба ещё не готова.");
            return File.Exists(Paths.WindhawkExe) && RegUtil.KeyExists(@"SOFTWARE\Windhawk\Engine");
        }

        public static void EnsureServiceRunning(Action<string> report)
        {
            try
            {
                using (ServiceController sc = new ServiceController("Windhawk"))
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Running) return;
                    try
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report("Не удалось запустить службу Windhawk: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                if (report != null) report("Служба Windhawk недоступна: " + ex.Message);
            }
        }

        public static void StopService(Action<string> report)
        {
            try
            {
                using (ServiceController sc = new ServiceController("Windhawk"))
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Stopped || sc.Status == ServiceControllerStatus.StopPending) return;
                    try
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report("Остановка службы Windhawk: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                if (report != null) report("Служба Windhawk: " + ex.Message);
            }
        }

        public static void RestartService(Action<string> report)
        {
            try
            {
                using (ServiceController sc = new ServiceController("Windhawk"))
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Stopped || sc.Status == ServiceControllerStatus.StopPending)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                        Thread.Sleep(1500);
                        return;
                    }
                    try
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report("Остановка службы Windhawk: " + ex.Message);
                    }
                    try
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report("Запуск службы Windhawk: " + ex.Message);
                    }
                }
                Thread.Sleep(1800);
            }
            catch (Exception ex)
            {
                if (report != null) report("Служба Windhawk: " + ex.Message);
            }
        }

        public static bool RestartExplorer(Action<string> report)
        {
            if (report != null) report("Перезапускаю Проводник…");
            try
            {
                Process[] procs = Process.GetProcessesByName("explorer");
                foreach (Process p in procs)
                {
                    try
                    {
                        if (!p.HasExited) p.Kill();
                    }
                    catch
                    {
                    }
                }
                foreach (Process p in procs)
                {
                    try
                    {
                        p.WaitForExit(2000);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            bool up = false;
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(500);
                if (Process.GetProcessesByName("explorer").Length > 0)
                {
                    up = true;
                    break;
                }
            }
            if (!up)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("explorer.exe");
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch
                {
                }
                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(500);
                    if (Process.GetProcessesByName("explorer").Length > 0)
                    {
                        up = true;
                        break;
                    }
                }
            }
            if (up)
            {
                Thread.Sleep(3000);
                if (report != null) report("Проводник перезапущен.");
            }
            else if (report != null)
            {
                report("Не удалось перезапустить Проводник автоматически.");
            }
            return up;
        }

        public static void ApplyProcessScoping(Action<string> report)
        {
            Stopwatch sw = Stopwatch.StartNew();
            RegistryKey settings = null;
            try
            {
                while (sw.ElapsedMilliseconds < 20000)
                {
                    try
                    {
                        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                        {
                            settings = baseKey.OpenSubKey(@"SOFTWARE\Windhawk\Engine\Settings", true);
                        }
                        if (settings != null) break;
                    }
                    catch
                    {
                    }
                    Thread.Sleep(500);
                }
                if (settings == null)
                    throw new Exception("Не найден ключ настроек Windhawk (HKLM\\SOFTWARE\\Windhawk\\Engine\\Settings).");
                using (settings)
                {
                    settings.SetValue("Include", ShellIncludeProcesses, RegistryValueKind.String);
                    settings.SetValue("Exclude", "*", RegistryValueKind.String);
                }
                if (report != null)
                    report("Windhawk ограничен процессами оболочки Windows (Include/Exclude).");
            }
            catch (Exception ex)
            {
                throw new Exception("Не удалось ограничить Windhawk процессами оболочки Windows: " + ex.Message, ex);
            }
        }

        public static bool WaitDockHealthy(string dllName, int timeoutMs, Action<string> report)
        {
            Stopwatch sw = Stopwatch.StartNew();
            bool taskbarOk = false;
            bool moduleOk = false;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                taskbarOk = DockStatus.IsTaskbarWindowPresent();
                moduleOk = !string.IsNullOrEmpty(dllName) && DockStatus.ExplorerHasModule(dllName);
                if (taskbarOk && moduleOk) return true;
                Thread.Sleep(700);
            }
            if (report != null)
            {
                if (!taskbarOk) report("Проверка дока: панель задач Windows не найдена или скрыта.");
                else if (!moduleOk) report("Проверка дока: модуль дока не загрузился в Проводник.");
            }
            return false;
        }

        public static bool WaitTaskbarRestored(int timeoutMs, Action<string> report)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (DockStatus.IsTaskbarWindowPresent()) return true;
                Thread.Sleep(700);
            }
            if (report != null) report("Панель задач Windows не появилась за отведённое время.");
            return false;
        }

        public static string ApplyMod(Action<string> report, string dllSourcePath, string settingsJsonPath)
        {
            if (!File.Exists(dllSourcePath)) throw new Exception("В установщике нет DLL дока: " + dllSourcePath);
            if (!File.Exists(settingsJsonPath)) throw new Exception("В установщике нет настроек дока.");

            Directory.CreateDirectory(Paths.WindhawkMods64);
            string dllName = Paths.DockDllName;
            string dllTarget = Path.Combine(Paths.WindhawkMods64, dllName);
            try
            {
                File.Copy(dllSourcePath, dllTarget, true);
            }
            catch (IOException)
            {
                // Старый файл загружен в Проводник и занят — кладём рядом копию с уникальным именем.
                string stamp = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds).ToString();
                dllName = "macos-style-dock_1.2.7_" + stamp + ".dll";
                dllTarget = Path.Combine(Paths.WindhawkMods64, dllName);
                File.Copy(dllSourcePath, dllTarget, true);
            }
            if (report != null) report("DLL мода: " + dllName);

            JavaScriptSerializer ser = new JavaScriptSerializer();
            Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsJsonPath, Encoding.UTF8));
            Dictionary<string, object> modValues = (Dictionary<string, object>)root["mod"];
            Dictionary<string, object> settings = (Dictionary<string, object>)root["settings"];

            int stampInt = (int)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey engine = baseKey.OpenSubKey(@"SOFTWARE\Windhawk\Engine", true))
            {
                if (engine == null)
                    throw new Exception("Не найден ключ реестра Windhawk (HKLM\\SOFTWARE\\Windhawk\\Engine). Установка Windhawk не завершена.");

                try { engine.DeleteSubKeyTree(@"Mods\macos-style-dock", false); } catch { }
                try { engine.DeleteSubKeyTree(@"ModsWritable\macos-style-dock", false); } catch { }

                using (RegistryKey mod = engine.CreateSubKey(@"Mods\macos-style-dock"))
                {
                    mod.SetValue("LibraryFileName", dllName, RegistryValueKind.String);
                    mod.SetValue("SettingsChangeTime", stampInt, RegistryValueKind.DWord);
                    foreach (KeyValuePair<string, object> kv in modValues)
                    {
                        Dictionary<string, object> entry = (Dictionary<string, object>)kv.Value;
                        string type = Convert.ToString(entry["type"]);
                        object val = entry["value"];
                        if (type == "dword") mod.SetValue(kv.Key, Convert.ToInt32(val), RegistryValueKind.DWord);
                        else mod.SetValue(kv.Key, Convert.ToString(val), RegistryValueKind.String);
                    }
                    using (RegistryKey sk = mod.CreateSubKey("Settings"))
                    {
                        foreach (KeyValuePair<string, object> kv in settings)
                        {
                            Dictionary<string, object> entry = (Dictionary<string, object>)kv.Value;
                            string type = Convert.ToString(entry["type"]);
                            object val = entry["value"];
                            if (type == "dword") sk.SetValue(kv.Key, Convert.ToInt32(val), RegistryValueKind.DWord);
                            else sk.SetValue(kv.Key, Convert.ToString(val), RegistryValueKind.String);
                        }
                        if (report != null) report(string.Format("Настройки дока записаны: {0} параметров.", settings.Count));
                    }
                }
            }
            return dllName;
        }

        public static bool RemoveModKeys()
        {
            bool a = RegUtil.DeleteKeyTree(Paths.ModKeyPath);
            bool b = RegUtil.DeleteKeyTree(Paths.ModWritableKeyPath);
            return a || b;
        }

        public static bool DeleteModDlls(Action<string> report)
        {
            bool all = true;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                all = true;
                try
                {
                    if (Directory.Exists(Paths.WindhawkMods64))
                    {
                        string[] files = Directory.GetFiles(Paths.WindhawkMods64, Paths.ModDllPrefix + "*.dll");
                        foreach (string f in files)
                        {
                            try
                            {
                                File.Delete(f);
                            }
                            catch
                            {
                                all = false;
                            }
                        }
                        if (Directory.GetFiles(Paths.WindhawkMods64, Paths.ModDllPrefix + "*.dll").Length > 0) all = false;
                    }
                }
                catch
                {
                    all = false;
                }
                if (all) break;
                Thread.Sleep(500);
            }
            if (report != null)
            {
                if (all) report("Файлы мода удалены.");
                else report("Часть файлов мода осталась занятой (будет удалена после перезапуска Проводника).");
            }
            return all;
        }

        public static bool UninstallWindhawk(Action<string> report)
        {
            if (!IsInstalled())
            {
                if (report != null) report("Windhawk не установлен — удалять нечего.");
                return true;
            }

            if (File.Exists(Paths.WindhawkUninstall))
            {
                if (report != null) report("Запускаю штатное удаление Windhawk (тихий режим)…");
                int code = ProcessUtil.RunAndWait(Paths.WindhawkUninstall, "/S", 120000, report);
                if (report != null) report("Штатное удаление Windhawk: код " + code);
                Thread.Sleep(2500);
            }

            // Если штатный деинсталлятор что-то оставил — аккуратно зачищаем только объекты Windhawk.
            try
            {
                if (ProcessUtil.IsServiceExists("Windhawk"))
                {
                    try
                    {
                        using (ServiceController sc = new ServiceController("Windhawk"))
                        {
                            if (sc.Status != ServiceControllerStatus.Stopped)
                            {
                                try { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15)); } catch { }
                            }
                        }
                    }
                    catch
                    {
                    }
                    try { ProcessUtil.RunAndWait(Path.Combine(Environment.SystemDirectory, "sc.exe"), "delete Windhawk", 15000, report); } catch { }
                }
                try
                {
                    ProcessUtil.RunAndWait(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Delete /TN WindhawkRunUITask /F", 15000, report);
                }
                catch
                {
                }
            }
            catch
            {
            }

            string[] names = new string[] { "windhawk", "windhawk-x64-helper" };
            foreach (string name in names)
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (!p.HasExited) p.Kill();
                    }
                    catch
                    {
                    }
                }
            }
            Thread.Sleep(800);

            // Перезапускаем Проводник, чтобы выгрузить windhawk.dll и вернуть штатную панель задач.
            RestartExplorer(report);

            for (int i = 0; i < 6 && (Directory.Exists(Paths.WindhawkDir) || Directory.Exists(Paths.WindhawkData)); i++)
            {
                try { FsUtil.DeleteDirectory(Paths.WindhawkDir, 2); } catch { }
                try { FsUtil.DeleteDirectory(Paths.WindhawkData, 2); } catch { }
                if (!Directory.Exists(Paths.WindhawkDir) && !Directory.Exists(Paths.WindhawkData)) break;
                Thread.Sleep(800);
            }

            RegUtil.DeleteKeyTree(@"SOFTWARE\Windhawk");
            RegUtil.DeleteKeyTree32(@"SOFTWARE\Windhawk");
            // Если штатный деинсталлятор не отработал в тихом режиме — убираем его следы сами.
            RegUtil.DeleteKeyTree(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Windhawk");
            RegUtil.DeleteKeyTree32(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Windhawk");
            try
            {
                string[] menuDirs = new string[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs)
                };
                foreach (string dir in menuDirs)
                {
                    if (string.IsNullOrEmpty(dir)) continue;
                    string lnk = Path.Combine(dir, "Windhawk.lnk");
                    if (File.Exists(lnk)) File.Delete(lnk);
                }
            }
            catch
            {
            }

            bool gone = !IsInstalled() && !Directory.Exists(Paths.WindhawkData);
            if (report != null)
            {
                if (gone) report("Windhawk полностью удалён, панель задач возвращена в обычный вид.");
                else report("Windhawk удалён не полностью: проверьте папку " + Paths.WindhawkDir + " после перезагрузки.");
            }
            return gone;
        }
    }
}
