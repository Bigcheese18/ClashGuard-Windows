# ClashGuard Windows

**English** | [中文](README.md)

Leak-proof setup for Windows 11 + Clash Verge Rev + Mihomo TUN: domestic direct, overseas via a residential SOCKS5 (through a jump node with `dialer-proxy`), WebRTC leak prevention, a default-Block outbound kill switch, a self-healing watchdog, one-command off/restore, and 11 acceptance tests.

> Not an official Clash Verge project. No nodes/subscriptions included. Every `<...>` in the example config is a placeholder.

## One-sentence deploy (for AI)

> Clone https://github.com/Bigcheese18/ClashGuard-Windows and follow AI_DEPLOY.en.md to deploy ClashGuard on my Windows 11 machine. Install Clash Verge from https://github.com/clash-verge-rev/clash-verge-rev/releases. My jump node is `<...>` and my residential SOCKS5 is `<...>`. After install, run scripts/acceptance.ps1 (1-8) and scripts/disruptive.ps1 (9-11), and give me the 11 results.

The AI follows `AI_DEPLOY.en.md`; you only provide the node/residential details and click "Service Mode"/enable TUN once in Clash Verge. If Clash Verge is not installed, the AI downloads the installer from the Releases link above (you click through the installer/UAC) and installs the profile with `scripts/install_profile.ps1`.

## What it solves

A normal TUN only routes traffic into the proxy:

- If the proxy/TUN dies, Windows falls back to the WLAN default route and leaks the real IP.
- Windows Firewall explicit Allow rules beat the default Block; apps with existing Allow rules (ToDesk/Claude/svchost DNS/packaged apps) can bypass the TUN even when it is up.
- Chrome WebRTC enumerates all interfaces and binds UDP to the WLAN IP; sing-box `strict_route` does not block such source-bound packets, so browserleaks sees the real IP.

ClashGuard adds a layer on top of the TUN:

- Default outbound **Block**, allowing only TUN(Meta), the proxy core/service, loopback, LAN, DHCP.
- Back up and disable the machine's existing outbound Allow rules (144 on our test box), otherwise the default Block does not stop them.
- Stop the services behind SharedAccess/SSDP/UPnP dynamic Allow rules.
- Watchdog every minute + at boot: re-add rules, re-disable existing Allow rules, re-apply Block, re-register tasks.
- `off.ps1` to turn it off; `restore.ps1` to go back to v2rayN; three snapshots + automatic rollback.

## Layout

- `scripts/`: killswitch_install/off/watchdog, acceptance, restore, cutover, backup, harden, webrtc probe, deploy.
- `config/guard.example.yaml`: sanitized profile template.
- `docs/`: manual, install, architecture, acceptance, emergency, requirements, audit findings.
- `AI_DEPLOY.md` / `AI_DEPLOY.en.md`: one-sentence deploy checklist.
- `README.md` / `README.en.md`: Chinese / English.

## Quick start

First install Service Mode and enable TUN in Clash Verge:

![TUN mode requires the system service: click "Install Service"](docs/images/clash-verge-install-service.png)

![Target state after deploy: TUN on, auto-launch on, IPv6 off, system proxy off](docs/images/clash-verge-tun-switch.png)

Then:

1. As admin: `scripts/deploy.ps1` (cutover → backup → kill switch → acceptance 1-8).
2. It expects Clash Verge Service Mode installed and `config/guard.example.yaml` already copied into a local profile with every `<...>` replaced.
3. `deploy.ps1` also fixes `config.yaml`/`dns_config.yaml` (IPv6, strict-route, stack, dns-mode) and stops v2rayN.
4. Run `scripts/acceptance.ps1` (1-8; `-Disruptive` for 9-11).
5. Off: `C:\Program Files\ClashGuard\off.ps1`; restore: `restore.ps1`.
6. Prefer doing it by hand: see `docs/manual.md`.

## Pitfalls (tested)

