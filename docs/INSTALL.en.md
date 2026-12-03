# Install

**English** | [中文](INSTALL.md)

## Prerequisites

- Windows 11 (Windows 10 22H2+ also works)
- Administrator
- Clash Verge Rev 2.x
- Your residential SOCKS5 (host / port / username / password)
- Pick a connection mode first:
  - **Chained** (recommended): PC → jump node → residential. Also needs your jump node(s) (Hysteria2 / VLESS+REALITY, etc.).
  - **Residential only** ("只用住宅"): PC → residential. No jump; the provider must accept direct connections. SOCKS5 is not encrypted: the username/password and the domains you visit cross your local network in clear text, and the provider sees your real IP.
  - **Direct** ("直连", jump only, no residential yet): PC → jump node → website. Only the jump node(s); websites see the jump's IP. Add a residential later in ClashGuard's node manager.
- Quit v2rayN and other proxy clients first: their TUN and system proxy take the traffic, and the checks after turning on TUN never pass.

## Steps

### 1. Install Clash Verge Rev

Download from https://github.com/clash-verge-rev/clash-verge-rev/releases, or:

```powershell
winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements
```

Install and open it once.

### 2. Install Service Mode

Settings → Service Mode (the gear/warning triangle) → install the service.

![TUN mode requires the system service: click "Install Service"](images/clash-verge-install-service.png)

Verify:

```powershell
Get-Service clash_verge_service | Select Status
```

### 3. Add the profile

Pick the template for your mode, copy it to a local Clash Verge profile and replace every `<...>`:

- Chained: `config/guard.example.yaml`
- Residential only: `config/guard.direct.example.yaml` (no jump; skip the `<JUMP_...>` items below)

- `<JUMP_NODE_1>` / `<JUMP_NODE_2>`: jump node names
- `<JUMP_1_HOST>` / `<JUMP_1_PORT>` / `<JUMP_1_PASSWORD>` / `<JUMP_1_SNI>`
- `<JUMP_2_HOST>` / `<JUMP_2_PORT>` / `<JUMP_2_UUID>` / `<JUMP_2_SNI>` / `<JUMP_2_REALITY_PUBLIC_KEY>` / `<JUMP_2_REALITY_SHORT_ID>`
- `<RESIDENTIAL_HOST>` / `<RESIDENTIAL_PORT>` / `<RESIDENTIAL_USERNAME>` / `<RESIDENTIAL_PASSWORD>`
- `<RESIDENTIAL_IP>`: the residential server address. If a local app connects to it directly (AdsPower, etc.), this rule routes it via `Jump` (`DIRECT` in the residential-only template); otherwise `MATCH` sends it back into the residential proxy itself.

With Clash Verge closed, install the filled YAML:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install_profile.ps1 -ProfilePath "$env:TEMP\guard.yaml"
```

It backs up `profiles.yaml` and makes `guard` current; you can also copy the file into `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles\` and select it in the UI.

## Adding nodes / switching residential

The `guard` profile is local, so edit it directly (no subscription update overwrites it):

1. Profiles → hover `guard` → Edit, or open `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles\guard.yaml`.
2. Add a proxy under `proxies:`; add its name to the `Jump` group (or to `Overseas` for a residential).
3. For a new residential used directly by local apps (AdsPower, etc.), add `IP-CIDR,<RESIDENTIAL_IP>/32,Jump,no-resolve` so the app reaches the server through the jump (residential-only mode: `DIRECT`, and no `dialer-proxy` on the new residential).
4. Save, click the `guard` card to reload (a few seconds offline).
5. Verify: `curl.exe --noproxy '*' -s https://ipinfo.io/ip`.

`Overseas` may hold several residentials (one in use at a time): keep it `type: select` (never url-test / fallback / load-balance, which change the IP by themselves), give every residential the same `dialer-proxy` (none in direct mode) and its own route rule. The tray's 管理节点 does all of this and switches between them with "用这个".

### 4. Enable TUN

Enable TUN and wait for `Meta`:

![Settings → TUN mode (enabled)](images/clash-verge-tun-switch.png)

> This is the target state after deploy: TUN on, auto-launch on, IPv6 off, system proxy off. `deploy.ps1` verifies these.

```powershell
Get-NetAdapter -Name Meta | Select Status
Get-NetTCPConnection -LocalPort 7897 -State Listen
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

Note: Clash Verge's `config.yaml`/`dns_config.yaml` override the profile. If IPv6 is still on or `strict-route` is off after TUN comes up, set `ipv6: false`, `tun.strict-route: true`, `tun.stack: mixed`, `tun.dns-mode: hijack` and `dns.ipv6: false` in those files. `scripts/deploy.ps1` fixes and verifies them automatically.

### 5. One-shot deploy

As admin:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1 -Mode chain   # direct (jump only): -Mode jump; residential only: -Mode direct
```

It runs preflight → backup → the browsers' WebRTC settings (Chrome and Edge policies, Firefox's user.js) → kill switch (WFP filters and two self-healing tasks) → the desktop "ClashGuard 恢复网络" (restore network) shortcut → acceptance. It also stops v2rayN/sing-box, clears the system proxy and disables `singbox_tun` first, so Clash Verge is the only active client.

### 6. Acceptance

`scripts/acceptance.ps1` runs 1-8 and 12 by default; `-Disruptive` adds 9-11; `-Mode chain|direct|jump` makes test 2 check the connection mode.  
9-11 can also be run on their own with `scripts/disruptive.ps1` as administrator: the script switches to the dead node, stops the service and exits the Clash Verge window by itself; 9 and 10 briefly cut the network and recover automatically after each test. With the tray app deployed, both groups can be run from the 验收 (acceptance) page of the main window, where the regular tests 1-9 are the scripts' 1-8 and 12, and the disruptive tests 1-3 are 9-11. See `docs/acceptance.md`.

### 7. Roll back

- Temporary off: `C:\Program Files\ClashGuard\off.ps1`
- Back to v2rayN: `C:\Program Files\ClashGuard\restore.ps1`
- No network: `docs/emergency.md`

## Notes

- The kill switch blocks ordinary direct egress; apps such as ToDesk and Steam may stop working. Permit them on their own as direct programs in the tray app (they then use the real IP), or turn protection off for a while.
- In service mode, exiting the GUI does not stop the core/TUN; traffic is still proxied, not leaked.
- Never commit the profile with credentials.
