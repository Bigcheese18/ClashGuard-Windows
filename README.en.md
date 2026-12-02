# ClashGuard Windows

**English** | [中文](README.md)

**In one sentence:** on Windows 11, use Clash Verge Rev (Mihomo core) so that domestic (CN) traffic goes direct, everything overseas goes out through a residential IP, and if the proxy dies the machine goes offline instead of silently leaking your real IP.

```
Browser / terminal / any app
        │  all traffic enters the virtual adapter Meta (TUN)
        ▼
   Mihomo rules ──CN──► DIRECT (your home IP)
        │
        └──overseas──► residential SOCKS5 ──(via dialer-proxy)──► jump node ──► website
                                                                 (site sees the residential IP)

   Windows Firewall: default outbound Block, only TUN / proxy core / LAN allowed
   → if the proxy or TUN dies, normal apps get "no network" instead of falling back to the real IP
```

The diagram shows the default **chained** mode (residential reached through a jump node). You can also choose **direct** ("直连": jump only, no residential; use it while you have none yet), or **residential only** ("只用住宅": no jump, this PC connects straight to the residential); see [Connection modes](#connection-modes). The AI asks which one before deploying.

> Not an official Clash Verge project. No nodes, subscriptions or residential proxies included. Every `<...>` in `config/guard.example.yaml` is a placeholder.

---

## Contents

- [One-sentence deploy (send to an AI)](#one-sentence-deploy-send-to-an-ai)
- [What you need](#what-you-need)
- [Connection modes](#connection-modes)
- [Deploy flow: what the AI does, what you click](#deploy-flow-what-the-ai-does-what-you-click)
- [How it works (short version)](#how-it-works-short-version)
- [What each file does](#what-each-file-does)
- [What ends up on the machine](#what-ends-up-on-the-machine)
- [Daily use: check, turn off, roll back](#daily-use-check-turn-off-roll-back)
- [12 acceptance tests](#12-acceptance-tests)
- [Pitfalls (tested)](#pitfalls-tested)
- [Disclaimer](#disclaimer)

---

## One-sentence deploy (send to an AI)

> No AI assistant? Download the zip from [Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) and use the **deploy wizard** in the tray app `ClashGuard.exe`: paste your node links and click through. See [Daily use](#daily-use-check-turn-off-roll-back).

Install any AI coding agent that can run PowerShell (Claude Code / Codex / Cursor ...) on the new machine, **fill in the brackets**, and send:

> Follow AI_DEPLOY.en.md in https://github.com/Bigcheese18/ClashGuard-Windows to deploy ClashGuard on this Windows 11 machine.
> Connection mode: chained / direct (jump only) / residential only (if omitted, the AI asks first)
> Jump node: `<share link such as hysteria2://... or vless://..., or host/port/password>` (not needed for residential only)
> Residential SOCKS5: `<host:port:user:pass>`
> When done, run acceptance.ps1 (1-8, 12) and disruptive.ps1 (9-11) and give me the 12 results as a table.

The AI follows [`AI_DEPLOY.en.md`](AI_DEPLOY.en.md) step by step: check environment → ask for the connection mode → install Clash Verge → build and install the profile → wait for your two clicks → install the kill switch → run acceptance → report. You only need to:

1. click through the Clash Verge installer and UAC prompts;
2. in Clash Verge, click "Install Service" once and enable TUN (screenshots below);
3. click "Yes" on the UAC prompt when the deploy script needs admin.

> Credentials: the AI only writes your node/residential details to `%TEMP%\guard.yaml` and the Clash Verge profile folder. Never committed, never logged.

## What you need

| Item | Notes |
|---|---|
| Windows 11 (or Windows 10 22H2+) | Built-in Windows PowerShell 5.1 is enough |
| An administrator account | The kill switch changes the firewall and registers SYSTEM tasks |
| One jump node (chained only) | Hysteria2, VLESS+REALITY or anything Mihomo supports; the template has 2 slots, 1 is fine; not needed for residential only |
| A residential SOCKS5 | host / port / username / password; TCP only |
| GitHub access | To download this repo and the Clash Verge installer; use a phone hotspot or a temporary proxy if blocked |

You do not need Clash Verge, git or Python beforehand; the AI handles it.

## Connection modes

| Mode | Path | Needs | Template |
|---|---|---|---|
| Chained (recommended) | PC → jump node → residential SOCKS5 → website | jump node + residential SOCKS5 | `config/guard.example.yaml` |
| Direct ("直连", no residential) | PC → jump node → website | jump nodes only; websites see the jump's IP (usually a datacenter IP) | `config/guard.example.yaml` with the residential removed |
| Residential only ("只用住宅", no jump) | PC → residential SOCKS5 → website | residential SOCKS5 only (the provider must accept direct connections from your network) | `config/guard.direct.example.yaml` |

Residential only is simpler, but SOCKS5 itself is not encrypted: the username/password and the domains you visit cross your local network in clear text, the residential provider sees your real IP, and cross-border SOCKS5 is more likely to be throttled or cut. If unsure, use chained. With direct (jump only), websites see the jump's IP (usually a datacenter IP): it gets the kill switch deployed now, and a residential added later in the node manager turns it into chained without redeploying. The kill switch, DNS and routing rules are identical in all three modes; only where overseas traffic leaves differs.

## Deploy flow: what the AI does, what you click

| Step | Who | What | Files |
|---|---|---|---|
| 1 | AI | Check OS, admin rights, other proxy apps / Tailscale | — |
| 2 | AI + you | Install Clash Verge Rev (you click installer/UAC), open once, quit | — |
| 3 | AI | Ask for the connection mode, fill the matching template → `%TEMP%\guard.yaml`, install as the current Clash Verge profile | `config/guard.example.yaml` or `config/guard.direct.example.yaml`, `scripts/install_profile.ps1` |
| 4 | **You** | Clash Verge → Settings → Virtual NIC mode → Install Service → enable TUN | screenshots below |
| 5 | AI (admin) | One-shot deploy: cutover → backup → WebRTC policy → kill switch → tests 1-8 and 12 | `scripts/deploy.ps1` |
| 6 | AI (admin) | Disruptive tests 9-11 (brief outages, auto-restored after each) | `scripts/disruptive.ps1` |
| 7 | AI | Report 12 results plus off/rollback commands | — |

Step 4:

![TUN mode needs the system service: click "Install Service"](docs/images/clash-verge-install-service.png)

![Target state after deploy: TUN on, auto-launch on, IPv6 off, system proxy off](docs/images/clash-verge-tun-switch.png)

To do it by hand and understand every command, see [`docs/INSTALL.en.md`](docs/INSTALL.en.md) (semi-automatic) or [`docs/manual.md`](docs/manual.md) (fully manual, Chinese).

## How it works (short version)

A plain TUN only **points the default route at the virtual adapter**. It says nothing about what happens when that fails. Four leaks we reproduced:

| Leak | What happens | How ClashGuard closes it |
|---|---|---|
| Proxy / TUN dies | Windows falls back to the WLAN default route; apps use the real IP | Firewall **default outbound Block**; only TUN adapter, proxy core, loopback, LAN, DHCP allowed |
| Existing Allow rules | An explicit Allow beats the default Block; ToDesk, svchost, Store apps etc. bypass it | Back up and **disable every existing outbound Allow** (144 on our test box); stop services that create dynamic Allow rules (SharedAccess/SSDP/UPnP/fdPHost) |
| Chrome WebRTC | WebRTC binds UDP to the WLAN IP, bypassing the TUN | Chrome policy `WebRtcIPHandling=disable_non_proxied_udp`; the kill switch blocks those packets as well |
| Overseas UDP sent DIRECT by the core | The residential SOCKS5 is TCP only (`udp: false`). When a rule's proxy cannot carry UDP, mihomo skips that rule, and past the last one it uses `DIRECT`: QUIC (HTTP/3), WebRTC and game UDP leave with the real IP, and the core itself is allowed through the firewall | The templates `REJECT` all UDP bound overseas (browsers fall back to TCP through the residential); only NTP goes direct. Test 12 measures it with STUN; the tray checks every 5 minutes |

Plus:

- **Self-healing**: two SYSTEM scheduled tasks (every 1 min, every 5 min, and at boot) re-add rules, re-apply Block and re-disable Allow rules that came back.
- **Reversible**: full backup before any change; `off.ps1` turns the kill switch off; `restore.ps1` returns to the pre-deploy state; any failure rolls back automatically so the network ends up working.

Full design (traffic path, DNS, why firewall ordering matters, watchdog, what each test proves): [`docs/architecture.md`](docs/architecture.md) (Chinese).

## What each file does

```
ClashGuard-Windows/
├─ .github/workflows/build.yml  CI: build and run app\test.ps1 on every push; a v* tag packages the zip into that release
├─ AI_DEPLOY.md / .en.md        Runbook for the AI (steps, success criteria, don'ts)
├─ app/                         Tray app ClashGuard.exe (C#, .NET Framework 4.8, built into Win10/11)
│  ├─ build.ps1                 Build and package into dist\ClashGuard\ plus a zip
│  ├─ test.ps1                  Regression test: fake links → profile / node-manager edits → validated by the mihomo core
│  ├─ StatusForm.cs             Main window (resizable): the side bar switches pages; the overview has state, the three sites' scores, what each site sees, the kill switch (toggle, runtime, last test run)
│  ├─ Dashboard.cs              The main window's own controls: side bar items, status banner, route map, score cards, exit check rows
│  ├─ History.cs                "过去 24 小时" (last 24 hours): records state changes (states and times only), drawn as a timeline and figures
│  ├─ Updater.cs                Update check, download and verification of the release zip, replacing the program folder and restarting
│  ├─ Dialog.cs                 The app's own dark dialogs (in place of the system's white message box)
│  ├─ Pages.cs                  Pages on the right of the main window: embedded web pages (WebView2: IPSuper, IPPure, ip.net.coffee), the tool windows set inside, settings and other card pages
│  ├─ Theme.cs / Widgets.cs     Colours, fonts and owner-drawn controls (cards, buttons, toggle, lists, route view)
│  ├─ Preview.cs                Screenshot previews (--preview-status / -run / -wizard / -nodes / -dialog; sample data, nothing runs)
│  ├─ screenshots.ps1           Regenerates the README screenshots (docs\images\ui-*.png) from the previews
│  ├─ ExitWatch.cs              Exit IP change logic (first IP only recorded, a change needs a second sighting, node-manager switches excluded)
│  ├─ WizardForm.cs             Deploy wizard (the AI_DEPLOY.md steps, clicked through)
│  ├─ NodesForm.cs              Node manager: add/remove jumps, several residential exits (pick one), residential addresses used by anti-detect browsers, switch chained / direct / residential only (protection stays on)
│  ├─ ProfileEditor.cs          Edits the nodes and residential rules of the current profile in place; every other line is kept
│  ├─ LinkParser.cs             Parses share links (hysteria2 / vless+REALITY / trojan / ss / vmess) and residential SOCKS5
│  ├─ ProfileBuilder.cs         Fills the config/ template (rules, DNS, TUN kept as is)
│  ├─ Probe.cs                  Reads state: firewall, TUN, service, watchdog, CN/overseas exit IP, Claude's exit, IPPure, ip.net.coffee and ip-api.com verdicts on the IP
│  ├─ Stun.cs                   Overseas UDP check: STUN requests through the TUN the way WebRTC / QUIC go; CN servers as the control, overseas ones must see the residential IP or nothing
│  ├─ Runner.cs                 Runner page (on the right of the main window): calls the scripts below (UAC when needed), live log + test results
│  └─ Diagnostics.cs            Diagnostics zip (passwords, node addresses, user name removed; public IPs cut to two octets)
├─ config/
│  ├─ guard.example.yaml        Sanitized profile template (chained): jump + residential, rules, DNS, TUN
│  └─ guard.direct.example.yaml Sanitized profile template (residential only): no jump, otherwise identical
├─ scripts/
│  ├─ install_profile.ps1       Install the filled YAML as the current profile; turn on TUN/auto-launch, off DNS override
│  ├─ deploy.ps1          [admin] One-shot entry point; calls the scripts below in order
│  ├─ cutover.ps1         [admin] Stop v2rayN/sing-box, clear system proxy, fix Clash Verge config, restart and verify
│  ├─ create_clash_guard_backup.ps1  Back up client configs/firewall/services/system proxy; generate a matching restore.ps1
│  ├─ killswitch_install.ps1 [admin] Kill switch: add allows → disable old Allow rules → stop services → default Block → watchdog
│  ├─ killswitch_watchdog.ps1  The watchdog (installed as C:\Program Files\ClashGuard\watchdog.ps1)
│  ├─ killswitch_off.ps1     [admin] Turn off the kill switch (installed as ...\ClashGuard\off.ps1)
│  ├─ restore.ps1            [admin] Return to the pre-deploy state (installed as ...\ClashGuard\restore.ps1)
│  ├─ acceptance.ps1         Tests 1-8 and 12 (normal user is fine)
│  ├─ stun.ps1               STUN probe for test 12 (loaded by acceptance.ps1)
│  ├─ disruptive.ps1         [admin] Tests 9-11: dead node / stop service / quit GUI, auto-restore
│  └─ harden_paths.ps1       [optional] Tighten Clash Verge folder ACLs so normal processes cannot swap allowed exes
└─ docs/
   ├─ architecture.md        Design deep-dive (start here if you are a developer)
   ├─ INSTALL.en.md          Semi-automatic install
   ├─ manual.md              Fully manual steps + adding jump nodes / residential IPs
   ├─ acceptance.md          What each test means and how it is judged
   ├─ emergency.md           Offline first aid (print it / photograph it)
   ├─ audit-findings.md      Issues found during audit and their fixes
   └─ requirements.md        Original requirements
```

## What ends up on the machine

| Location | Content |
|---|---|
| `C:\Program Files\ClashGuard\` | `watchdog.ps1`, `off.ps1`, `restore.ps1`, `acceptance.ps1`; original snapshots `firewall-*.json`; `backup-path.txt` (first backup); logs |
| `%USERPROFILE%\clash-guard-backup\deploy-<time>\` | Pre-deploy backup + its own `restore.ps1` + `deploy.log` |
| Firewall group `ClashGuard` | `ClashGuard Core ...` (core/service exes), `TUN Meta`, `Loopback`, `LAN`, `DHCP` |
| Firewall profiles | Domain/Private/Public all Enabled, default inbound/outbound Block |
| Scheduled tasks `ClashGuard` / `ClashGuardRepair` | Watchdog running as SYSTEM |
| Clash Verge | Profile `guard` current; TUN and auto-launch on; DNS override and IPv6 off |
| Registry | Chrome policy `WebRtcIPHandling`; Clash Verge auto-launch under `HKCU\...\Run` |
| Desktop | `ClashGuard 恢复网络` ("restore network") shortcut: runs `off.ps1` as admin; use it when the tray won't open |
| If you use the tray app | `%APPDATA%\ClashGuard\` (tray log, script run logs); ClashGuard auto-start under `HKCU\...\Run` (can be turned off in the tray menu) |

## Daily use: check, turn off, roll back

**Easiest: the tray app `ClashGuard.exe`.** Day-to-day status and on/off live here; on first use it opens a **deploy wizard**, so no AI agent is needed.

<p>
  <img src="docs/images/ui-main.png" alt="Main window: side bar (IP check sites, node manager), state, IPSuper safety score / IPPure purity / Claude trust score, what each site sees, kill switch and runtime" width="760">
</p>
<p>
  <img src="docs/images/ui-nodes.png" alt="Node manager: route in use, route after saving, latency test" width="440">
  <img src="docs/images/ui-runner.png" alt="Runner page: test results" width="350">
</p>
<p>
  <img src="docs/images/ui-wizard.png" alt="Deploy wizard" width="440">
</p>

(Sample data; regenerate with `powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1`. The interface is in Chinese.)

- Get it: download `ClashGuard-v*.zip` from [GitHub Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest), extract it somewhere off the Desktop (e.g. `D:\ClashGuard`; Kingsoft and similar antivirus box in unknown programs on the Desktop), and run `ClashGuard.exe`. The exe is not code-signed; if SmartScreen warns, click "More info → Run anyway". Or build it yourself: `powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1` (needs the .NET SDK); output in `dist\ClashGuard\`.
- The IP check pages in the main window are shown with WebView2 (the Edge engine; Windows 10/11 usually have the WebView2 Runtime). `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll` and the `runtimes\` folder next to the exe (about 1.3 MB in all) are what it needs; keep them with the exe. Without the runtime those pages say how to install it; nothing else is affected. WebRTC in these pages gathers relay (TURN) candidates only, never local or STUN addresses, like the `WebRtcIPHandling` policy the deployment sets for Chrome. WebView2 does not read that policy. Without this restriction, a STUN server in China (DIRECT by the rules) would see the real IP, and IPPure's WebRTC leak check would report it.
- Deploy wizard ("部署向导": in the main window's side bar until deployed, then under "设置" → "部署"; until a deployment is finished it opens on its welcome page at every start, and once a profile was written it says "欢迎回来" (welcome back) and continues at "服务和 TUN" without asking for the nodes again; not after "恢复到部署前" (restore)): checks (installs Clash Verge via winget if missing; v2rayN or another proxy client still running gets a "关掉它们" (stop them) button, since "服务和 TUN" cannot pass while it holds the traffic) → chained, direct ("直连": jump only; deploy before you have a residential and add one later in the node manager), or residential only ("只用住宅") → paste jump share links and the residential `host:port:user:pass` → builds the profile and validates it with Clash Verge's core → writes it into Clash Verge → walks you through service + TUN (auto-checks five readiness items) → turns the kill switch on (tests 1-8 and 12) → optional disruptive tests 9-11. Every step runs the same repo scripts, so the result matches an AI deploy. A failed check says under it what to do next; when "服务和 TUN" keeps failing for 45 seconds, or writing the profile or deploying fails, the page offers "导出诊断包" (export diagnostics): send the zip from the Desktop to whoever helps you.
- Node manager ("管理节点" in the main window or the tray menu): the top draws the route in use (this machine → jump → residential → site) and, when a switch is waiting for "保存并生效", the route after saving. Paste a share link to add a jump, remove jumps, paste `host:port:user:pass` to replace the residential exit or add more of them (one is in use at a time: select one, click "用这个", then "保存并生效"; the IP never changes by itself), and add other residential addresses that anti-detect browsers such as AdsPower connect to (so those connections go through the jump), and pick the jump in use ("用这个" in the jump list). Both lists have "测速" (latency test): it only measures, nothing is switched, and each row shows its latency or "不通" (unreachable), so you can test before you switch. "出口方式" at the top picks the route: "链式代理" (chained) is this machine → jump → residential → site, "直连" (direct) is this machine → jump → site (no residential; sites see the jump's IP). Both use the same jump, and the jumps and residentials all stay, with no link to paste again to go back. With "直连" picked, the node lists merge into one "直连节点" (direct nodes) list where you pick the node that is the exit; the residential exits are folded away (the profile keeps them) and come back when "链式代理" is picked again. Like adding or removing nodes, picking a route, jump or residential takes effect on "保存并生效" (a switch alone does not touch the profile file or restart Clash Verge; the first time "直连" is picked the jump group is added to the exit group). A profile deployed as residential only goes chained by pasting one jump link. No file editing and no need to turn protection off: on save it validates with the core, backs up the profile, restarts Clash Verge to load it (when the old core hangs and blocks the new one, it ends the old core after one admin prompt and starts Clash Verge again), then checks egress and the new jumps' latency; if egress fails for 90 seconds it offers a one-click rollback. Only the nodes, the residential and those residential rules change; every other line stays as it was.
- **Do not run it from the Desktop.** Kingsoft Antivirus (金山毒霸) and similar products box in programs on the Desktop and every script they start (no firewall API, no Clash core pipe). Put the whole folder somewhere like `D:\ClashGuard`; the app warns when it detects this.
- The shield colour is the status:

| Icon | Meaning |
|---|---|
| Green ✓ | Protected, overseas exit working |
| Amber ! | Needs attention: node/residential down, TUN off, core stuck. **No IP leak** in this state, you are just offline |
| Amber — | Kill switch turned off |
| Red ! | Leak detected (an overseas site, Claude or overseas UDP sees a CN IP), or the firewall is not in block mode |
| Grey — | Not deployed |

- Click the icon for the main window. It is an ordinary window: resize it, maximize it, and it opens where and as large as you left it. Closing the window keeps ClashGuard running in the tray (it says so the first time); right-click the tray icon → "退出 ClashGuard" to quit.
  - The side bar on the left switches the page on the right; every feature opens inside the main window, with no extra windows:
    - "概览" (overview): the state and the checks (below). Until deployed, "部署向导" (deploy wizard) sits under it.
    - "IP 检测" (IP checks): the check pages of IPSuper, IPPure and ip.net.coffee, shown right in the window (through Clash, the same exit as other overseas sites). Above each page: "重新检测" (check again) and "在浏览器打开" (open in the browser); links out of the page open in the default browser.
    - "代理" (proxy): the node manager ("管理节点"), and "Clash Verge" (opens its own window for node latency, connections and logs).
    - At the bottom: "遇到问题" (problems: what to do when offline, the steps in order, each with its button; and the diagnostics export) and settings ("设置": autostart, the exit IP change alert, automatic update checks, the recovery shortcut, deploy wizard, roll back to pre-deploy, about with "检查更新" (check for updates), quit). While a newer release is out, the side bar shows "更新到 vX" (update to vX) at the bottom.

    Script runs (tests, deploy) show their progress on the right too, with an extra side bar item for the run; "返回" goes back when done. Hovering over a side bar item shows what it does.
  - At the top of the overview: the state and what to do, with "隐藏 IP" (hide IPs), "立即检查" (check now) and the time of the last check on the right. Under it, the route: this PC → TUN → proxy exit → overseas sites, each stop with its IP or state. While protected, dots flow along the line (still when Windows animation effects are off); with the TUN down the line is drawn cut with "已断网，不漏 IP" (offline, no leak); on a leak a red line goes around the proxy. Under the route, a strip names the route kind (chained / direct / residential only) and the nodes in use: the jump (with its protocol, e.g. Hysteria2) and the residential exit, or in direct mode the exit node, read from Clash Verge's current profile and the core's selection (read only; nothing is switched).
  - Below it, three scores: IPSuper's safety score (higher is better), IPPure purity (its risk score, lower is cleaner), Claude trust score (ip.net.coffee, higher is better, with any VPN, proxy or abuse flags under it). Each opens its site's page.
  - "各网站看到的出口" (what each site sees): overseas sites (Cloudflare, with IPPure's location and network under it), Claude (claude.ai), IP type (residential or data center, native or announced, by IPPure and ip-api.com), overseas UDP (STUN servers) and CN sites (ipip.net).
  - "断网保护" (kill switch): the toggle, what keeps protection running (TUN, Clash Verge service, watchdog), and the last test run (failed tests listed one by one). "运行验收" runs tests 1-8 and 12 (no outage, about a minute); "看日志" opens the full log.
  - "过去 24 小时" (last 24 hours): a bar colored by state over time (green protected, amber offline without a leak, red leaking, gray ClashGuard not running or the PC asleep); hovering it gives each stretch's times. Under it: the share of time protected, how many times and how long at most it was offline, leaks, and exit IP changes (switches made in the node manager counted apart). Kept in `history.log` in the data folder for 8 days: states and times only, no IPs, no node names.

  Dragged narrow, the side bar shrinks to icons and the page becomes one column; content longer than the window scrolls. Maximized, the overview fits on one screen. The right-click menu has the same features. Windows 11 hides the tray icons of new programs; on its first run ClashGuard sets its own to show on the taskbar (if you turn it off later in Windows Settings, it leaves that alone). If you cannot find it, run `ClashGuard.exe` again to open the main window.
- How the checks work:
  - "Claude" (what Claude sees): every 5 minutes the tray asks `https://claude.ai/cdn-cgi/trace` (Cloudflare answers with the IP and region it sees; no login, no cookies). Claude traffic goes through the Claude domain rules at the top of the profile, not the same rule as other overseas sites, so it is checked on its own; a CN IP there counts as a leak.
  - "IPPure 纯净度" (purity) and "IP 类型" (IP type): looked up when the overseas exit IP changes (once a day for the same IP). Purity asks IPPure's public API `https://my.ippure.com/v1/info` for its risk score (0-100, higher means more likely to be flagged; under 30 counts as clean, 60 and up as high risk), whether the IP is residential, and whether it is announced from elsewhere rather than native. IP type asks `http://ip-api.com/json/` whether it takes the exit for residential, a data center, mobile, or a proxy/VPN. Both requests leave through the residential exit, so these services only see the residential IP that every site sees. A data center or proxy verdict, or a risk score of 60 or more, is shown as a note, since sites may judge it the same way; these are third-party opinions, nothing more.
  - "IPSuper 安全分" (safety score): IPSuper combines IPQualityScore, Scamalytics, AbuseIPDB, IP2Location and other databases into one safety score (0-100, higher is better; 80 and up is safe, under 50 dangerous). Its lookup API is guarded against bots, so the app does not call it: "IPSuper" in the side bar (or the score in the overview) opens the site's own link `https://ipsuper.com/?ip=<current exit>` on the right and the page looks the exit up itself; once it is done the app reads the score, rating and threat count off the page into the overview. Only the current exit's result is kept (other IPs looked up in the page are not); after the exit changes the overview asks you to open it again.
  - "Claude 信任评分" (Claude trust score, ip.net.coffee): looked up when the overseas exit IP changes (once a day for the same IP) from its public `https://ip.net.coffee/api/iprisk/<exit IP>`: a Claude trust score (0-100, higher is more trusted; 95 and up very clean, 80 clean, 50 good, 25 neutral, lower suspicious) and VPN, proxy, Tor, crawler, abuse, data center / residential flags. Under 50 is shown as a note. Its Claude check page sends the IPs it found (your CN IP too) back to the site; opened in the main window, the app blocks that request and the page shows as usual.
  - "国内网站" (CN sites): the IP ipip.net sees (ip.net redirects there); it should be your local broadband IP.
  - "隐藏 IP" (hide IPs): before a screenshot, click it and the main window shows only the first two octets of each IP; "显示 IP" brings them back. The setting is remembered.
  - After the PC wakes from sleep the tray checks everything at once (overseas UDP and Claude too); a clock or time-zone change also triggers a check, and the watchdog's "last run" is computed in the new zone.
- Exit IP change alert: the tray checks the overseas IP every minute; when it changes (confirmed by a second check 15 s later) it shows a notification and keeps a notice at the top of the main window until you click "知道了". Switches you make in the node manager do not alert. Turn it off under "设置" → "海外出口 IP 变了就提醒".
- Update checks: at most once a day the tray asks `https://api.github.com/repos/Bigcheese18/ClashGuard-Windows/releases/latest` (GitHub only; user agent `ClashGuard/<version>`; nothing about the PC is sent). A newer release shows one notification and "更新到 vX" in the tray menu and the side bar. It lists what changed; on confirming, it downloads the release zip from GitHub, checks it against the size and SHA-256 GitHub lists, unpacks it, and a short script waits for ClashGuard to exit, copies the new files into the program folder and starts ClashGuard again (the result goes to `update.log` in the data folder). The kill switch is kept by firewall rules and a scheduled task, so it stays on throughout; nodes and settings are untouched. In a folder ClashGuard cannot write to (such as `C:\Program Files`) it does not update itself and points to the release page instead. Turn the daily check off in "设置"; "关于" has a manual check.
- The tray itself never runs as admin; off/on/roll back each ask for UAC, and the main window shows the script log live and a verdict at the end.
- Problems: "导出到桌面" under "遇到问题" puts a diagnostics zip on the Desktop; attach it to a GitHub issue. It contains no profile; passwords, node addresses and the user name are replaced, public IPs keep only the first two octets. It also holds the "过去 24 小时" history (states and times only).
- Confirmations and messages are the app's own dark dialogs, with buttons that say what they do (for example "关闭保护 / 先不关", turn off / keep it on); Enter presses the green one, Esc cancels, Ctrl+C copies the whole text (to paste it to someone).
- After a successful deploy, `deploy.ps1` puts a `ClashGuard 恢复网络` shortcut on the Desktop (ClashGuard gives it an amber shield icon). Offline and the tray won't open: double-click it and choose Yes in UAC.

**Checking for leaks by hand.** Rules are "CN direct, everything else overseas", so different sites seeing different IPs is expected:

| Type | Examples | Expected IP |
|---|---|---|
| CN sites (direct) | Baidu, Bilibili, `myip.ipip.net`, `ippure.com` | Your home IP in China |
| Overseas sites (residential) | `ipsuper.com`, `ipinfo.io`, `browserleaks.com`, Claude, Google | Residential IP (e.g. US) |

- Quickest: the "IP info" card on the Clash Verge home page (queried through the proxy).
- Daily: https://ipsuper.com (IP type, location, WebRTC). Its search box remembers your last query, which is not the current egress; use a private window or `https://cf.ipsuper.com/cdn-cgi/trace` (`ip=` / `loc=`).
- WebRTC: `https://browserleaks.com/webrtc`; Public IP must not be a CN IP.
- A Chinese-language site is not necessarily a CN site; only "overseas site shows CN IP" is a leak.

**Turn off / roll back** (admin PowerShell):

```powershell
# Turn the kill switch off (restore original firewall, keep using Clash Verge)
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"

# Back to the pre-deploy state (v2rayN if it existed, otherwise keep Clash Verge)
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"

# Turn the kill switch back on: run deploy again from the repo root
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1
```

Offline and scripts won't run: [`docs/emergency.md`](docs/emergency.md). Photograph it right after deploying.

Adding jump nodes or another residential IP: [`docs/manual.md`](docs/manual.md) section 8.

## 12 acceptance tests

`acceptance.ps1` runs 1-8 and 12 (non-disruptive); `disruptive.ps1` runs 9-11 (brief outages, auto-restored). Results on the author's machine:

| # | What is verified | Result |
|---|---|---|
| 1 | Rule mode, TUN on, auto-launch, IPv6 off, strict-route, stack=mixed, dns-mode=hijack | PASS |
| 2 | Last rule `MATCH` → overseas group; that group holds only the residential SOCKS5 (chained: via jump; residential only: no `dialer-proxy`), no DIRECT; it may also hold the jump group ("直连", direct = jump only: deployed without a residential, or picked in the node manager), which passes with a note that sites see the jump's IP | PASS |
| 3 | CN sites direct; myip shows China | PASS |
| 4 | ipify / ipinfo / httpbin see the same overseas IP | PASS |
| 5 | DNS: fake-ip, no AAAA, DoH via the overseas exit | PASS |
| 6 | A bare `curl 1.1.1.1` also leaves via the residential exit | PASS |
| 7 | Kill switch install log has no FAIL; `off.flag` absent | PASS |
| 8 | All 3 firewall profiles Enabled+Block, rules enabled, watchdog running, pre-existing Allow = 0 | PASS |
| 12 | Overseas UDP (WebRTC, QUIC) does not leak the real IP: CN STUN servers as the control; overseas STUN (by name, by IP, socket pinned to the physical adapter, IPv6) gets no answer or sees only the residential IP; Chrome's WebRTC policy is set | FAIL before the UDP rules (overseas STUN saw the home IP, see [pitfall](#pitfalls-tested) 12); the rules were verified on a separate mihomo instance |
| 9 | Exit killed (chained: jump switched to a dead node; residential only: residential blocked by a temporary firewall rule): overseas fails, CN works, no DIRECT fallback | PASS |
| 10 | Proxy service stopped (TUN gone): normal-user curl is blocked (exit 7/28) | PASS |
| 11 | Clash Verge GUI quit: in service mode core/TUN stay up, traffic still proxied — not a leak | PASS (no leak) |

Details: [`docs/acceptance.md`](docs/acceptance.md).

## Pitfalls (tested)

1. In PowerShell 5.1, `Set-NetFirewallProfile -Enabled` needs a bare `True`/`False`; `[bool]$x` throws a GpoBoolean conversion error — after the rules are already deleted, so you end up offline.
2. When turning off: **restore the profile defaults first, then delete rules**. Reversed, you hit "default Block + zero allows" and lose the network.
3. `Set-NetFirewallRule -PolicyStore ActiveStore` does not always stick for persistent rules; write both the default store and ActiveStore. Dynamic rules only go away by stopping their service.
4. Never overwrite `firewall-original.json` on re-install (it would record "already blocked" as original); if already blocked, off/restore first.
5. In PowerShell 5.1 `curl` is an alias of `Invoke-WebRequest`; always call `curl.exe`, and don't name a function `Curl`.
6. Scripts containing Chinese must be saved as **UTF-8 with BOM** for 5.1, otherwise they are read as ANSI and `中国`/`跳板` get garbled.
7. Clash Verge's `config.yaml`/`dns_config.yaml` override the profile's IPv6/TUN settings; `deploy.ps1` fixes them.
8. In service mode, quitting the GUI does not stop the core/TUN; check core/TUN state before calling "still proxied" a failure.
9. If a local app connects to the residential SOCKS5 directly (AdsPower-style anti-detect browsers), the residential server address itself must go via the jump (`DIRECT` in residential-only mode); otherwise `MATCH` sends it back into the residential proxy, and the SOCKS5 handshake is closed right after TCP connects.
10. PowerShell variable names are case-insensitive: `$mode = ...` in a script overwrites the parameter `$Mode`, and with `ValidateSet` on the parameter the script dies. `acceptance.ps1` stopped at test 1 because of this (fixed: renamed to `$ruleMode`).
11. Kingsoft Antivirus (金山毒霸, "铠甲防御") boxes in **unknown programs on the Desktop and every child process they start**: no writes to AppData/Temp/Documents, `HNetCfg.FwPolicy2` returns `E_ACCESSDENIED`, and the Clash core named pipe is refused. The same exe under `D:\` or `%LOCALAPPDATA%\Programs` works. The tray falls back to reading the local firewall policy from the registry and tells the user to move the folder off the Desktop.
12. **The core sends overseas UDP DIRECT, with the real IP.** When a rule points to a proxy that cannot carry UDP (the residential SOCKS5 has `udp: false`), mihomo skips the rule and keeps looking; past the last rule it uses `DIRECT` (`match()` in `tunnel.go`). So on a machine where all TCP goes through the residential and tests 1-8 pass, QUIC (HTTP/3) and WebRTC still reach overseas sites from the home IP, and the kill switch cannot stop it because the core is allowed. Measured: Google and Cloudflare STUN servers saw the home IP. The fix is three template rules: `AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT` (time sync), `AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT`, and `NETWORK,UDP,REJECT` right above `MATCH`. For an older profile, the node manager ("管理节点") adds them; click "保存并生效" to write them.
13. **In Clash Verge's service mode, an old core that does not exit keeps the new one from starting.** When Clash Verge restarts, its service stops the old core (`verge-mihomo.exe`) before starting a new one; if the old one hangs, the service refuses a second core (`refusing a second core` in the log), Clash Verge reports a core process already running and asks to update the system service, and "修复服务" (repair service) does not help: before, only a reboot did. The old core runs as SYSTEM, so ending it needs admin rights. After restarting Clash Verge, ClashGuard reads its log; if it finds the hung process it ends it (one UAC prompt) and starts Clash Verge again. The firewall protection stays on throughout, so nothing leaks.
14. When the Desktop folder carries a Low integrity label (some sandbox tools set one), every new shortcut there inherits it and Explorer shows no icon for them. At start ClashGuard gives the Desktop shortcuts that point to it a normal (Medium) label; the Desktop folder itself is left alone.

## Disclaimer

- Only for networks and devices you own or are authorized to use.
- No nodes, subscriptions or residential proxies provided; the example config contains no real credentials.
- The kill switch blocks direct connections of normal apps; UDP-direct apps such as ToDesk or Steam may stop working until you turn it off.
- The residential proxy is TCP only, so all UDP bound overseas is refused: overseas games and voice/video calls that need UDP will not work (browsers fall back to TCP). UDP within China goes direct as before.
- Try it on a test machine or after a backup; the author is not responsible for outages, data or account issues.
