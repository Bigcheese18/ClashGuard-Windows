# AI Deploy Runbook

**English** | [中文](AI_DEPLOY.md)

> For AI coding agents (Claude Code / Codex / Cursor ...). The user sends one message; the agent executes this file top to bottom.
> Humans who want to understand the design: [`docs/architecture.md`](docs/architecture.md).

Message template for the user:

> Follow AI_DEPLOY.en.md in https://github.com/Bigcheese18/ClashGuard-Windows to deploy ClashGuard on this Windows 11 machine.
> Connection mode: chained / direct (jump only) / residential only (if omitted, the AI asks first)
> Jump node: `<share link or host/port/password>` (not needed for residential only)
> Residential SOCKS5: `<host:port:user:pass>`
> When done, run acceptance.ps1 (1-8, 12) and disruptive.ps1 (9-11) and give me the 12 results as a table.

---

## Rules (read first)

- **Follow the steps in order.** After each step check its "Success" criteria; if not met, follow "On failure". Do not skip steps or invent workarounds.
- **[STOP: ask user]** means wait for the user's reply or action before continuing.
- All commands are **Windows PowerShell 5.1**. Always call `curl.exe`, never the `curl` alias.
- `$repo` is the local repo path, default `$env:USERPROFILE\ClashGuard-Windows`.
- **Credentials** (node passwords, UUIDs, REALITY keys, residential user/pass) may only exist in `%TEMP%\guard.yaml` and the Clash Verge profile folder. Never print them, log them, or commit them. Mask with `***` when confirming with the user.
- Steps 6 and 7 cause **brief network outages** (seconds to tens of seconds), including your own connection to the model service. This is expected: the commands block locally; wait for them to finish, then read the logs. Do not retry or interrupt.

---

## Step 0: Get the repo

```powershell
$repo = Join-Path $env:USERPROFILE 'ClashGuard-Windows'
if (-not (Test-Path $repo)) {
    if (Get-Command git -ErrorAction SilentlyContinue) {
        git clone https://github.com/Bigcheese18/ClashGuard-Windows.git $repo
    } else {
        $zip = Join-Path $env:TEMP 'clashguard.zip'
        curl.exe -L -o $zip https://github.com/Bigcheese18/ClashGuard-Windows/archive/refs/heads/main.zip
        Expand-Archive $zip -DestinationPath $env:TEMP -Force
        Move-Item (Join-Path $env:TEMP 'ClashGuard-Windows-main') $repo
    }
}
Set-Location $repo
```

- **Success**: `$repo\scripts\deploy.ps1` exists.
- **On failure**: GitHub unreachable (common on a fresh machine in China) → **[STOP: ask user]** to use a phone hotspot / existing proxy, or download the zip manually into `$repo`.

Then read: `README.en.md`, this file, `docs/architecture.md`, `config/guard.example.yaml` (chained template), `config/guard.direct.example.yaml` (residential-only template).

## Step 1: Health check (read-only)

```powershell
[Environment]::OSVersion.Version                       # 10.0.19045+ (Win10 22H2) or 10.0.22000+ (Win11)
$PSVersionTable.PSVersion                              # 5.1 is fine
([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Get-Process v2rayN, sing-box, clash*, verge*, tailscale* -ErrorAction SilentlyContinue | Select Name, Path
Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object ServerAddresses | Select InterfaceAlias, ServerAddresses
Get-NetAdapter | Select Name, InterfaceDescription, Status
Get-NetFirewallProfile | Select Name, Enabled, DefaultOutboundAction
Get-ScheduledTask -TaskName 'ClashGuard*' -ErrorAction SilentlyContinue
```

Report to the user and **[STOP: ask user]** to confirm:

- Admin or not (fine either way; steps 6/7 raise UAC).
- Other proxy apps (v2rayN, sing-box, other Clash): they will be stopped; `restore.ps1` can bring v2rayN back.
- Tailscale or DNS `100.100.100.100`: competes with the TUN for DNS; suggest quitting Tailscale.
- Existing `ClashGuard*` tasks: already installed; see "Re-deploy" below.

## Step 2: Choose the connection mode, confirm node details

**[STOP: ask user] Choose the connection mode first**; do not write the profile before they choose. If their message already states it, repeat it back and have them confirm. You can send this as is:

