using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace ClashGuard
{
    /// <summary>Autostart, desktop shortcut, opening files and URLs.</summary>
    static class Shell
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ClashGuard";

        static string ExePath { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        public static bool AutostartEnabled
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return k != null && k.GetValue(RunName) != null;
                }
            }
        }

        public static void SetAutostart(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + ExePath + "\"");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
        }

        /// <summary>Keep the Run entry pointing at this exe if the folder was moved.</summary>
        public static void RefreshAutostartPath()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    string cur = k.GetValue(RunName) as string;
                    string want = "\"" + ExePath + "\"";
                    if (cur != null && !string.Equals(cur, want, StringComparison.OrdinalIgnoreCase))
                        k.SetValue(RunName, want);
                }
            }
            catch { }
        }

        public const string EmergencyShortcutName = "ClashGuard 恢复网络.lnk";

        public static string EmergencyShortcutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), EmergencyShortcutName); }
        }

        /// <summary>
        /// Desktop shortcut that runs off.ps1 elevated. It does not depend on this
        /// app, so it still works if the tray is gone. deploy.ps1 creates the same one.
        /// </summary>
        public static void CreateEmergencyShortcut()
        {
            string lnk = EmergencyShortcutPath;
            IShellLinkW s = (IShellLinkW)new ShellLinkObject();
            try
            {
                s.SetPath(Paths.PowerShellExe);
                s.SetArguments("-NoProfile -ExecutionPolicy Bypass -NoExit -File \"" + Paths.OffScript + "\"");
                s.SetWorkingDirectory(Paths.GuardDir);
                s.SetDescription(L.T("ClashGuard：关闭断网保护，恢复网络", "ClashGuard: turn protection off and get the network back"));
                string icon = RestoreIcon();
                if (icon != null) s.SetIconLocation(icon, 0);
                ((IPersistFile)s).Save(lnk, true);
            }
            finally
            {
                Marshal.ReleaseComObject(s);
            }
            // Byte 0x15 bit 0x20 = SLDF_RUNAS_USER ("Run as administrator").
            byte[] b = File.ReadAllBytes(lnk);
            b[0x15] |= 0x20;
            File.WriteAllBytes(lnk, b);
            ShowShortcutIcon(lnk);
        }

        /// <summary>
        /// The 「恢复网络」 shortcut's icon: the shield in amber with a dash (protection off), written
        /// once into the data folder. Its own icon, so it does not look like ClashGuard itself.
        /// Null when it cannot be written; the shortcut then shows PowerShell's.
        /// </summary>
        static string RestoreIcon()
        {
            try
            {
                string ico = Path.Combine(Paths.DataDir, "restore-network.ico");
                if (!File.Exists(ico)) Icons.WriteIco(ico, Icons.Amber, Glyph.Dash);
                return ico;
            }
            catch (Exception e)
            {
                App.Log("restore icon: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Shortcuts to ClashGuard on the Desktop that show a blank icon: the emergency one gets
        /// its icon again, and any of them marked low integrity gets the normal (medium) mark.
        /// Run at start; touches only shortcuts that need it.
        /// </summary>
        public static void RepairShortcuts()
        {
            try
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!Directory.Exists(desk)) return;
                string me = ExePath;
                foreach (string lnk in Directory.GetFiles(desk, "*.lnk"))
                {
                    bool emergency = string.Equals(Path.GetFileName(lnk), EmergencyShortcutName, StringComparison.OrdinalIgnoreCase);
                    string target, icon;
                    if (!ReadShortcut(lnk, out target, out icon)) continue;
                    if (!emergency && !string.Equals(target, me, StringComparison.OrdinalIgnoreCase)) continue;
                    // An emergency shortcut from before it had an icon (or made by deploy.ps1): make it again.
                    if (emergency && icon.IndexOf("restore-network.ico", StringComparison.OrdinalIgnoreCase) < 0 && File.Exists(Paths.OffScript))
                    {
                        try { CreateEmergencyShortcut(); App.Log("shortcut: emergency shortcut given its icon"); }
                        catch (Exception e) { App.Log("shortcut icon: " + e.Message); }
                        continue;
                    }
                    ShowShortcutIcon(lnk);
                }
            }
            catch (Exception e) { App.Log("repair shortcuts: " + e.Message); }
        }

        /// <summary>A shortcut's target and icon file; false when it cannot be read.</summary>
        static bool ReadShortcut(string lnk, out string target, out string icon)
        {
            target = "";
            icon = "";
            IShellLinkW s = (IShellLinkW)new ShellLinkObject();
            try
            {
                ((IPersistFile)s).Load(lnk, 0 /* STGM_READ */);
                var sb = new StringBuilder(1024);
                s.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                target = sb.ToString();
                sb = new StringBuilder(1024);
                int index;
                s.GetIconLocation(sb, sb.Capacity, out index);
                icon = sb.ToString();
                return true;
            }
            catch { return false; }
            finally { Marshal.ReleaseComObject(s); }
        }

        // Shortcuts through the shell's own Unicode interface. WScript.Shell is not used: it saves
        // through the system's non-Unicode code page, so where that page has no Chinese characters
        // 「ClashGuard 恢复网络.lnk」 became "ClashGuard ????.lnk" and could not be saved.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkObject { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int showCmd);
            void SetShowCmd(int showCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string rel, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        /// <summary>
        /// Explorer shows a blank page instead of a shortcut's icon when the .lnk is marked low
        /// integrity, which every new file on the Desktop is when the Desktop folder itself carries
        /// that mark (sandboxing tools set it, e.g. for an AI coding agent's sandbox). The folder
        /// is left alone; the shortcut gets the normal medium mark, then Explorer redraws it.
        /// </summary>
        static void ShowShortcutIcon(string lnk)
        {
            try
            {
                if (!IsLowIntegrity(lnk)) return;
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"),
                    "\"" + lnk + "\" /setintegritylevel M")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                }
                App.Log("shortcut: " + Path.GetFileName(lnk) + " was low integrity, now " + (IsLowIntegrity(lnk) ? "still low" : "medium"));
                SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, lnk, IntPtr.Zero);
            }
            catch (Exception e) { App.Log("shortcut integrity: " + e.Message); }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetNamedSecurityInfo(string name, int type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, out IntPtr sacl, out IntPtr sd);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertSecurityDescriptorToStringSecurityDescriptor(IntPtr sd, uint revision, uint info, out IntPtr text, out uint length);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr mem);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

        /// <summary>True when the file's integrity label is low (SDDL "S:...(ML;...;LW)").</summary>
        static bool IsLowIntegrity(string path)
        {
            const uint LabelSecurityInformation = 0x10;
            IntPtr owner = IntPtr.Zero, sacl, sd, text;
            uint length;
            if (GetNamedSecurityInfo(path, 1 /* SE_FILE_OBJECT */, LabelSecurityInformation, owner, IntPtr.Zero, IntPtr.Zero, out sacl, out sd) != 0) return false;
            try
            {
                if (!ConvertSecurityDescriptorToStringSecurityDescriptor(sd, 1, LabelSecurityInformation, out text, out length)) return false;
                try { return (Marshal.PtrToStringUni(text) ?? "").IndexOf(";LW)", StringComparison.OrdinalIgnoreCase) >= 0; }
                finally { LocalFree(text); }
            }
            finally { LocalFree(sd); }
        }

        // ------------------------------------------------------------ tray icon

        /// <summary>
        /// Windows 11 puts a new program's tray icon in the hidden area (the ^ flyout), and with
        /// 「隐藏的图标菜单」 turned off it is not shown at all. ClashGuard's icon is its status, so
        /// show it on the taskbar: Explorer keeps a key per icon under NotifyIconSettings, and
        /// IsPromoted = 1 is what 设置 → 个性化 → 任务栏 → 其他系统托盘图标 stores when it is
        /// switched on. Only when there is no value yet: a value there is the user's choice and
        /// stays. True once our key was found (or there is nothing to do), false to try later.
        /// </summary>
        public static bool PromoteTrayIcon()
        {
            try
            {
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return true; // Windows 10: its own taskbar settings
                    foreach (string name in root.GetSubKeyNames())
                    {
                        using (RegistryKey k = root.OpenSubKey(name, true))
                        {
                            if (k == null || !IsThisExe(k.GetValue("ExecutablePath") as string)) continue;
                            if (k.GetValue("IsPromoted") != null) return true;
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                            App.Log("tray: icon set to show on the taskbar");
                            return true;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                App.Log("tray promote: " + e.Message);
                return true;
            }
            return false;
        }

        /// <summary>A path Explorer recorded; under Program Files it starts with the known folder's id.</summary>
        static bool IsThisExe(string recorded)
        {
            if (string.IsNullOrEmpty(recorded)) return false;
            var folders = new Dictionary<string, Environment.SpecialFolder>
            {
                { "{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles },
                { "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86 },
            };
            foreach (var f in folders)
                if (recorded.StartsWith(f.Key, StringComparison.OrdinalIgnoreCase))
                    recorded = Environment.GetFolderPath(f.Value) + recorded.Substring(f.Key.Length);
            return string.Equals(recorded, ExePath, StringComparison.OrdinalIgnoreCase);
        }

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception e) { App.Log("open " + target + ": " + e.Message); }
        }

        /// <summary>
        /// A web page in a window of its own (Edge's app mode: no tabs or address bar), or
        /// in the default browser when Edge is missing. Either way it goes out through Clash
        /// like everything else, so the page sees the same exit as other sites.
        /// </summary>
        public static void OpenAppWindow(string url)
        {
            string edge = EdgePath();
            if (edge != null)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(edge, "--app=\"" + url + "\" --window-size=1280,900") { UseShellExecute = false });
                    return;
                }
                catch (Exception e) { App.Log("edge --app " + url + ": " + e.Message); }
            }
            Open(url);
        }

        static string EdgePath()
        {
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe";
            foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(key))
                    {
                        string p = k == null ? null : k.GetValue("") as string;
                        if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
                    }
                }
                catch { }
            }
            foreach (string root in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string p = Path.Combine(root, @"Microsoft\Edge\Application\msedge.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static void RevealInExplorer(string file)
        {
            try { Process.Start("explorer.exe", "/select,\"" + file + "\""); }
            catch (Exception e) { App.Log("reveal " + file + ": " + e.Message); }
        }
    }
}