1. In PowerShell 5.1, `Set-NetFirewallProfile -Enabled` must be a bare `True`/`False`; `[bool]$x` throws a GpoBoolean conversion error, and it throws after the rules were deleted — instant network lockout.
2. When turning off, restore the profiles **before** deleting rules; the reverse leaves "default Block + zero allow rules" and cuts the network.
3. `Set-NetFirewallRule -PolicyStore ActiveStore` does not reliably apply to persistent rules; write to the default store + ActiveStore. Assertions include Dynamic rules: those disappear only when the owning service stops, never by excluding them.
4. Dynamic rules (SharedAccess/SSDP/UPnP) need the owning services stopped, not just the rules disabled.
5. Do not overwrite `firewall-original.json` on re-install; detect an active Block and go through off/restore.
6. In PowerShell 5.1 `curl` is an alias for `Invoke-WebRequest`; do not name a function `Curl`.
7. A UTF-8 no-BOM script is read as ANSI by 5.1; Chinese paths/`中国` become mojibake. Save as UTF-8 BOM or read with `-Encoding UTF8`.
8. In Clash Verge service mode, exiting the GUI does not stop the core/TUN; verify the core/TUN state when testing "client exit", otherwise "still proxied" is misread as a failure.
9. If a local app connects to the residential SOCKS5 directly (anti-detect browsers such as AdsPower), route the residential server address itself via the jump; otherwise the final `MATCH` sends that connection back into the residential proxy and the SOCKS5 handshake is closed immediately.

## Acceptance (this machine)

9-11 can run automatically (admin PowerShell): `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\disruptive.ps1` (9/10 briefly cut the network; the script restores after each step; log at `scripts\disruptive.log`).

| # | Item | Result |
|---|---|---|
| 1 | rule mode/TUN/auto-launch/IPv6 off/strict-route/mixed/hijack | PASS |
| 2 | last rule `MATCH` targets the single overseas group; only the residential SOCKS5 (via jump) | PASS |
| 3 | domestic direct, myip shows China | PASS |
| 4 | ipify/ipinfo/httpbin same IP, country=US | PASS |
| 5 | fake-ip/no AAAA/DoH `#Overseas` | PASS |
| 6 | 1.1.1.1 trace egress=residential, loc=US | PASS |
| 7 | install segment has no FAIL, no off.flag | PASS |
| 8 | profiles Enabled+Block, rules Enabled, watchdog running, existing Allow=0 | PASS |
| 9 | dead node: claude/ipify fail, baidu 200, no DIRECT fallback | PASS |
| 10 | TUN off: ordinary curl exit 7/28 blocked | PASS |
| 11 | GUI exit: core/TUN still up, traffic still proxied, not a leak | PASS (no leak) |

## Checking for leaks (domestic vs overseas sites)

The rules send domestic traffic direct and everything else through the residential exit, so **the IP you see depends on which site you open**:

| Type | Examples | Expected IP |
|---|---|---|
| Domestic (direct) | Baidu, Bilibili, Taobao, WeChat, `ippure.com`, `myip.ipip.net` | your Chinese home IP |
| Overseas (residential) | `ipsuper.com`, `ipinfo.io`, `ipify.org`, `browserleaks.com`, Claude, Google | a US residential IP (the pool may rotate) |

A Chinese-language site is not necessarily domestic: `ippure.com` is direct (CN IP) while `ipsuper.com` goes overseas (US IP) — both are correct. Routing follows the rule set, not the language.

Recommended: **https://ipsuper.com** — it shows the IP type (native/residential), location, a safety score, and a WebRTC leak test. Open it and confirm the IP is a US residential address.

Tips:

- The **IP info card on the Clash Verge home page** is the most direct check: it queries through the proxy, so a US residential exit (e.g. Comcast) is correct.
- The search box on `ipsuper.com` **remembers the last query**; that value is not the current exit. Clear it with × or use an incognito window. To see what the site backend actually sees, open `https://cf.ipsuper.com/cdn-cgi/trace` and check `ip=` / `loc=`.
- Judge by the detection result / backend IP, not by a value left in a search box.
- Use an incognito window or a hard refresh (`Ctrl+Shift+R`); a long-open tab may show a cached IP.
- A domestic site showing a Chinese IP is expected, not a leak. Only an overseas site showing a Chinese IP is a problem.
- For WebRTC, use `https://browserleaks.com/webrtc`; the public IP must not be your Chinese IP.

## Disclaimer

- Use only on networks/devices you own or are authorized to test.
- No nodes, subscriptions or residential proxies are provided; the example config contains no real credentials.
- The kill switch blocks ordinary direct egress; UDP apps such as ToDesk/Steam may temporarily stop working; turn it off to restore.
- Test on a lab machine / after a backup; the author is not responsible for network, data or account issues.