> Before deploying, pick a connection mode:
>
> **A. Chained (recommended)**: this PC → jump node → residential SOCKS5 → website. Needs a jump node + the residential SOCKS5. The residential provider only sees the jump node's IP; your local network only sees you connecting to the jump node.
>
> **C. Residential only ("只用住宅", no jump)**: this PC → residential SOCKS5 → website. Needs only the residential SOCKS5, and the provider must be reachable directly from your network. SOCKS5 itself is not encrypted: the username/password and the domains you visit cross your local network in clear text, the residential provider sees your real IP, and cross-border SOCKS5 is more likely to be throttled or cut.
>
> **B. Direct ("直连", jump only, no residential)**: this PC → jump node → website. Needs only jump nodes; websites see the jump node's IP (usually a datacenter IP, not a residential one). The kill switch works the same; once you have a residential, add it in ClashGuard's Nodes window and it becomes A, no redeploy needed.
>
> If unsure, pick A; if you have not bought a residential yet, pick B. Which one?

| Choice | Template | Details needed | `$mode` (used in step 6) |
|---|---|---|---|
| A Chained | `config/guard.example.yaml` | jump node + residential SOCKS5 | `chain` |
| B Direct (jump only) | `config/guard.example.yaml`, residential removed in step 4 | jump nodes only | `jump` |
| C Residential only | `config/guard.direct.example.yaml` | residential SOCKS5 only | `direct` |

Record the choice:

```powershell
$mode = 'chain'   # 'jump' if the user picked B (direct), 'direct' if C (residential only)
```

Then confirm the details (B has no residential row, C has no jump row):

| Item | Required fields |
|---|---|
| Jump node (1-2) | Hysteria2: host, port, password, sni. VLESS+REALITY: host, port, uuid, sni, public-key, short-id. Share links (`hysteria2://`, `vless://`) are fine; parse them |
| Residential SOCKS5 | host, port, username, password |

- Missing fields → **[STOP: ask user]**, all in one question.
- The next two apply to chained mode only. Only 1 jump: delete the `<JUMP_NODE_2>` proxy entry and its reference in the `Jump` group.
- Other protocols (trojan, vmess, ss...): write a Mihomo proxy entry and add it to `Jump`, before `Dead`.

## Step 3: Install Clash Verge Rev (skip if present)

```powershell
$cv = @("$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$cv
```

If missing, either:

```powershell
# A. winget
winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements

# B. no winget: latest x64 installer from GitHub Releases
$rel = Invoke-RestMethod https://api.github.com/repos/clash-verge-rev/clash-verge-rev/releases/latest
$asset = $rel.assets | Where-Object { $_.name -match 'x64-setup\.exe$' } | Select-Object -First 1
$setup = Join-Path $env:TEMP $asset.name
curl.exe -L -o $setup $asset.browser_download_url
Start-Process $setup -Wait
```

**[STOP: ask user]** to click through the installer and UAC. Then start it once so it creates its data folder, and quit completely:

```powershell
Start-Process (Get-Item "$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
Start-Sleep 15
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force
Test-Path "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev"
```

- **Success**: last line is `True`.
- Releases page (manual download): https://github.com/clash-verge-rev/clash-verge-rev/releases

## Step 4: Build and install the profile

1. Copy the template for the chosen mode (chained and direct: `config\guard.example.yaml`; residential only: `config\guard.direct.example.yaml`) to `$env:TEMP\guard.yaml` and replace **every** `<...>`:
   - `<JUMP_NODE_1>`/`<JUMP_NODE_2>` (chained only): display names you choose (e.g. `HY2-Tokyo`), identical in `proxies` and the `Jump` group.
   - `<RESIDENTIAL_IP>`: the residential server IP. If the residential host is a domain, replace the whole `IP-CIDR,<RESIDENTIAL_IP>/32,Jump,no-resolve` line with `DOMAIN,<residential domain>,Jump` (`DIRECT` in the direct template).
   - Chained: keep the `Dead` node (test 9). Both: keep the group names `Jump`/`Overseas` and the rule order.
   - The residential-only template has **no** `dialer-proxy` on the residential; do not add one. Do not remove `dialer-proxy: "Jump"` from the chained template.
   - Option B (direct, jump only): use the chained template and fill in only the jumps; then delete the whole `ResidentialSOCKS5` node (`- name: "ResidentialSOCKS5"` and its indented lines), change the `Overseas` group's member from `"ResidentialSOCKS5"` to `"Jump"` (its only member), and delete the rule `IP-CIDR,<RESIDENTIAL_IP>/32,Jump,no-resolve`. Keep the `Jump` group and its `Dead` node. A residential is added later in ClashGuard's Nodes window → Residential exits → Add as new exit.
