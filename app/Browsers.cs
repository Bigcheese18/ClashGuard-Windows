using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClashGuard
{
    /// <summary>
    /// The browsers' WebRTC settings deploy.ps1 makes (scripts\browsers.ps1): the Chrome and
    /// Edge policies, and relay_only in user.js of every Firefox profile. Only reads.
    /// </summary>
    static class Browsers
    {
        public const string Wanted = "disable_non_proxied_udp";

        static readonly Regex RelayOnly = new Regex(@"user_pref\(\s*""media\.peerconnection\.ice\.relay_only""\s*,\s*true\s*\)", RegexOptions.Compiled);

        public static string Policy(string key, string name)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v == null ? null : v.ToString();
                }
            }
            catch { return null; }
        }

        public static string Chrome { get { return Policy(@"SOFTWARE\Policies\Google\Chrome", "WebRtcIPHandling"); } }
        public static string Edge { get { return Policy(@"SOFTWARE\Policies\Microsoft\Edge", "WebRtcLocalhostIpHandling"); } }

        /// <summary>Chrome or Edge is installed (App Paths, machine or user).</summary>
        public static bool Installed(string exe)
        {
            foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                        if (k != null) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>The folders of this user's Firefox profiles (profiles.ini), only those that exist.</summary>
        public static List<string> FirefoxProfiles()
        {
            var found = new List<string>();
            try
            {
                string bas = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox");
                string ini = Path.Combine(bas, "profiles.ini");
                if (!File.Exists(ini)) return found;
                string path = null;
                bool relative = true;
                foreach (string raw in File.ReadAllLines(ini).Concat(new[] { "[" }))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("["))
                    {
                        if (path != null)
                        {
                            string dir = relative ? Path.Combine(bas, path.Replace('/', '\\')) : path.Replace('/', '\\');
                            if (Directory.Exists(dir) && !found.Contains(dir, StringComparer.OrdinalIgnoreCase)) found.Add(dir);
                        }
                        path = null;
                        relative = true;
                    }
                    else if (line.StartsWith("Path=", StringComparison.OrdinalIgnoreCase)) path = line.Substring(5).Trim();
                    else if (Regex.IsMatch(line, @"^IsRelative\s*=\s*0")) relative = false;
                }
            }
            catch (Exception e) { App.Log("firefox profiles: " + e.Message); }
            return found;
        }

        /// <summary>How many of this user's Firefox profiles have relay_only in user.js.</summary>
        public static int FirefoxRelayOnly(List<string> profiles)
        {
            int n = 0;
            foreach (string dir in profiles)
            {
                try
                {
                    string js = Path.Combine(dir, "user.js");
                    if (File.Exists(js) && RelayOnly.IsMatch(File.ReadAllText(js, Encoding.UTF8))) n++;
                }
                catch { }
            }
            return n;
        }
    }

    /// <summary>
    /// The programs the user lets go out directly, around the proxy and with the real IP
    /// (direct-apps.txt in the admin-only guard dir; scripts\direct_apps.ps1 writes it).
    /// </summary>
    static class DirectApps
    {
        /// <summary>Previews: these paths count as existing programs with these names.</summary>
        public static Dictionary<string, string> PreviewNames;

        public static bool Exists(string path) { return (PreviewNames != null && PreviewNames.ContainsKey(path)) || File.Exists(path); }

        public static List<string> Read()
        {
            var list = new List<string>();
            try
            {
                if (File.Exists(Paths.DirectAppsFile))
                    foreach (string line in File.ReadAllLines(Paths.DirectAppsFile, Encoding.UTF8))
                    {
                        string p = line.Trim();
                        if (p.Length > 0 && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
                    }
            }
            catch (Exception e) { App.Log("direct apps: " + e.Message); }
            return list;
        }

        /// <summary>Why this file cannot go direct; null when it can.</summary>
        public static string Refuse(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return L.T("找不到这个文件。", "This file does not exist.");
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return L.T("只能选择程序文件（.exe）。", "Only program files (.exe) can be chosen.");
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
                return L.T("Windows 自带的程序不能设为直连：svchost.exe、powershell.exe 这类程序会替很多别的程序联网，放行它们等于关闭断网保护。", "Windows' own programs cannot go direct: programs like svchost.exe and powershell.exe connect on behalf of many others, so letting them through would turn protection off.");
            string name = Path.GetFileName(path).ToLowerInvariant();
            if (name == "clashguard.exe" || name.StartsWith("verge-mihomo") || name.StartsWith("clash-verge"))
                return L.T("Clash Verge 和 ClashGuard 自己的程序不需要设置，断网保护本来就放行代理内核。", "Clash Verge and ClashGuard's own programs need no setting: protection always lets the proxy core through.");
            return null;
        }

        /// <summary>The program's own name (its file description), else the file name.</summary>
        public static string Name(string path)
        {
            string preview;
            if (PreviewNames != null && PreviewNames.TryGetValue(path, out preview)) return preview;
            try
            {
                string d = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(path);
        }
    }
}
