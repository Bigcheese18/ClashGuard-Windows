using System;
using System.Diagnostics;
using System.IO;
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
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic ws = Activator.CreateInstance(t);
            try
            {
                dynamic s = ws.CreateShortcut(lnk);
                s.TargetPath = Paths.PowerShellExe;
                s.Arguments = "-NoProfile -ExecutionPolicy Bypass -NoExit -File \"" + Paths.OffScript + "\"";
                s.WorkingDirectory = Paths.GuardDir;
                s.Description = "ClashGuard：关闭断网保护，恢复网络";
                s.Save();
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(ws);
            }
            // Byte 0x15 bit 0x20 = SLDF_RUNAS_USER ("Run as administrator").
            byte[] b = File.ReadAllBytes(lnk);
            b[0x15] |= 0x20;
            File.WriteAllBytes(lnk, b);
        }

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception e) { App.Log("open " + target + ": " + e.Message); }
        }

        public static void RevealInExplorer(string file)
        {
            try { Process.Start("explorer.exe", "/select,\"" + file + "\""); }
            catch (Exception e) { App.Log("reveal " + file + ": " + e.Message); }
        }
    }
}
