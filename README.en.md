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

The diagram shows the default **chained** mode (residential reached through a jump node). You can also choose **direct**: no jump, this PC connects straight to the residential; see [Two connection modes](#two-connection-modes). The AI asks which one before deploying.

> Not an official Clash Verge project. No nodes, subscriptions or residential proxies included. Every `<...>` in `config/guard.example.yaml` is a placeholder.

---

## Contents

- [One-sentence deploy (send to an AI)](#one-sentence-deploy-send-to-an-ai)
- [What you need](#what-you-need)
- [Two connection modes](#two-connection-modes)
- [Deploy flow: what the AI does, what you click](#deploy-flow-what-the-ai-does-what-you-click)
- [How it works (short version)](#how-it-works-short-version)
- [What each file does](#what-each-file-does)
- [What ends up on the machine](#what-ends-up-on-the-machine)
- [Daily use: check, turn off, roll back](#daily-use-check-turn-off-roll-back)
- [11 acceptance tests](#11-acceptance-tests)
- [Pitfalls (tested)](#pitfalls-tested)
- [Disclaimer](#disclaimer)

---

## One-sentence deploy (send to an AI)

> No AI assistant? Download the zip from [Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) and use the **deploy wizard** in the tray app `ClashGuard.exe`: paste your node links and click through. See [Daily use](#daily-use-check-turn-off-roll-back).

Install any AI coding agent that can run PowerShell (Claude Code / Codex / Cursor ...) on the new machine, **fill in the brackets**, and send:

> Follow AI_DEPLOY.en.md in https://github.com/Bigcheese18/ClashGuard-Windows to deploy ClashGuard on this Windows 11 machine.
> Connection mode: chained / direct (if omitted, the AI asks first)
> Jump node: `<share link such as hysteria2://... or vless://..., or host/port/password>` (not needed for direct)
> Residential SOCKS5: `<host:port:user:pass>`
> When done, run acceptance.ps1 (1-8) and disruptive.ps1 (9-11) and give me the 11 results as a table.

The AI follows [`AI_DEPLOY.en.md`](AI_DEPLOY.en.md) step by step: check environment → ask chained or direct → install Clash Verge → build and install the profile → wait for your two clicks → install the kill switch → run acceptance → report. You only need to:

1. click through the Clash Verge installer and UAC prompts;
2. in Clash Verge, click "Install Service" once and enable TUN (screenshots below);
3. click "Yes" on the UAC prompt when the deploy script needs admin.

> Credentials: the AI only writes your node/residential details to `%TEMP%\guard.yaml` and the Clash Verge profile folder. Never committed, never logged.

## What you need

| Item | Notes |
|---|---|
| Windows 11 (or Windows 10 22H2+) | Built-in Windows PowerShell 5.1 is enough |
| An administrator account | The kill switch changes the firewall and registers SYSTEM tasks |
| One jump node (chained only) | Hysteria2, VLESS+REALITY or anything Mihomo supports; the template has 2 slots, 1 is fine; not needed for direct |
| A residential SOCKS5 | host / port / username / password; TCP only |
| GitHub access | To download this repo and the Clash Verge installer; use a phone hotspot or a temporary proxy if blocked |

You do not need Clash Verge, git or Python beforehand; the AI handles it.

## Two connection modes

| Mode | Path | Needs | Template |
|---|---|---|---|
| Chained (recommended) | PC → jump node → residential SOCKS5 → website | jump node + residential SOCKS5 | `config/guard.example.yaml` |
| Direct | PC → residential SOCKS5 → website | residential SOCKS5 only (the provider must accept direct connections from your network) | `config/guard.direct.example.yaml` |

Direct is simpler, but SOCKS5 itself is not encrypted: the username/password and the domains you visit cross your local network in clear text, the residential provider sees your real IP, and cross-border SOCKS5 is more likely to be throttled or cut. If unsure, use chained. The kill switch, DNS and routing rules are identical in both modes; only the way to reach the residential differs.

## Deploy flow: what the AI does, what you click

| Step | Who | What | Files |
|---|---|---|---|
| 1 | AI | Check OS, admin rights, other proxy apps / Tailscale | — |
| 2 | AI + you | Install Clash Verge Rev (you click installer/UAC), open once, quit | — |
| 3 | AI | Ask chained or direct, fill the matching template → `%TEMP%\guard.yaml`, install as the current Clash Verge profile | `config/guard.example.yaml` or `config/guard.direct.example.yaml`, `scripts/install_profile.ps1` |
| 4 | **You** | Clash Verge → Settings → Virtual NIC mode → Install Service → enable TUN | screenshots below |
| 5 | AI (admin) | One-shot deploy: cutover → backup → WebRTC policy → kill switch → tests 1-8 | `scripts/deploy.ps1` |
| 6 | AI (admin) | Disruptive tests 9-11 (brief outages, auto-restored after each) | `scripts/disruptive.ps1` |
| 7 | AI | Report 11 results plus off/rollback commands | — |

Step 4:

![TUN mode needs the system service: click "Install Service"](docs/images/clash-verge-install-service.png)

![Target state after deploy: TUN on, auto-launch on, IPv6 off, system proxy off](docs/images/clash-verge-tun-switch.png)

To do it by hand and understand every command, see [`docs/INSTALL.en.md`](docs/INSTALL.en.md) (semi-automatic) or [`docs/manual.md`](docs/manual.md) (fully manual, Chinese).

## How it works (short version)

A plain TUN only **points the default route at the virtual adapter**. It says nothing about what happens when that fails. Three leaks we reproduced:

| Leak | What happens | How ClashGuard closes it |
|---|---|---|
| Proxy / TUN dies | Windows falls back to the WLAN default route; apps use the real IP | Firewall **default outbound Block**; only TUN adapter, proxy core, loopback, LAN, DHCP allowed |
| Existing Allow rules | An explicit Allow beats the default Block; ToDesk, svchost, Store apps etc. bypass it | Back up and **disable every existing outbound Allow** (144 on our test box); stop services that create dynamic Allow rules (SharedAccess/SSDP/UPnP/fdPHost) |
| Chrome WebRTC | WebRTC binds UDP to the WLAN IP, bypassing the TUN | Chrome policy `WebRtcIPHandling=disable_non_proxied_udp`; the kill switch blocks those packets as well |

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
│  ├─ StatusForm.cs             Main window: state, kill-switch toggle, exit IPs, one button per feature
│  ├─ Theme.cs / Widgets.cs     Colours, fonts and owner-drawn controls (cards, buttons, toggle, lists, route view)
│  ├─ Preview.cs                Screenshot previews (--preview-status / -run / -wizard / -nodes; sample data, nothing runs)
│  ├─ screenshots.ps1           Regenerates the README screenshots (docs\images\ui-*.png) from the previews
│  ├─ ExitWatch.cs              Exit IP change logic (first IP only recorded, a change needs a second sighting, node-manager switches excluded)
│  ├─ WizardForm.cs             Deploy wizard (the AI_DEPLOY.md steps, clicked through)
│  ├─ NodesForm.cs              Node manager: add/remove jumps, several residential exits (pick one), residential addresses used by anti-detect browsers, switch chained/direct (protection stays on)
│  ├─ ProfileEditor.cs          Edits the nodes and residential rules of the current profile in place; every other line is kept
│  ├─ LinkParser.cs             Parses share links (hysteria2 / vless+REALITY / trojan / ss / vmess) and residential SOCKS5
│  ├─ ProfileBuilder.cs         Fills the config/ template (rules, DNS, TUN kept as is)
│  ├─ Probe.cs                  Reads state: firewall, TUN, service, watchdog, CN/overseas exit IP
│  ├─ Runner.cs                 Runner window: calls the scripts below (UAC when needed), live log + test results
│  └─ Diagnostics.cs            Diagnostics zip (passwords, node addresses, user name removed; public IPs cut to two octets)
├─ config/
│  ├─ guard.example.yaml        Sanitized profile template (chained): jump + residential, rules, DNS, TUN
│  └─ guard.direct.example.yaml Sanitized profile template (direct): residential only, otherwise identical
├─ scripts/
│  ├─ install_profile.ps1       Install the filled YAML as the current profile; turn on TUN/auto-launch, off DNS override
│  ├─ deploy.ps1          [admin] One-shot entry point; calls the scripts below in order
│  ├─ cutover.ps1         [admin] Stop v2rayN/sing-box, clear system proxy, fix Clash Verge config, restart and verify
│  ├─ create_clash_guard_backup.ps1  Back up client configs/firewall/services/system proxy; generate a matching restore.ps1
│  ├─ killswitch_install.ps1 [admin] Kill switch: add allows → disable old Allow rules → stop services → default Block → watchdog
│  ├─ killswitch_watchdog.ps1  The watchdog (installed as C:\Program Files\ClashGuard\watchdog.ps1)
│  ├─ killswitch_off.ps1     [admin] Turn off the kill switch (installed as ...\ClashGuard\off.ps1)
│  ├─ restore.ps1            [admin] Return to the pre-deploy state (installed as ...\ClashGuard\restore.ps1)
│  ├─ acceptance.ps1         Tests 1-8 (normal user is fine)
│  ├─ disruptive.ps1         [admin] Tests 9-11: dead node / stop service / quit GUI, auto-restore
│  ├─ harden_paths.ps1       [optional] Tighten Clash Verge folder ACLs so normal processes cannot swap allowed exes
│  └─ webrtc_leak_probe.py   [optional] STUN probe: can UDP bypass the TUN?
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
  <img src="docs/images/ui-main.png" alt="Main window: state, kill-switch toggle, exit IPs, feature buttons" width="300">
  <img src="docs/images/ui-nodes.png" alt="Node manager: route in use, route after saving, latency test" width="440">
</p>
<p>
  <img src="docs/images/ui-wizard.png" alt="Deploy wizard" width="440">
  <img src="docs/images/ui-runner.png" alt="Runner window: test results" width="350">
</p>

(Sample data; regenerate with `powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1`. The interface is in Chinese.)

- Get it: download `ClashGuard-v*.zip` from [GitHub Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest), extract it somewhere off the Desktop (e.g. `D:\ClashGuard`; Kingsoft and similar antivirus box in unknown programs on the Desktop), and run `ClashGuard.exe`. The exe is not code-signed; if SmartScreen warns, click "More info → Run anyway". Or build it yourself: `powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1` (needs the .NET SDK); output in `dist\ClashGuard\`.
- Deploy wizard ("部署向导" in the main window; opens by itself on a fresh machine): checks (installs Clash Verge via winget if missing) → chained or direct → paste jump share links and the residential `host:port:user:pass` → builds the profile and validates it with Clash Verge's core → writes it into Clash Verge → walks you through service + TUN (auto-checks five readiness items) → turns the kill switch on (tests 1-8) → optional disruptive tests 9-11. Every step runs the same repo scripts, so the result matches an AI deploy.
- Node manager ("管理节点" in the main window or the tray menu): the top draws the route in use (this machine → jump → residential → site) and, when a switch is waiting for "保存并生效", the route after saving. Paste a share link to add a jump, remove jumps, paste `host:port:user:pass` to replace the residential exit or add more of them (one is in use at a time: select one, click "用这个", then "保存并生效"; the IP never changes by itself), and add other residential addresses that anti-detect browsers such as AdsPower connect to (so those connections go through the jump), and pick the jump in use ("用这个" in the jump list). Both lists have "测速" (latency test): it only measures, nothing is switched, and each row shows its latency or "不通" (unreachable), so you can test before you switch. "出口方式" at the top picks the route: "经过住宅" is this machine → jump → residential → site, "只用跳板" is this machine → jump → site (no residential; sites see the jump's IP). Both use the same jump, and the jumps and residentials all stay, with no link to paste again to go back. Like adding or removing nodes, picking a route, jump or residential takes effect on "保存并生效" (a switch alone does not touch the profile file or restart Clash Verge; the first time "只用跳板" is picked the jump group is added to the exit group). A profile deployed in direct mode goes chained by pasting one jump link. No file editing and no need to turn protection off: on save it validates with the core, backs up the profile, restarts Clash Verge to load it, then checks egress and the new jumps' latency; if egress fails for 90 seconds it offers a one-click rollback. Only the nodes, the residential and those residential rules change; every other line stays as it was.
- **Do not run it from the Desktop.** Kingsoft Antivirus (金山毒霸) and similar products box in programs on the Desktop and every script they start (no firewall API, no Clash core pipe). Put the whole folder somewhere like `D:\ClashGuard`; the app warns when it detects this.
- The shield colour is the status:

| Icon | Meaning |
|---|---|
| Green ✓ | Protected, overseas exit working |
| Amber ! | Needs attention: node/residential down, TUN off, core stuck. **No IP leak** in this state, you are just offline |
| Amber — | Kill switch turned off |
| Red ! | Leak detected (overseas site sees a CN IP), or the firewall is not in block mode |
| Grey — | Not deployed |

- Click the icon for the main window: the state and what to do at the top, then the kill-switch toggle ("断网保护"), the exit IPs and what keeps protection running (TUN, Clash Verge service, watchdog), then one labelled button per feature: manage nodes, run tests 1-8, deploy wizard, open Clash Verge, export diagnostics, offline help. "更多" (bottom left) holds roll back to pre-deploy, autostart, the recovery shortcut and quit. The right-click menu has the same features. Windows 11 hides new tray icons under "^"; if you cannot find it, run `ClashGuard.exe` again to open the main window. On a screen shorter than the window (e.g. 1080p at 150% scaling) the main window scrolls.
- Exit IP change alert: the tray checks the overseas IP every minute; when it changes (confirmed by a second check 15 s later) it shows a notification and keeps a notice at the top of the main window until you click "知道了". Switches you make in the node manager do not alert. Turn it off under "更多" → "海外出口 IP 变了就提醒".
- The tray itself never runs as admin; off/on/roll back each ask for UAC, and a runner window shows the script log live and a verdict at the end.
- Problems: "Export diagnostics" puts a zip on the Desktop; attach it to a GitHub issue. It contains no profile; passwords, node addresses and the user name are replaced, public IPs keep only the first two octets.
- After a successful deploy, `deploy.ps1` puts a `ClashGuard 恢复网络` shortcut on the Desktop. Offline and the tray won't open: double-click it and choose Yes in UAC.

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

## 11 acceptance tests

`acceptance.ps1` runs 1-8 (non-disruptive); `disruptive.ps1` runs 9-11 (brief outages, auto-restored). Results on the author's machine:

| # | What is verified | Result |
|---|---|---|
| 1 | Rule mode, TUN on, auto-launch, IPv6 off, strict-route, stack=mixed, dns-mode=hijack | PASS |
| 2 | Last rule `MATCH` → overseas group; that group holds only the residential SOCKS5 (chained: via jump; direct: no `dialer-proxy`), no DIRECT; the "只用跳板" (jump only) option may stay in the group, but this fails while it is in use | PASS |
| 3 | CN sites direct; myip shows China | PASS |
| 4 | ipify / ipinfo / httpbin see the same overseas IP | PASS |
| 5 | DNS: fake-ip, no AAAA, DoH via the overseas exit | PASS |
| 6 | A bare `curl 1.1.1.1` also leaves via the residential exit | PASS |
| 7 | Kill switch install log has no FAIL; `off.flag` absent | PASS |
| 8 | All 3 firewall profiles Enabled+Block, rules enabled, watchdog running, pre-existing Allow = 0 | PASS |
| 9 | Exit killed (chained: jump switched to a dead node; direct: residential blocked by a temporary firewall rule): overseas fails, CN works, no DIRECT fallback | PASS |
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
9. If a local app connects to the residential SOCKS5 directly (AdsPower-style anti-detect browsers), the residential server address itself must go via the jump (`DIRECT` in direct mode); otherwise `MATCH` sends it back into the residential proxy, and the SOCKS5 handshake is closed right after TCP connects.
10. PowerShell variable names are case-insensitive: `$mode = ...` in a script overwrites the parameter `$Mode`, and with `ValidateSet` on the parameter the script dies. `acceptance.ps1` stopped at test 1 because of this (fixed: renamed to `$ruleMode`).
11. Kingsoft Antivirus (金山毒霸, "铠甲防御") boxes in **unknown programs on the Desktop and every child process they start**: no writes to AppData/Temp/Documents, `HNetCfg.FwPolicy2` returns `E_ACCESSDENIED`, and the Clash core named pipe is refused. The same exe under `D:\` or `%LOCALAPPDATA%\Programs` works. The tray falls back to reading the local firewall policy from the registry and tells the user to move the folder off the Desktop.

## Disclaimer

- Only for networks and devices you own or are authorized to use.
- No nodes, subscriptions or residential proxies provided; the example config contains no real credentials.
- The kill switch blocks direct connections of normal apps; UDP-direct apps such as ToDesk or Steam may stop working until you turn it off.
- Try it on a test machine or after a backup; the author is not responsible for outages, data or account issues.
