using System;
using System.Diagnostics;
using System.IO;

namespace ClashGuard
{
    /// <summary>Fixed locations shared with the PowerShell scripts.</summary>
    static class Paths
    {
        // The scripts hard-code this directory; keep the two in sync.
        public const string GuardDir = @"C:\Program Files\ClashGuard";

        public static string OffScript { get { return Path.Combine(GuardDir, "off.ps1"); } }
        public static string RestoreScript { get { return Path.Combine(GuardDir, "restore.ps1"); } }
        /// <summary>Left by 恢复到部署前 (restore.ps1); with no off.ps1 it means the user undid the deployment.</summary>
        public static string RestoreLog { get { return Path.Combine(GuardDir, "restore.log"); } }
        public static string WatchdogScript { get { return Path.Combine(GuardDir, "watchdog.ps1"); } }
        public static string OffFlag { get { return Path.Combine(GuardDir, "off.flag"); } }
        /// <summary>When a pause (暂停保护, scripts\pause.ps1) ends, in UTC; the watchdog puts the filters back then.</summary>
        public static string PauseFile { get { return Path.Combine(GuardDir, "pause-until.txt"); } }
        public static string WatchdogLog { get { return Path.Combine(GuardDir, "watchdog.log"); } }
        /// <summary>The programs set to go direct (written by scripts\direct_apps.ps1, read by the watchdog).</summary>
        public static string DirectAppsFile { get { return Path.Combine(GuardDir, "direct-apps.txt"); } }

        public static string PowerShellExe
        {
            get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); }
        }

        public static string VergeDataDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "io.github.clash-verge-rev.clash-verge-rev");
            }
        }

        static string _dataDir;

        static string PreferredDataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClashGuard"); }
        }

        /// <summary>True when AppData was not writable, a sign that antivirus is boxing this exe in.</summary>
        public static bool DataDirIsFallback
        {
            get { return !string.Equals(DataDir, PreferredDataDir, StringComparison.OrdinalIgnoreCase); }
        }

        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        public static bool OnDesktop
        {
            get
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory).TrimEnd('\\') + "\\";
                return (ExeDir + "\\").StartsWith(desk, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Settings, the app log and script run logs. Some antivirus (seen with
        /// Kingsoft/金山毒霸) blocks unknown exes on the Desktop from writing to AppData,
        /// Temp or Documents, so fall back to a data\ folder next to the exe.
        /// </summary>
        public static string DataDir
        {
            get
            {
                if (_dataDir != null) return _dataDir;
                string[] candidates =
                {
                    PreferredDataDir,
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"),
                    Path.Combine(Path.GetTempPath(), "ClashGuard"),
                };
                foreach (string c in candidates)
                {
                    try
                    {
                        Directory.CreateDirectory(c);
                        string probe = Path.Combine(c, ".write-test");
                        File.WriteAllText(probe, "ok");
                        File.Delete(probe);
                        _dataDir = c;
                        return c;
                    }
                    catch { }
                }
                _dataDir = candidates[candidates.Length - 1];
                return _dataDir;
            }
        }

        public static string RunsDir
        {
            get
            {
                string d = Path.Combine(DataDir, "runs");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static string BackupRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "clash-guard-backup"); }
        }

        static string _scriptsDir;
        static bool _scriptsSearched;

        /// <summary>
        /// The repo's scripts\ folder (holds deploy.ps1). In a release it sits next to
        /// ClashGuard.exe; in a dev build the exe is under app\bin\..., so walk up.
        /// </summary>
        public static string ScriptsDir
        {
            get
            {
                if (_scriptsSearched) return _scriptsDir;
                _scriptsSearched = true;
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 7 && !string.IsNullOrEmpty(dir); i++)
                {
                    string s = Path.Combine(dir, "scripts");
                    if (File.Exists(Path.Combine(s, "deploy.ps1"))) { _scriptsDir = s; break; }
                    dir = Path.GetDirectoryName(dir.TrimEnd('\\'));
                }
                return _scriptsDir;
            }
        }

        /// <summary>Repo / release root (parent of scripts\), or null.</summary>
        public static string RootDir
        {
            get { return ScriptsDir == null ? null : Path.GetDirectoryName(ScriptsDir); }
        }

        public static string FindClashVergeExe()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("clash-verge"))
                {
                    try { if (p.MainModule != null) return p.MainModule.FileName; }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Clash Verge\clash-verge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Clash Verge\clash-verge.exe"),
                @"D:\Clash Verge\clash-verge.exe",
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return null;
        }

        public const string RepoUrl = "https://github.com/liuyun-c/ClashGuard-Windows";
    }
}
