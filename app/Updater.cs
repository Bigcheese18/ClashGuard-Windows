using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>A published release, as GitHub's latest-release API gives it.</summary>
    sealed class Release
    {
        public string Tag = "";      // v0.4.2
        public Version Version;
        public string Page = "";     // the release page
        public string Notes = "";    // its text (markdown)
        public string ZipName = "", ZipUrl = "";
        public string Sha256;        // from GitHub's asset digest; null when it lists none
        public long ZipSize;
    }

    /// <summary>
    /// 检查更新 and 更新. Asks GitHub for the latest release (at most once a day on its own, any
    /// time when asked), and replaces this folder with it: the zip is checked against the size
    /// and SHA-256 GitHub lists for it and against the release signature (<zip>.sig, see
    /// <see cref="ReleaseSignature"/>; a release without one is not installed), and unpacked under
    /// %TEMP%; then a short PowerShell script waits for ClashGuard to exit, copies the new files
    /// over this folder and starts the new ClashGuard. The kill switch is the system's (WFP filters
    /// and scheduled tasks), so the network stays protected while the tray app is away.
    /// Only GitHub is contacted, with a "ClashGuard/版本" user agent and nothing else about the PC.
    /// </summary>
    static class Updater
    {
        const string Api = "https://api.github.com/repos/liuyun-c/ClashGuard-Windows/releases/latest";
        const string Downloads = Paths.RepoUrl + "/releases/download/";
        public const string ReleasesPage = Paths.RepoUrl + "/releases/latest";

        static string OffPath { get { return Path.Combine(Paths.DataDir, "update-check.off"); } }
        static string CachePath { get { return Path.Combine(Paths.DataDir, "update.txt"); } }
        static string NotifiedPath { get { return Path.Combine(Paths.DataDir, "update-notified.txt"); } }
        public static string LogPath { get { return Path.Combine(Paths.DataDir, "update.log"); } }

        /// <summary>Checks once a day on its own (设置 → 自动检查更新; on by default).</summary>
        public static bool AutoCheck { get { return !File.Exists(OffPath); } }

        public static void SetAutoCheck(bool on)
        {
            if (on) File.Delete(OffPath);
            else File.WriteAllText(OffPath, "");
        }

        public static Version Current { get { return ParseVersion(App.Version); } }

        public static Version ParseVersion(string s)
        {
            s = (s ?? "").Trim().TrimStart('v', 'V');
            int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) s = s.Substring(0, cut);
            Version v;
            if (!Version.TryParse(s, out v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); // 0.4 == 0.4.0
        }

        public static bool IsNewer(Release r)
        {
            Version cur = Current;
            return r != null && r.Version != null && cur != null && r.Version > cur;
        }

        // ------------------------------------------------------------ checking

        /// <summary>The latest release (network; throws on failure). Remembered for <see cref="Cached"/>.</summary>
        public static Release Latest()
        {
            string json = Get(Api, 15000);
            var d = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(json);
            var r = new Release { Tag = Str(d, "tag_name"), Page = Str(d, "html_url"), Notes = Str(d, "body") };
            r.Version = ParseVersion(r.Tag);
            object assets;
            if (d.TryGetValue("assets", out assets) && assets is IEnumerable && !(assets is string))
            {
                foreach (object o in (IEnumerable)assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = Str(a, "name"), url = Str(a, "browser_download_url");
                    if (!name.StartsWith("ClashGuard-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    // only this repo's own release files
                    if (!url.StartsWith(Downloads, StringComparison.OrdinalIgnoreCase)) continue;
                    r.ZipName = name;
                    r.ZipUrl = url;
                    object size;
                    if (a.TryGetValue("size", out size) && size != null) { try { r.ZipSize = Convert.ToInt64(size); } catch { } }
                    string digest = Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = digest.Substring(7).Trim().ToLowerInvariant();
                    break;
                }
            }
            if (r.Version == null) throw new InvalidDataException(L.T("GitHub 返回的版本号看不懂：", "GitHub returned a version number that cannot be read: ") + r.Tag);
            if (!r.Page.StartsWith(Paths.RepoUrl, StringComparison.OrdinalIgnoreCase)) r.Page = ReleasesPage;
            Save(r);
            return r;
        }

        /// <summary>The release found by the last check, and when that was; null before the first.</summary>
        public static Release Cached(out DateTime checkedAt)
        {
            checkedAt = DateTime.MinValue;
            try
            {
                if (!File.Exists(CachePath)) return null;
                string[] l = File.ReadAllLines(CachePath, Encoding.UTF8);
                if (l.Length < 8) return null;
                DateTime.TryParse(l[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out checkedAt);
                var r = new Release { Tag = l[1], Page = l[2], ZipName = l[3], ZipUrl = l[4], Sha256 = l[5].Length > 0 ? l[5] : null };
                long.TryParse(l[6], out r.ZipSize);
                r.Notes = Encoding.UTF8.GetString(Convert.FromBase64String(l[7]));
                r.Version = ParseVersion(r.Tag);
                return r.Version == null ? null : r;
            }
            catch { return null; }
        }

        static void Save(Release r)
        {
            try
            {
                File.WriteAllLines(CachePath, new[]
                {
                    DateTime.Now.ToString("o"), r.Tag, r.Page, r.ZipName, r.ZipUrl, r.Sha256 ?? "", r.ZipSize.ToString(),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(r.Notes ?? "")),
                }, new UTF8Encoding(false));
            }
            catch (Exception e) { App.Log("update cache: " + e.Message); }
        }

        /// <summary>Time for the daily check: on, and the last one is more than 20 hours old.</summary>
        public static bool Due
        {
            get
            {
                if (!AutoCheck) return false;
                DateTime at;
                Cached(out at);
                return (DateTime.Now - at).TotalHours >= 20 || at > DateTime.Now;
            }
        }

        /// <summary>True the first time it is asked about <paramref name="r"/> (one balloon per version).</summary>
        public static bool FirstNotice(Release r)
        {
            try
            {
                if (File.Exists(NotifiedPath) && File.ReadAllText(NotifiedPath).Trim() == r.Tag) return false;
                File.WriteAllText(NotifiedPath, r.Tag);
            }
            catch { }
            return true;
        }

        /// <summary>The release notes as a few short "• " lines for a dialog (markdown list items; headings and links dropped).</summary>
        public static string Summary(Release r, int max = 6)
        {
            var lines = new List<string>();
            foreach (string raw in (r.Notes ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string s = raw.Trim();
                if (!(s.StartsWith("- ") || s.StartsWith("* "))) continue;
                s = s.Substring(2).Replace("**", "").Replace("`", "").Trim();
                if (s.Length == 0) continue;
                if (s.Length > 70) s = s.Substring(0, 68) + "…";
                if (lines.Count == max) { lines.Add("……"); break; }
                lines.Add("• " + s);
            }
            return string.Join("\n", lines);
        }

        // ------------------------------------------------------------ updating

        static string WorkDir { get { return Path.Combine(Path.GetTempPath(), "ClashGuard-update"); } }

        /// <summary>
        /// Downloads and checks the zip, unpacks it, and returns the folder holding the new
        /// ClashGuard.exe. <paramref name="progress"/> gets (bytes so far, total or 0).
        /// Throws on failure, or <see cref="OperationCanceledException"/> once <paramref name="cancel"/> is set.
        /// </summary>
        public static string Download(Release r, Action<long, long> progress, Func<bool> cancel)
        {
            if (r.ZipUrl.Length == 0) throw new InvalidDataException(L.T("这个版本没有附带 ClashGuard 的 zip", "This release has no ClashGuard zip"));
            // The signature covers the file name, and the name carries the version.
            string expected = "ClashGuard-" + r.Tag + ".zip";
            if (!string.Equals(r.ZipName, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("发布页上的文件名（", "The file name on the release page (") + r.ZipName + L.T("）和版本号 ", ") does not match the version ") + r.Tag + L.T(" 对不上，已停止更新", "; the update was stopped"));
            Directory.CreateDirectory(WorkDir);
            string zip = Path.Combine(WorkDir, expected);
            var req = (HttpWebRequest)WebRequest.Create(r.ZipUrl);
            req.Proxy = null; // TUN carries everything, as for the exit checks
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "ClashGuard/" + App.Version;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (FileStream f = File.Create(zip))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : r.ZipSize, got = 0;
                var buf = new byte[64 * 1024];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancel()) throw new OperationCanceledException();
                    f.Write(buf, 0, n);
                    got += n;
                    progress(got, total);
                }
            }

            long len = new FileInfo(zip).Length;
            if (r.ZipSize > 0 && len != r.ZipSize)
                throw new InvalidDataException(L.T("下载不完整（", "The download is incomplete (") + len + L.T(" / ", " / ") + r.ZipSize + L.T(" 字节），再试一次", " bytes). Try again"));
            string hash = ReleaseSignature.Sha256File(zip);
            if (r.Sha256 != null && hash != r.Sha256)
            {
                File.Delete(zip);
                throw new InvalidDataException(L.T("下载的文件和发布页登记的校验值不一样，已丢弃", "The downloaded file does not match the checksum on the release page and was discarded"));
            }
            string sig = DownloadSignature(r);
            if (!ReleaseSignature.Verify(expected, hash, sig))
            {
                File.Delete(zip);
                App.Log("update: signature check failed for " + expected + " sha256=" + hash);
                throw new InvalidDataException(L.T("签名校验没有通过：下载的文件不是 ClashGuard 发布者签名的版本，可能被替换过，已丢弃", "The signature check failed: the download was not signed by ClashGuard's publisher and may have been replaced. It was discarded"));
            }

            string dir = Path.Combine(WorkDir, r.Tag);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            ZipFile.ExtractToDirectory(zip, dir); // refuses entries that point outside dir
            File.Delete(zip);
            string[] exes = Directory.GetFiles(dir, "ClashGuard.exe", SearchOption.AllDirectories);
            if (exes.Length != 1) throw new InvalidDataException(L.T("压缩包里没有找到 ClashGuard.exe", "ClashGuard.exe was not found in the zip"));
            Version v = ParseVersion(FileVersionInfo.GetVersionInfo(exes[0]).ProductVersion);
            if (v == null || v != r.Version)
                throw new InvalidDataException(L.T("压缩包里的程序版本（", "The program version in the zip (") + v + L.T("）和发布的版本（", ") does not match the release (") + r.Tag + L.T("）对不上", ")"));
            string src = Path.GetDirectoryName(exes[0]);
            if (!File.Exists(Path.Combine(src, "scripts", "deploy.ps1"))) throw new InvalidDataException(L.T("压缩包里缺少 scripts 文件夹", "The zip has no scripts folder"));
            return src;
        }

        /// <summary>The release's signature file (<zip>.sig next to the zip), as text.</summary>
        static string DownloadSignature(Release r)
        {
            for (int attempt = 1; ; attempt++)
            {
                var req = (HttpWebRequest)WebRequest.Create(r.ZipUrl + ".sig");
                req.Proxy = null;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;
                req.UserAgent = "ClashGuard/" + App.Version;
                // A fresh connection: the one to github.com from the zip's first request has sat idle
                // through the whole download, and GitHub may have closed it ("connection closed unexpectedly").
                req.KeepAlive = false;
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    {
                        var buf = new byte[8192];
                        int got = 0, n;
                        while (got < buf.Length && (n = s.Read(buf, got, buf.Length - got)) > 0) got += n;
                        if (got == buf.Length) throw new InvalidDataException(L.T("签名文件格式不对，已停止更新", "The signature file is malformed; the update was stopped"));
                        return Encoding.ASCII.GetString(buf, 0, got);
                    }
                }
                catch (WebException e)
                {
                    var resp = e.Response as HttpWebResponse;
                    if (resp != null && (int)resp.StatusCode == 404)
                        throw new InvalidDataException(L.T("这个版本没有附带签名文件，无法确认它出自 ClashGuard 的发布者，已停止自动更新。需要的话，可以到发布页手动下载", "This release has no signature file, so it cannot be confirmed to come from ClashGuard's publisher. The automatic update was stopped. You can download it from the release page yourself"));
                    if (attempt >= 2 || e.Status == WebExceptionStatus.ProtocolError) throw;
                    App.Log("update: signature download, try again: " + e.Message);
                }
            }
        }

        /// <summary>Null when this folder can take the new files; otherwise why not.</summary>
        public static string CannotReplace()
        {
            string dir = Paths.ExeDir;
            if (Paths.ScriptsDir == null || !string.Equals(Path.GetDirectoryName(Paths.ScriptsDir), dir, StringComparison.OrdinalIgnoreCase))
                return L.T("这不是发布包解压出来的文件夹（开发版本），请手动更新。", "This folder is not an unpacked release (a development build). Update it by hand.");
            try
            {
                string probe = Path.Combine(dir, ".update-write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return null;
            }
            catch (Exception e)
            {
                App.Log("update: folder not writable: " + e.Message);
                return L.T("程序所在的文件夹（", "The program's folder (") + dir + L.T("）没有写入权限。把整个 ClashGuard 文件夹移到 D:\\ClashGuard 这类位置，或者手动下载新版解压覆盖。", ") cannot be written to. Move the whole ClashGuard folder somewhere like D:\\ClashGuard, or download the new version and unpack it over the old one yourself.");
            }
        }

        /// <summary>
        /// Starts the script that waits for this process to exit, copies <paramref name="src"/> over
        /// this folder and starts the new ClashGuard. The caller exits right after.
        /// </summary>
        public static void Apply(string src, Release r, string startArgs = null)
        {
            string dst = Paths.ExeDir;
            int pid = Process.GetCurrentProcess().Id;
            var sb = new StringBuilder();
            sb.AppendLine("# ClashGuard " + App.Version + " -> " + r.Tag + ": copies the new release over the program folder, then starts it.");
            sb.AppendLine("$log = " + Q(LogPath));
            sb.AppendLine("function Write-UpdateLog($m) { Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) -Encoding UTF8 }");
            sb.AppendLine("$src = " + Q(src));
            sb.AppendLine("$dst = " + Q(dst));
            sb.AppendLine("Wait-Process -Id " + pid + " -Timeout 60 -ErrorAction SilentlyContinue");
            sb.AppendLine("Start-Sleep -Milliseconds 800");
            sb.AppendLine("& robocopy.exe $src $dst /E /R:10 /W:1 /NP /NFL /NDL /NJH /NJS | Out-Null");
            sb.AppendLine("$code = $LASTEXITCODE");
            sb.AppendLine("if ($code -lt 8) { Write-UpdateLog ('updated " + App.Version + " -> " + r.Tag + " (robocopy ' + $code + ')') }");
            sb.AppendLine("else { Write-UpdateLog ('update " + App.Version + " -> " + r.Tag + " FAILED (robocopy ' + $code + ')') }");
            sb.AppendLine("Start-Process -FilePath (Join-Path $dst 'ClashGuard.exe') -WorkingDirectory $dst" +
                          (string.IsNullOrEmpty(startArgs) ? "" : " -ArgumentList " + Q(startArgs)));
            string ps = Path.Combine(WorkDir, "apply.ps1");
            File.WriteAllText(ps, sb.ToString(), new UTF8Encoding(true)); // with a BOM: Windows PowerShell reads non-ASCII paths right
            var psi = new ProcessStartInfo(Paths.PowerShellExe,
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = WorkDir,
            };
            Process.Start(psi).Dispose();
            App.Log("update: applying " + r.Tag + " from " + src);
        }

        /// <summary>What the last update did, for the log line on the next start (then forgotten).</summary>
        public static string TakeLastResult()
        {
            try
            {
                if (!File.Exists(LogPath)) return null;
                var fi = new FileInfo(LogPath);
                if ((DateTime.Now - fi.LastWriteTime).TotalMinutes > 10) return null;
                string[] l = File.ReadAllLines(LogPath);
                return l.Length == 0 ? null : l[l.Length - 1];
            }
            catch { return null; }
        }

        static string Q(string s) { return "'" + s.Replace("'", "''") + "'"; }

        static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d != null && d.TryGetValue(key, out o) && o != null ? o.ToString() : "";
        }

        static string Get(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "ClashGuard/" + App.Version;
            req.Accept = "application/vnd.github+json";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (var rd = new StreamReader(s, Encoding.UTF8))
                return rd.ReadToEnd();
        }

        /// <summary>A network failure in plain words.</summary>
        public static string Explain(Exception e)
        {
            var we = e as WebException;
            if (we != null)
            {
                var resp = we.Response as HttpWebResponse;
                if (resp != null && (int)resp.StatusCode == 404) return L.T("GitHub 上还没有发布版本", "There is no release on GitHub yet");
                if (resp != null && (int)resp.StatusCode == 403) return L.T("GitHub 暂时拒绝了请求（访问太频繁），过一会儿再试", "GitHub turned the request down for now (too many requests). Try again later");
                switch (we.Status)
                {
                    case WebExceptionStatus.Timeout: return L.T("连接 GitHub 超时", "Connecting to GitHub timed out");
                    case WebExceptionStatus.NameResolutionFailure: return L.T("解析不了 GitHub 的域名", "Cannot resolve GitHub's domain name");
                    case WebExceptionStatus.ConnectFailure: return L.T("连不上 GitHub", "Cannot connect to GitHub");
                    case WebExceptionStatus.TrustFailure: return L.T("GitHub 的证书验证没通过", "GitHub's certificate did not verify");
                }
                return L.T("网络错误：", "Network error: ") + we.Message;
            }
            return e.Message;
        }
    }

    /// <summary>The download's progress: a bar, the size so far, and 取消.</summary>
    sealed class UpdateForm : Form
    {
        readonly Release _r;
        readonly Label _what;
        readonly ProgressStrip _bar;
        volatile bool _cancel;
        public string Folder;     // the unpacked release, once done
        public Exception Error;

        public UpdateForm(Release r)
        {
            _r = r;
            Theme.Window(this);
            Text = L.T("ClashGuard · 更新", "ClashGuard · Update");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterScreen;
            int pad = Ui.Px(24), w = Ui.Px(420);
            var title = new Label
            {
                Text = L.T("正在下载 ClashGuard ", "Downloading ClashGuard ") + r.Tag, Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold), AutoSize = true,
                Location = new Point(pad, pad), ForeColor = Theme.Text, BackColor = Color.Transparent,
            };
            _bar = new ProgressStrip { Location = new Point(pad, title.Bottom + Ui.Px(40)), Size = new Size(w - pad * 2, Ui.Px(6)) };
            _what = new Label
            {
                Text = L.T("正在连接 GitHub…", "Connecting to GitHub…"), AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Color.Transparent,
                Location = new Point(pad, _bar.Bottom + Ui.Px(8)),
            };
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            body.Controls.Add(title);
            body.Controls.Add(_bar);
            body.Controls.Add(_what);
            var bar = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Rail };
            var cancel = new FlatButton(L.T("取消", "Cancel")) { MinimumSize = new Size(Ui.Px(84), 0) };
            cancel.Size = cancel.GetPreferredSize(Size.Empty);
            cancel.Location = new Point(w - pad - cancel.Width, (bar.Height - cancel.Height) / 2);
            cancel.Click += (s, e) => { _cancel = true; cancel.Enabled = false; _what.Text = L.T("正在取消…", "Cancelling…"); };
            bar.Controls.Add(cancel);
            CancelButton = cancel;
            Controls.Add(body);
            Controls.Add(bar);
            ClientSize = new Size(w, _what.Bottom + pad + bar.Height);
            title.Top = pad;
            _bar.Top = title.Bottom + Ui.Px(18);
            _what.Top = _bar.Bottom + Ui.Px(8);
            ClientSize = new Size(w, _what.Bottom + pad + bar.Height);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var t = new Thread(() =>
            {
                try
                {
                    Folder = Updater.Download(_r, (got, total) => Post(() =>
                    {
                        _bar.Value = total > 0 ? (float)got / total : 0;
                        _what.Text = Mb(got) + (total > 0 ? L.T(" / ", " / ") + Mb(total) : "");
                    }), () => _cancel);
                    Post(() => { _what.Text = L.T("已下载，签名校验通过。", "Downloaded; the signature checks out."); DialogResult = DialogResult.OK; Close(); });
                }
                catch (Exception ex)
                {
                    Error = ex;
                    Post(() => { DialogResult = _cancel ? DialogResult.Cancel : DialogResult.Abort; Close(); });
                }
            }) { IsBackground = true, Name = "update download" };
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // the × while downloading: stop it, and close once the thread notices
            if (DialogResult == DialogResult.None) { _cancel = true; e.Cancel = true; _what.Text = L.T("正在取消…", "Cancelling…"); return; }
            base.OnFormClosing(e);
        }

        void Post(Action a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        static string Mb(long bytes) { return (bytes / 1048576.0).ToString("0.0") + " MB"; }

        /// <summary>A thin rounded bar filled to <see cref="Value"/> (0-1).</summary>
        sealed class ProgressStrip : Painted
        {
            float _v;
            public float Value { get { return _v; } set { _v = Math.Max(0, Math.Min(1, value)); Invalidate(); } }

            protected override void OnPaint(PaintEventArgs e)
            {
                ClearBack(e.Graphics);
                Theme.FillRound(e.Graphics, ClientRectangle, Height / 2, Theme.Hover);
                int fw = (int)(Width * _v);
                if (fw >= Height) Theme.FillRound(e.Graphics, new Rectangle(0, 0, fw, Height), Height / 2, Theme.Accent);
            }
        }
    }
}