2. Self-check (prints a count only):

   ```powershell
   (Select-String -Path "$env:TEMP\guard.yaml" -Pattern '<[A-Z0-9_]+>|<\.\.\.>').Count   # must be 0
   ```

3. Make sure Clash Verge is fully closed, then install:

   ```powershell
   Get-Process clash-verge -ErrorAction SilentlyContinue | Stop-Process -Force
   powershell -NoProfile -ExecutionPolicy Bypass -File "$repo\scripts\install_profile.ps1" -ProfilePath "$env:TEMP\guard.yaml"
   ```

   It backs up `profiles.yaml` → installs the profile as `guard` and makes it current → in `verge.yaml` turns on TUN and auto-launch, turns off DNS override → sets the auto-launch Run key.

- **Success**: output contains `profiles.yaml updated; current=guard`.
- **On failure**: placeholders left → back to 1; Clash Verge running → quit and rerun.

## Step 5: User enables service mode and TUN

```powershell
Start-Process (Get-Item "$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
```

**[STOP: ask user]** In Clash Verge: **Settings → Virtual NIC mode → Install Service (UAC) → turn on Virtual NIC mode**. You can show these:

![TUN mode needs the system service: click "Install Service"](docs/images/clash-verge-install-service.png)

![Settings → Virtual NIC mode (on)](docs/images/clash-verge-tun-switch.png)

When the user confirms, verify (first rule-set download can take tens of seconds; retry up to 6 times, 10 s apart):

```powershell
(Get-Service clash_verge_service).Status                                    # Running
(Get-NetAdapter -Name Meta -ErrorAction SilentlyContinue).Status            # Up
[bool](Get-NetTCPConnection -LocalPort 7897 -State Listen -ErrorAction SilentlyContinue)   # True
Get-ChildItem "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev\ruleset" -ErrorAction SilentlyContinue | Select Name, Length   # two loyalsoldier-*.yaml, >100 bytes each
curl.exe --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204   # 204
```

- **Success**: all five hold.
- **On failure**:
  - Service not Running / no Meta → user has not installed the service or enabled TUN; ask again.
  - Not 204 → node details are wrong. Check node latency in the `Jump` group on the Clash Verge Proxies page (residential only: the residential in `Overseas`); fix `%TEMP%\guard.yaml` and redo step 4. If residential only never works, the provider most likely does not accept direct connections from your network: **[STOP: ask user]** whether to switch to chained.
  - No ruleset files → rule-set download failed (`cdn.jsdelivr.net` unreachable); update the rule providers on the Clash Verge Rules page.
  - No ruleset files **and** no 204, while step 1 found v2rayN / sing-box / xray still running (`singbox_tun` Up in `Get-NetAdapter`, a system proxy such as `127.0.0.1:10808`) → the other client's TUN and system proxy take the traffic and Clash Verge is not used at all. The deploy script stops them only in step 6, so this step never passes. **[Stop: ask the user]** to right-click the v2rayN tray icon → Exit (or, with their OK, `Get-Process v2rayN, sing-box, xray -ErrorAction SilentlyContinue | Stop-Process -Force`, from an elevated PowerShell if they run as administrator), then check again.

## Step 6: One-shot deploy (admin)

What it does (see `scripts/deploy.ps1`): cutover (stop v2rayN/sing-box, clear system proxy, fix Clash Verge `config.yaml`, restart) → preflight → backup → Chrome WebRTC policy → kill switch → tests 1-8 and 12.

Run directly if already admin; otherwise elevate via UAC and **wait**:

