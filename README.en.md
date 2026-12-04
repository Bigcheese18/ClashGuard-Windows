# ClashGuard

**English** | [中文](README.md)

[![Release](https://img.shields.io/github/v/release/liuyun-c/ClashGuard-Windows)](https://github.com/liuyun-c/ClashGuard-Windows/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

ClashGuard is a leak-protection companion for [Clash Verge Rev](https://github.com/clash-verge-rev/clash-verge-rev) (Mihomo core) on Windows. Domestic sites connect directly, all overseas traffic leaves through one residential IP, and the moment the proxy fails the whole machine goes offline, so no program ever falls back to your real IP.

It consists of a tray app and a set of PowerShell scripts that handle deployment, the kill switch, leak monitoring and day-to-day maintenance. Deployment is done entirely in the GUI; there are no config files to edit and no commands to type.

<p align="center">
  <img src="docs/images/ui-main.png" alt="ClashGuard main window" width="760">
</p>

> ClashGuard is not an official Clash Verge project and provides no nodes, subscriptions or residential proxies. The UI is in English or Chinese: it follows the Windows display language, and Settings → Language changes it.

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
- Programs that must connect directly, such as ToDesk or Steam, can be set as "direct programs": they are permitted by path and connect around the proxy with the real IP, while everything else stays protected.
- Turning it on or off is atomic, and no Windows Firewall setting is changed.
- Protection can be paused for 5 minutes to 2 hours. The SYSTEM tasks turn it back on when the time is up, even if the tray app has quit or the PC has restarted; Resume now ends the pause early.

**Leak protection**

- DNS: the system resolver is taken over by Clash (fake-ip) and names are resolved on the exit's side of the proxy; the tray runs an end-to-end DNS leak test every 30 minutes.
- WebRTC / QUIC: overseas UDP is refused (browsers fall back to TCP); Chrome and Edge get a policy to send UDP only through the proxy, and Firefox is set to use relay servers only; the tray tests this against STUN servers every 5 minutes, and the overview shows each browser's setting.
- IPv6: IPv6 is off in Clash, and the kill switch blocks outbound IPv6 as well.

**Exit monitoring**

- Shows the IP that overseas sites, Claude and domestic sites each see, with a route map of "this PC → TUN → proxy exit → overseas sites".
- Collects the IPSuper safety score, the IPPure purity score and ip.net.coffee's Claude trust score, and tells residential from data-center and native from announced IPs.
- Alerts when the overseas exit IP changes; the Records page keeps the last 30 days and shows, one day at a time, when the machine was protected, offline or leaking, and what happened that day.

**Node management**

- Add jump nodes by pasting share links (Hysteria2, VLESS + REALITY, Trojan, Shadowsocks, VMess); change the residential exit by pasting `host:port:user:password`.
- Several residential exits, latency tests for jumps and residentials, and switching between the three connection modes. Every change is validated with the Mihomo core before it is saved, without turning the kill switch off.

**Acceptance and maintenance**

- Automated acceptance tests in two groups: the regular tests 1-9 never go offline and take about a minute; the disruptive tests 1-3 deliberately cause failures to prove that a dead exit or a stopped service does not leak.
- After Clash Verge updates itself, the tray waits for it to settle, runs the regular tests 1-9 in the background and reports the result (an update sometimes turns TUN or service mode off). Settings can switch this off.
- One-click off/on, restore to the pre-deployment state, a desktop "restore network" shortcut, a redacted diagnostics zip, and in-app updates (the publisher's signature is checked first; an unsigned or wrongly signed release is not installed).
- The UI is in English or Chinese: it follows the Windows display language by default, and Settings → Language switches it.
- Only administrators, SYSTEM and the current user may change the program folder: ClashGuard runs the scripts in it with admin rights, so another account that could change them could gain those rights. Deploying and turning protection on tighten it; Settings can do it as well.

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
| WebRTC, QUIC (UDP) | A residential SOCKS5 is TCP only, and Mihomo sends UDP it cannot proxy out directly | The profile refuses overseas UDP; Chrome's and Edge's policies allow only proxied UDP, Firefox uses relays only; periodic STUN tests |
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

The kill switch, DNS and routing rules are identical in all three modes; only the way out for overseas traffic differs. Residential only is the simplest, but SOCKS5 itself is unencrypted: the credentials and the domains you visit cross the local network in clear text, the residential provider sees your real IP, and cross-border connections are more easily disrupted. If unsure, choose chained. Without a residential proxy yet, deploy in direct mode first and add a residential later in Nodes, which turns it into chained mode with no redeployment.

<p align="center">
  <img src="docs/images/ui-nodes.png" alt="Node manager" width="440">
</p>

## Installation

1. Download `ClashGuard-v*.zip` from [Releases](https://github.com/liuyun-c/ClashGuard-Windows/releases/latest) and extract it to a fixed location such as `D:\ClashGuard`: a folder of its own, with a name that starts with ClashGuard. Do not run it from the Desktop: some security software restricts programs there and the scripts they start. Deployment tightens this folder's permissions so that only administrators, SYSTEM and you can change it.
2. Double-click `ClashGuard.exe`. The exe is not code-signed; if SmartScreen warns, choose "More info → Run anyway".
3. On first run the deploy wizard opens. Follow its pages; the whole process takes about 10 minutes:

   | Step | What it does |
   |---|---|
   | Welcome | Checks the system, admin rights, Clash Verge and other proxy clients |
   | Connection mode | Chained, direct or residential only |
   | Nodes | Paste the jump share links and the residential SOCKS5 |
   | Write profile | Generates the routing profile, validates it with the Mihomo core and installs it in Clash Verge |
   | Service and TUN | Install the service and turn on TUN mode in Clash Verge; the wizard detects when everything is ready |
   | Turn on protection | Backs up the current settings, sets the browsers' WebRTC handling, installs the kill switch and the self-healing tasks, runs the regular acceptance tests 1-9 |
   | Done | Optionally runs the disruptive tests 1-3 |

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
| Overview | State and what to do, route map, the three scores, what each site sees, the kill switch card (switch, Pause…, TUN, Clash Verge service, self-healing tasks, DNS and per-browser WebRTC leak checks), direct programs |
| Acceptance | Run the regular tests 1-9 or the disruptive tests 1-3; the latest result of each test, and the full log |
| Records | The protection record of the last 30 days, the events of the day picked, and the raw logs |
| IP checks | The IPSuper, IPPure and ip.net.coffee check pages inside the app |
| Nodes | Add or remove jumps, change the residential exit, latency tests, connection mode |
| Clash Verge | Opens Clash Verge's own window |
| Help | Step-by-step help when offline, and the diagnostics zip |
| Settings | Autostart, IP change alerts, update checks, acceptance after Clash Verge updates, language, the restore-network shortcut, deploy wizard, program folder permissions, restore to pre-deployment state, about |

<p align="center">
  <img src="docs/images/ui-accept.png" alt="Acceptance" width="760">
</p>

**Direct programs**: the kill switch blocks every connection around the proxy, so programs that need to connect directly, such as ToDesk or Steam, may stop working. In the Direct programs card of the overview, click Add program… and pick the program's `.exe` to permit it on its own: it then connects around the proxy with the real IP, and every other program stays protected. Programs are matched by path; programs that come with Windows (svchost.exe, powershell.exe and the like) connect for many others and cannot be added. Adding and removing ask for UAC, and the list survives turning protection off and on, restarts and self-healing.

**Records**: the last 30 days, one cell per day; click a day for its timeline from 00:00 to 24:00, the running time and the number of cut-offs, IP leaks and exit IP changes, and that day's events: cut-offs and recoveries, pauses, exit IP changes, Clash Verge and ClashGuard updates, the results of acceptance runs and other tasks (each with its log), and the watchdog's repairs. The events come from the logs ClashGuard keeps anyway; nothing more is recorded.

**Side bar status**: the bottom of the side bar always shows the protection state and the overseas exit, on every page; click it for the overview.

Closing the main window leaves ClashGuard running in the tray; right-click the icon and choose Quit ClashGuard to quit. The tray app runs with normal rights and asks for UAC only for actions that need it. The kill switch is kept in place by scheduled tasks and stays active even when the tray app is not running.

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
- WebRTC in the embedded pages may connect only through relays (TURN), the same effect as the browser settings made at deployment.
- Logs, run records and the last-24-hours record stay on this machine. The diagnostics zip contains no node configuration; passwords, node addresses and user names are replaced and public IPs keep only their first two octets.

## Acceptance tests

The tests come in two groups. Run them from the Acceptance page of the main window, or run the scripts directly: the regular tests `scripts/acceptance.ps1` (normal rights, never offline) and the disruptive tests `scripts/disruptive.ps1` (admin, briefly offline with automatic recovery). The scripts and logs keep the numbers 1-12; the table maps them.

| In the app | In the logs | What it verifies |
|---|---|---|
| Regular 1 | 1 | Clash Verge in rule mode; TUN and autostart on; IPv6 off; strict-route, stack=mixed, dns-mode=hijack |
| Regular 2 | 2 | The final rule points to the overseas group, which holds only residential SOCKS5 proxies (or the jump group in direct mode), never DIRECT |
| Regular 3 | 3 | Domestic sites connect directly and show the domestic IP |
| Regular 4 | 4 | Several overseas lookup services see the same overseas exit IP, outside mainland China, Hong Kong and Macao |
| Regular 5 | 5 | DNS uses fake-ip, returns no AAAA records, and DoH goes through the overseas exit |
| Regular 6 | 6 | Connecting to 1.1.1.1 directly also leaves through the overseas exit |
| Regular 7 | 7 | The kill switch install log has no failures, and protection is not turned off |
| Regular 8 | 8 | All WFP filters and their boot-time copies are in place (the direct programs' permits included); a connection bound to the physical adapter (bypassing the TUN) is blocked; the self-healing tasks are healthy |
| Regular 9 | 12 | Overseas UDP (WebRTC, QUIC) never leaves with the real IP; the Chrome and Edge WebRTC policies and the Firefox relay setting are in place |
| Disruptive 1 | 9 | With the exit down, overseas sites fail and domestic ones work; no fallback to direct |
| Disruptive 2 | 10 | With the proxy service stopped (TUN gone), ordinary programs cannot connect |
| Disruptive 3 | 11 | After quitting the Clash Verge window, the core and TUN keep running in service mode and traffic still goes through the proxy |

How each test decides is described in [`docs/acceptance.md`](docs/acceptance.md) (Chinese).

## Emergency and rollback

If there is no network while ClashGuard is on, the proxy itself is usually the problem and the kill switch is doing its job. Try in order:

1. Open Clash Verge and wait about a minute.
2. Turn off the Protection switch in the main window (or use Pause… to get online for a while).
3. If the tray app will not open, double-click "ClashGuard 恢复网络" on the Desktop.
4. If scripts cannot run, run `ClashGuard.exe --wfp-remove`.

The complete steps, including every manual command, are in [`docs/emergency.en.md`](docs/emergency.en.md). Take a photo of it after deploying.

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
| `C:\Program Files\ClashGuard\` | The scripts for self-healing, turning off and restoring (`watchdog.ps1`, `off.ps1`, `restore.ps1`, `acceptance.ps1`, `wfp.cs`), `backup-path.txt` pointing to the first backup, the direct program list `direct-apps.txt`, and logs |
| Windows Filtering Platform | The ClashGuard sublayer with 22 persistent filters, plus 22 boot-time copies; with direct programs set, 4 more permits and their boot-time copies |
| Scheduled tasks | `ClashGuard` (every minute) and `ClashGuardRepair` (every 5 minutes and at startup), running as SYSTEM |
| Clash Verge | Profile `guard` made current; TUN, service mode and autostart on; DNS override and IPv6 off |
| Registry | Chrome policy `WebRtcIPHandling`, Edge policy `WebRtcLocalhostIpHandling`; autostart entries for Clash Verge and ClashGuard |
| Firefox | A block setting `media.peerconnection.ice.relay_only` at the end of each profile's `user.js` (marked with ClashGuard comments; the rest of the file is kept) |
| Desktop | The "ClashGuard 恢复网络" (restore network) shortcut |
| The program folder (such as `D:\ClashGuard`) | Administrators and SYSTEM full control, the current user modify, other accounts read only (nothing inherited from the parent folder); only a folder whose name starts with ClashGuard and that holds just the release |
| `%USERPROFILE%\clash-guard-backup\` | A full backup of the pre-deployment state, with a `restore.ps1` for that backup |
| `%APPDATA%\ClashGuard\` | Tray logs, acceptance and action records, the protection record (last 31 days) |

ClashGuard does not modify Windows Firewall. Versions 0.4 and earlier built the kill switch on Windows Firewall; in 0.5, turning protection off and on again restores the firewall settings the old version changed and moves to the WFP kill switch.

## Building from source

Requires the [.NET SDK](https://dotnet.microsoft.com/download) (the target framework is .NET Framework 4.8):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1       # dist\ClashGuard\ and a zip
powershell -NoProfile -ExecutionPolicy Bypass -File app\test.ps1        # regression tests
powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1 # regenerate the screenshots from sample data
```

GitHub Actions builds and runs the regression tests on every push; pushing a `v*` tag packages the zip and uploads it to that release. Before publishing, the maintainer runs `app\sign-release.ps1 -Tag vX.Y.Z` with their own private key to sign the zip and upload the signature; the in-app updater installs only releases with a valid signature.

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
| [`docs/acceptance.md`](docs/acceptance.md) | How the regular and disruptive tests and the DNS leak check decide (Chinese) |
| [`docs/emergency.en.md`](docs/emergency.en.md) | Emergency guide |

## Known limitations

- The kill switch stops programs from connecting around the proxy: ToDesk, Steam and other apps that rely on direct connections may not work. Set them as direct programs (they then use the real IP), or turn protection off for a while.
- Direct programs are permitted by path: when an update moves a program to a new folder, click Choose again in the Direct programs card (the tray says when a file is gone); helper processes it connects through (a separate updater or service) have to be added as well.
- Firefox is set to use WebRTC relay servers only: video calls on pages that configure no TURN server may fail to connect in Firefox; Chrome and Edge are not affected.
- The residential proxy is TCP only, so overseas UDP is refused: overseas games and voice or video calls that require UDP do not work (browsers fall back to TCP; domestic UDP is unaffected).
- The exe is not code-signed, so SmartScreen may warn on first run.
- The embedded IP check pages need the WebView2 runtime; without it only those pages are unavailable.

## Disclaimer

- Use only on networks and devices you own or are authorized to use.
- This project provides no nodes, subscriptions or residential proxies; the sample profiles contain no real credentials.
- Deployment changes network settings; make sure you have a fallback (a phone hotspot, for example) before deploying. The authors are not responsible for lost connectivity, data or accounts.

Released under the [MIT License](LICENSE).
