using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ClashGuard
{
    /// <summary>
    /// Who else can change the program folder. ClashGuard runs the scripts in it with admin rights
    /// (UAC), and turning protection on copies the kill switch's scripts from it into
    /// C:\Program Files\ClashGuard, where SYSTEM runs them every minute: an account that can write
    /// here can get those rights. A folder made on a second drive usually inherits
    /// "Authenticated Users: Modify" from the drive's root.
    /// scripts\harden_appdir.ps1 (run by deploy.ps1, and by 设置 → 收紧权限) leaves write access to
    /// administrators, SYSTEM and the user who runs ClashGuard. Keep its rules and these in step.
    /// </summary>
    static class FolderAcl
    {
        public sealed class Result
        {
            public string Dir;
            public List<string> Writers = new List<string>(); // other accounts that can change something in it
            public List<string> Personal = new List<string>(); // those of them that are people's accounts (the diagnostics hide these)
            public string Refuse;   // why harden_appdir.ps1 would leave the folder alone; null when it would fix it
            public string Error;    // the check itself failed
            public bool Ok { get { return Error == null && Writers.Count == 0; } }
        }

        // SYSTEM, Administrators, TrustedInstaller, CREATOR OWNER (stands for whoever creates a file)
        static readonly string[] Trusted =
        {
            "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", "S-1-3-0",
        };

        // The release zip's folders, and data\ (the fallback data folder next to the exe).
        static readonly string[] ReleaseDirs = { "config", "docs", "runtimes", "scripts", "data" };

        const int WriteMask = (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete |
                                    FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
                                    FileSystemRights.TakeOwnership)
                              | 0x10000000 | 0x40000000; // GENERIC_ALL, GENERIC_WRITE (in inherit-only entries)

        public static string UserSid
        {
            get { using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }

        /// <summary>The release folder this exe runs from (scripts\ next to it); null for a dev build.</summary>
        public static string ReleaseDir
        {
            get
            {
                string root = Paths.RootDir;
                return root != null && string.Equals(root.TrimEnd('\\'), Paths.ExeDir, StringComparison.OrdinalIgnoreCase) ? Paths.ExeDir : null;
            }
        }

        static readonly object Gate = new object();
        static Result _cached;
        static DateTime _cachedAt;
        static int _generation;

        /// <summary>The release folder's check, at most every 10 minutes; null for a dev build.</summary>
        public static Result Cached()
        {
            int gen;
            lock (Gate)
            {
                if (_cached != null && (DateTime.Now - _cachedAt).TotalMinutes < 10 && _cachedAt <= DateTime.Now) return _cached;
                gen = _generation;
            }
            string dir = ReleaseDir;
            Result r = dir == null ? null : Check(dir);
            lock (Gate)
            {
                if (gen == _generation) // not forgotten meanwhile
                {
                    _cached = r;
                    _cachedAt = DateTime.Now;
                }
            }
            return r;
        }

        /// <summary>Check again on the next status refresh (after 收紧权限 or 开启保护).</summary>
        public static void Forget()
        {
            lock (Gate)
            {
                _cached = null;
                _generation++;
            }
        }

        public static Result Check(string dir)
        {
            var r = new Result { Dir = dir };
            try
            {
                string me = UserSid;
                var sids = new List<string>();
                var root = new DirectoryInfo(dir);
                Scan(root, me, sids);
                int n = 0;
                foreach (FileSystemInfo fi in root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                {
                    if (++n > 5000) break;
                    Scan(fi, me, sids);
                }
                r.Writers = sids.Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                r.Personal = sids.Where(s => s.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase))
                                 .Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                r.Refuse = WhyNot(dir);
            }
            catch (Exception e) { r.Error = e.Message; }
            return r;
        }

        static void Scan(FileSystemInfo fi, string me, List<string> sids)
        {
            FileSystemSecurity s;
            var dirInfo = fi as DirectoryInfo;
            try
            {
                s = dirInfo != null
                    ? (FileSystemSecurity)dirInfo.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                    : ((FileInfo)fi).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            }
            catch (UnauthorizedAccessException) { return; } // unreadable to us: not ours to judge
            foreach (FileSystemAccessRule rule in s.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow || ((int)rule.FileSystemRights & WriteMask) == 0) continue;
                string sid = rule.IdentityReference.Value;
                if (!IsTrusted(sid, me) && !sids.Contains(sid)) sids.Add(sid);
            }
            // The owner can always change the permissions.
            var owner = s.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner != null && !IsTrusted(owner.Value, me) && !sids.Contains(owner.Value)) sids.Add(owner.Value);
        }

        static bool IsTrusted(string sid, string me)
        {
            return string.Equals(sid, me, StringComparison.OrdinalIgnoreCase) || Trusted.Contains(sid, StringComparer.OrdinalIgnoreCase);
        }

        static string Name(string sid)
        {
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch { return sid; }
        }

        /// <summary>
        /// Why harden_appdir.ps1 would leave <paramref name="dir"/> alone (it changes only a folder of
        /// ClashGuard's own); null when it would fix it. Same rules as the script's Get-Refusal.
        /// </summary>
        public static string WhyNot(string dir)
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\');
            if (!Directory.Exists(full)) return L.T("文件夹不存在", "the folder does not exist");
            if (string.Equals(Path.GetPathRoot(full).TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase)) return L.T("程序放在了磁盘的根目录", "the program is in the root of a drive");
            if (!Path.GetFileName(full).StartsWith("ClashGuard", StringComparison.OrdinalIgnoreCase)) return L.T("程序所在文件夹的名字不是以 ClashGuard 开头", "the program's folder name does not start with ClashGuard");
            if (!File.Exists(Path.Combine(full, "ClashGuard.exe")) || !File.Exists(Path.Combine(full, "scripts", "deploy.ps1")))
                return L.T("文件夹中没有 ClashGuard.exe 和 scripts\\deploy.ps1", "the folder does not hold ClashGuard.exe and scripts\\deploy.ps1");
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            if ((full + "\\").StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return L.T("程序放在了 Windows 文件夹中", "the program is inside the Windows folder");
            List<string> other = new DirectoryInfo(full).GetDirectories()
                .Select(d => d.Name).Where(n => !ReleaseDirs.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (other.Count > 0) return L.T("文件夹中还有其他程序的文件夹（", "the folder also holds folders of other programs (") + string.Join(L.T("、", ", "), other.Take(3)) + (other.Count > 3 ? L.T(" 等", " etc.") : "") + L.T("）", ")");
            return null;
        }

        /// <summary>One line for the diagnostics and --folder-acl.</summary>
        public static string Describe(Result r)
        {
            if (r == null) return L.T("开发版本，不检查", "development build, not checked");
            if (r.Error != null) return L.T("检查失败：", "check failed: ") + r.Error;
            if (r.Writers.Count == 0) return L.T("只有管理员、SYSTEM 和当前用户可以修改", "only administrators, SYSTEM and the current user can change it");
            return L.T("其他账户也能修改：", "other accounts can change it too: ") + string.Join(L.T("，", ", "), r.Writers) + (r.Refuse != null ? L.T("（不能自动收紧：", " (cannot be tightened automatically: ") + r.Refuse + L.T("）", ")") : "");
        }
    }
}