```powershell
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$repo\scripts\deploy.ps1`"", '-Mode', $mode)
$p.ExitCode
$log = Get-ChildItem "$env:USERPROFILE\clash-guard-backup\deploy-*\deploy.log" | Sort-Object LastWriteTime | Select-Object -Last 1
Get-Content $log.FullName
Get-Content "$repo\scripts\acceptance.log" -Tail 15
```

Tell the user: "A UAC prompt will appear, click Yes; the window closes by itself." `-Mode` makes acceptance test 2 check that the profile really is the mode the user chose.

- **Success**: `ExitCode` 0; `deploy.log` ends with `ClashGuard deploy done`; TEST 1-8 and TEST 12 PASS in `acceptance.log` (9-11 SKIP is normal).
- **On failure**:
  - The `FAIL:` line in `deploy.log` is the reason. A kill-switch failure mid-install **rolls back automatically**; the network stays up.
  - Details: `C:\Program Files\ClashGuard\killswitch-install.log`, `cutover.log`.
  - `ExitCode` 1 with only some tests failing: send those lines to the user and check `docs/acceptance.md`. Do **not** turn off the kill switch on your own.

## Step 7: Disruptive tests 9-11 (admin, ~2-5 min)

Runs 11 (quit GUI), 9 (chained: switch `Jump` to `Dead`; residential only: no jump, so a temporary firewall Block on the residential server address, removed afterwards), 10 (stop `clash_verge_service` so the TUN disappears). 9/10 cut the network briefly; each restores itself.

```powershell
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$repo\scripts\disruptive.ps1`"")
$p.ExitCode
Get-Content "$repo\scripts\disruptive.log" | Select-String 'TEST(9|10|11) (PASS|FAIL|SKIP)|restored=|RESULT'
```

- **Success**: `ExitCode` 0; `RESULT 9/10/11` PASS; every `restored=True`.
- Test 11 PASS means "in service mode the core/TUN survive quitting the GUI and traffic is still proxied". **That is not a leak.**
- **On failure**: `restored=False` → run "Emergency recovery" now; other FAILs → send the log lines to the user.

## Step 8: Report to the user

Use this format (no credentials, no full real IPs; country/ISP is enough):

```
ClashGuard deployed

| # | Test | Result | Notes |
|---|---|---|---|
| 1 | Rule mode/TUN/auto-launch/IPv6 off/strict-route | PASS | |
| ... 11 rows ... |

- Connection mode: chained / direct / residential only
- Overseas exit: <country/ISP>   CN direct: China
- Kill switch off: admin  C:\Program Files\ClashGuard\off.ps1
- Back to pre-deploy: admin  C:\Program Files\ClashGuard\restore.ps1
- Backup: %USERPROFILE%\clash-guard-backup\deploy-<time>
- Please photograph docs/emergency.md for offline first aid
- Desktop shortcut "ClashGuard 恢复网络": double-click when offline, choose Yes in UAC; it turns the kill switch off
- For day-to-day status and on/off, use the tray app ClashGuard.exe (README "Daily use"; do not run it from the Desktop)
- Restart Chrome once so the WebRTC policy takes effect
```

---

## Emergency recovery (if any step breaks the network)

```powershell
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','"C:\Program Files\ClashGuard\off.ps1"'
```

Still offline → run `restore.ps1` from the same folder; scripts won't run → have the user follow `docs/emergency.md`.

## Re-deploy / already installed

- Running `deploy.ps1` while the kill switch is active is safe: it skips cutover, keeps the original firewall snapshot (`firewall-original.json`) and first-backup pointer (`backup-path.txt`), and refreshes the rules.
- Clean start: `off.ps1`, then `restore.ps1`, then start again from step 4.

## Never

- Commit or upload `guard.yaml`, `profiles/`, `clash-verge.yaml`, any `.log`, or backup folders.
- Print node passwords, UUIDs, REALITY keys, residential credentials or full real IPs anywhere.
- Write the profile before the user has chosen a connection mode (chained / direct / residential only) and confirmed node details; switch to residential only or remove `dialer-proxy` unless the user chose it; run `deploy.ps1` or `killswitch_install.ps1` before the TUN is up.
- Skip preflight, set default Block yourself with `Set-NetFirewallProfile`, or delete `ClashGuard` firewall rules by hand (wrong order = offline; use `off.ps1`).
- Edit scripts under `scripts/` to "work around" a failure; report the failure to the user instead.
