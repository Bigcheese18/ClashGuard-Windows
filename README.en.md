# ClashGuard

**English** | [中文](README.md)

[![Release](https://img.shields.io/github/v/release/Bigcheese18/ClashGuard-Windows)](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

ClashGuard is a leak-protection companion for [Clash Verge Rev](https://github.com/clash-verge-rev/clash-verge-rev) (Mihomo core) on Windows. Domestic sites connect directly, all overseas traffic leaves through one residential IP, and the moment the proxy fails the whole machine goes offline, so no program ever falls back to your real IP.

It consists of a tray app and a set of PowerShell scripts that handle deployment, the kill switch, leak monitoring and day-to-day maintenance. Deployment is done entirely in the GUI; there are no config files to edit and no commands to type.

<p align="center">
  <img src="docs/images/ui-main.png" alt="ClashGuard main window" width="760">
</p>

> ClashGuard is not an official Clash Verge project and provides no nodes, subscriptions or residential proxies. The UI is in Chinese.

---

## Contents

- [Features](#features)
- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Connection modes](#connection-modes)
- [Installation](#installation)
- [Daily use](#daily-use)
- [Checks and privacy](#checks-and-privacy)
- [Acceptance tests](#acceptance-tests)
- [Emergency and rollback](#emergency-and-rollback)
- [What deployment changes](#what-deployment-changes)
- [Building from source](#building-from-source)
- [Documentation](#documentation)
- [Known limitations](#known-limitations)
- [Disclaimer](#disclaimer)

## Features

**Kill switch**

- Built on the Windows Filtering Platform (WFP). The filters live in ClashGuard's own sublayer at the highest weight and are evaluated before Windows Firewall: no firewall Allow rule from another program can get around them, and turning Windows Firewall off does not affect them.
- Only the virtual adapter (TUN), the proxy core, loopback, the local network and DHCP are permitted; every other outbound connection is blocked, including DNS queries outside the TUN.
- The filters are persistent and have boot-time copies: they are enforced from the first moment of startup, with no window after boot.
- Two scheduled tasks running as SYSTEM verify the filters every minute and restore any that are missing.
- Turning it on or off is atomic, and no Windows Firewall setting is changed.

**Leak protection**

- DNS: the system resolver is taken over by Clash (fake-ip) and names are resolved on the exit's side of the proxy; the tray runs an end-to-end DNS leak test every 30 minutes.
- WebRTC / QUIC: overseas UDP is refused (browsers fall back to TCP) and Chrome is set to send UDP only through the proxy; the tray tests this against STUN servers every 5 minutes.
- IPv6: IPv6 is off in Clash, and the kill switch blocks outbound IPv6 as well.

**Exit monitoring**

- Shows the IP that overseas sites, Claude and domestic sites each see, with a route map of "this PC → TUN → proxy exit → overseas sites".
- Collects the IPSuper safety score, the IPPure purity score and ip.net.coffee's Claude trust score, and tells residential from data-center and native from announced IPs.
- Alerts when the overseas exit IP changes; "the last 24 hours" records when the machine was protected, offline or leaking.

**Node management**

- Add jump nodes by pasting share links (Hysteria2, VLESS + REALITY, Trojan, Shadowsocks, VMess); change the residential exit by pasting `host:port:user:password`.
- Several residential exits, latency tests for jumps and residentials, and switching between the three connection modes. Every change is validated with the Mihomo core before it is saved, without turning the kill switch off.

**Acceptance and maintenance**

- 12 automated acceptance tests: 1-8 and 12 never go offline and take about a minute; 9-11 deliberately cause failures to prove that a dead exit or a stopped service does not leak.
- One-click off/on, restore to the pre-deployment state, a desktop "restore network" shortcut, a redacted diagnostics zip, and in-app updates.

## How it works

```
Browser / terminal / any program
        │  all traffic enters the virtual adapter Meta (TUN)
        ▼
   Mihomo rules ──domestic──► direct (your local broadband IP)
        │
        └──overseas──► jump node ──► residential SOCKS5 ──► website
                                             (sites see the residential IP)

   WFP kill switch: only the TUN, the proxy core, loopback, LAN and DHCP are permitted
   → when the proxy or the TUN fails, programs go offline instead of using the real IP
```

A TUN on its own only points the default route at the virtual adapter; it does nothing when traffic cannot get out. ClashGuard deals with each kind of leak:

| Leak | What happens | How ClashGuard handles it |
|---|---|---|
| Proxy or TUN fails | Windows falls back to the physical adapter's default route and programs use the real IP | The kill switch blocks all outbound traffic outside the TUN |
| Firewall Allow rules | Allow rules shipped by remote-desktop tools, Store apps and others win over "default block" | The filters sit in a separate highest-weight sublayer, evaluated before Windows Firewall |
| DNS | Queries go straight to the ISP's DNS and reveal the sites you visit | The TUN takes over DNS (fake-ip); ports 53 and 853 outside the TUN are blocked; periodic end-to-end tests |
| WebRTC, QUIC (UDP) | A residential SOCKS5 is TCP only, and Mihomo sends UDP it cannot proxy out directly | The profile refuses overseas UDP; Chrome's policy allows only proxied UDP; periodic STUN tests |
| IPv6 | The TUN carries IPv4 only | IPv6 is off in Clash, and the kill switch blocks IPv6 too |

The full design is in [`docs/architecture.md`](docs/architecture.md) (Chinese).

## Requirements

| Item | Requirement |
|---|---|
| Operating system | Windows 11, or Windows 10 22H2 or later (the required .NET Framework 4.8 and WebView2 runtime ship with Windows) |
| Rights | An administrator account: deploying and turning the kill switch on or off ask for confirmation (UAC) |
| Proxy client | Clash Verge Rev 2.x in service mode. If it is missing, the deploy wizard can install it with winget |
| Nodes | A jump node share link and/or a residential SOCKS5 (`host:port:user:password`, TCP only), depending on the connection mode |

Quit v2rayN and other proxy clients before deploying: their virtual adapters and system proxy settings conflict with Clash Verge.

## Connection modes

| Mode | Path | Needs | IP that sites see |
|---|---|---|---|
| Chained (recommended) | PC → jump node → residential SOCKS5 → site | A jump node and a residential SOCKS5 | Residential IP |
| Direct | PC → jump node → site | A jump node | The jump's IP (usually a data-center IP) |
| Residential only | PC → residential SOCKS5 → site | A residential SOCKS5 that accepts connections from your network | Residential IP |

The kill switch, DNS and routing rules are identical in all three modes; only the way out for overseas traffic differs. Residential only is the simplest, but SOCKS5 itself is unencrypted: the credentials and the domains you visit cross the local network in clear text, the residential provider sees your real IP, and cross-border connections are more easily disrupted. If unsure, choose chained. Without a residential proxy yet, deploy in direct mode first and add a residential later in 管理节点 (node manager), which turns it into chained mode with no redeployment.

<p align="center">
  <img src="docs/images/ui-nodes.png" alt="Node manager" width="440">
</p>

## Installation

1. Download `ClashGuard-v*.zip` from [Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) and extract it to a fixed location such as `D:\ClashGuard`. Do not run it from the Desktop: some security software restricts programs there and the scripts they start.
2. Double-click `ClashGuard.exe`. The exe is not code-signed; if SmartScreen warns, choose "More info → Run anyway".
3. On first run the deploy wizard opens. Follow its pages; the whole process takes about 10 minutes:

   | Step | What it does |
   |---|---|
   | Welcome | Checks the system, admin rights, Clash Verge and other proxy clients |
   | Connection mode | Chained, direct or residential only |
   | Nodes | Paste the jump share links and the residential SOCKS5 |
   | Write profile | Generates the routing profile, validates it with the Mihomo core and installs it in Clash Verge |
   | Service and TUN | Install the service and turn on TUN mode in Clash Verge; the wizard detects when everything is ready |
   | Turn on protection | Backs up the current settings, installs the kill switch and the self-healing tasks, runs acceptance tests 1-8 and 12 |
   | Done | Optionally runs the disruptive tests 9-11 |

   If the wizard is closed midway, it continues from the same step next time.

<p align="center">
  <img src="docs/images/ui-wizard.png" alt="Deploy wizard" width="440">
</p>

To deploy by hand without the tray app, see [`docs/INSTALL.en.md`](docs/INSTALL.en.md).

## Daily use

ClashGuard stays in the system tray; the color of the shield shows the state:

| Icon | Meaning |
|---|---|
| Green √ | Protected, overseas exit working |
| Amber ! | Needs attention: a node or the residential is down, the TUN is not connected, and so on. The machine is offline and **nothing leaks** |
| Amber — | Kill switch is off |
| Red ! | Leak detected (overseas sites, Claude, UDP or DNS), or the kill switch is not in place |
| Gray — | Not deployed yet |

Click the icon to open the main window; the side bar switches pages:

| Page | Contents |
|---|---|
| 概览 Overview | State and what to do, route map, the three scores, what each site sees, and the kill switch card (switch, TUN, Clash Verge service, self-healing tasks, DNS and WebRTC leak checks) |
| 验收 Acceptance | Run tests 1-8 and 12, or 9-11; the latest result of each test, and the full log |
| IP 检测 IP checks | The IPSuper, IPPure and ip.net.coffee check pages inside the app |
| 管理节点 Nodes | Add or remove jumps, change the residential exit, latency tests, connection mode |
| Clash Verge | Opens Clash Verge's own window |
| 遇到问题 Troubleshooting | Step-by-step help when offline, and the diagnostics zip |
| 设置 Settings | Autostart, IP change alerts, update checks, the restore-network shortcut, deploy wizard, restore to pre-deployment state, about |

<p align="center">
  <img src="docs/images/ui-accept.png" alt="Acceptance" width="760">
</p>

Closing the main window leaves ClashGuard running in the tray; right-click the icon and choose 退出 ClashGuard to quit. The tray app runs with normal rights and asks for UAC only for actions that need it. The kill switch is kept in place by scheduled tasks and stays active even when the tray app is not running.

## Checks and privacy

| Check | Source | How often |
|---|---|---|
| Overseas exit | Cloudflare (`1.1.1.1/cdn-cgi/trace`) | Every minute |
| Domestic exit | ipip.net | Every minute |
| Claude exit | `claude.ai/cdn-cgi/trace` | Every 5 minutes |
| WebRTC / QUIC | Domestic and overseas STUN servers | Every 5 minutes |
| DNS leaks | The [bash.ws](https://bash.ws) DNS leak test | Every 30 minutes |
| IP type and purity | IPPure, ip-api.com | When the exit IP changes; once a day for the same IP |
| Claude trust score | ip.net.coffee | Same as above |
| IPSuper safety score | The ipsuper.com page | When that page is opened |
| Updates | GitHub API | Once a day; can be turned off in Settings |

- Every check goes out through the proxy, so the services see only the exit IP, the same address every website sees.
- ip.net.coffee's check page reports the IPs it finds (the domestic one included) back to its site; inside ClashGuard that request is blocked.
- WebRTC in the embedded pages may connect only through relays (TURN), the same effect as the Chrome policy set at deployment.
- Logs, run records and the last-24-hours record stay on this machine. The diagnostics zip contains no node configuration; passwords, node addresses and user names are replaced and public IPs keep only their first two octets.

## Acceptance tests

Run them from the 验收 page of the main window, or run the scripts directly: `scripts/acceptance.ps1` (1-8 and 12, normal rights, never offline) and `scripts/disruptive.ps1` (9-11, admin, briefly offline with automatic recovery).

| # | What it verifies |
|---|---|
| 1 | Clash Verge in rule mode; TUN and autostart on; IPv6 off; strict-route, stack=mixed, dns-mode=hijack |
| 2 | The final rule points to the overseas group, which holds only residential SOCKS5 proxies (or the jump group in direct mode), never DIRECT |
| 3 | Domestic sites connect directly and show the domestic IP |
| 4 | Several overseas lookup services see the same overseas exit IP, outside mainland China, Hong Kong and Macao |
| 5 | DNS uses fake-ip, returns no AAAA records, and DoH goes through the overseas exit |
| 6 | Connecting to 1.1.1.1 directly also leaves through the overseas exit |
| 7 | The kill switch install log has no failures, and protection is not turned off |
| 8 | All WFP filters and their boot-time copies are in place; a connection bound to the physical adapter (bypassing the TUN) is blocked; the self-healing tasks are healthy |
| 12 | Overseas UDP (WebRTC, QUIC) never leaves with the real IP; the Chrome WebRTC policy is set |
| 9 | With the exit down, overseas sites fail and domestic ones work; no fallback to direct |
| 10 | With the proxy service stopped (TUN gone), ordinary programs cannot connect |
| 11 | After quitting the Clash Verge window, the core and TUN keep running in service mode and traffic still goes through the proxy |

How each test decides is described in [`docs/acceptance.md`](docs/acceptance.md) (Chinese).

## Emergency and rollback

If there is no network while ClashGuard is on, the proxy itself is usually the problem and the kill switch is doing its job. Try in order:

1. Open Clash Verge and wait about a minute.
2. Turn off the 断网保护 (kill switch) switch in the main window.
3. If the tray app will not open, double-click "ClashGuard 恢复网络" on the Desktop.
4. If scripts cannot run, run `ClashGuard.exe --wfp-remove`.

The complete steps, including every manual command, are in [`docs/emergency.md`](docs/emergency.md) (Chinese). Take a photo of it after deploying.

Or, in an elevated PowerShell:

```powershell
# Turn the kill switch off (Clash Verge stays in use)
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"

# Restore the pre-deployment state (switches back to v2rayN if that was in use)
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"
```

## What deployment changes

| Location | Contents |
|---|---|
| `C:\Program Files\ClashGuard\` | The scripts for self-healing, turning off and restoring (`watchdog.ps1`, `off.ps1`, `restore.ps1`, `acceptance.ps1`, `wfp.cs`), `backup-path.txt` pointing to the first backup, and logs |
| Windows Filtering Platform | The ClashGuard sublayer with 22 persistent filters, plus 22 boot-time copies |
| Scheduled tasks | `ClashGuard` (every minute) and `ClashGuardRepair` (every 5 minutes and at startup), running as SYSTEM |
| Clash Verge | Profile `guard` made current; TUN, service mode and autostart on; DNS override and IPv6 off |
| Registry | Chrome policy `WebRtcIPHandling`; autostart entries for Clash Verge and ClashGuard |
| Desktop | The "ClashGuard 恢复网络" (restore network) shortcut |
| `%USERPROFILE%\clash-guard-backup\` | A full backup of the pre-deployment state, with a `restore.ps1` for that backup |
| `%APPDATA%\ClashGuard\` | Tray logs, acceptance and action records, the last-24-hours record |

ClashGuard does not modify Windows Firewall. Versions 0.4 and earlier built the kill switch on Windows Firewall; in 0.5, turning protection off and on again restores the firewall settings the old version changed and moves to the WFP kill switch.

## Building from source

Requires the [.NET SDK](https://dotnet.microsoft.com/download) (the target framework is .NET Framework 4.8):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1       # dist\ClashGuard\ and a zip
powershell -NoProfile -ExecutionPolicy Bypass -File app\test.ps1        # regression tests
powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1 # regenerate the screenshots from sample data
```

GitHub Actions builds and runs the regression tests on every push; pushing a `v*` tag packages the zip and uploads it to that release.

```
ClashGuard-Windows/
├─ app/        The tray app ClashGuard.exe (C#, .NET Framework 4.8), build and test scripts
├─ scripts/    Deployment, kill switch (wfp.cs), self-healing, off, restore and acceptance scripts
├─ config/     Routing profile templates (chained / residential only); all credentials are placeholders
└─ docs/       Design notes, manual install, acceptance tests, emergency guide
```

## Documentation

| Document | Contents |
|---|---|
| [`docs/architecture.md`](docs/architecture.md) | Design: traffic path, routing and DNS, kill switch, self-healing, what the tests prove (Chinese) |
| [`docs/INSTALL.en.md`](docs/INSTALL.en.md) | Semi-automatic installation without the tray app |
| [`docs/manual.md`](docs/manual.md) | Manual steps, adding jumps and changing residentials (Chinese) |
| [`docs/acceptance.md`](docs/acceptance.md) | How the 12 tests and the DNS leak check decide (Chinese) |
| [`docs/emergency.md`](docs/emergency.md) | Emergency guide (Chinese) |

## Known limitations

- The kill switch stops programs from connecting around the proxy: ToDesk, Steam and other apps that rely on direct connections may not work until it is turned off.
- The residential proxy is TCP only, so overseas UDP is refused: overseas games and voice or video calls that require UDP do not work (browsers fall back to TCP; domestic UDP is unaffected).
- The exe is not code-signed, so SmartScreen may warn on first run.
- The embedded IP check pages need the WebView2 runtime; without it only those pages are unavailable.

## Disclaimer

- Use only on networks and devices you own or are authorized to use.
- This project provides no nodes, subscriptions or residential proxies; the sample profiles contain no real credentials.
- Deployment changes network settings; make sure you have a fallback (a phone hotspot, for example) before deploying. The authors are not responsible for lost connectivity, data or accounts.

Released under the [MIT License](LICENSE).
