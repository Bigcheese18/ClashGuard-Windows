# One-sentence deploy (for AI)

**English** | [中文](AI_DEPLOY.md)

Send this to any AI that can run PowerShell (Claude Code / Codex / Cursor, etc.):

> Clone https://github.com/Bigcheese18/ClashGuard-Windows and follow AI_DEPLOY.en.md to deploy ClashGuard on my Windows 11 machine. Install Clash Verge from https://github.com/clash-verge-rev/clash-verge-rev/releases. My jump node is `<...>` and my residential SOCKS5 is `<...>`. After install, run scripts/acceptance.ps1 (1-8) and scripts/disruptive.ps1 (9-11), and give me the 11 results.

The AI follows the checklist below; you only provide the node/residential details and click "Service Mode"/enable TUN once in Clash Verge. If Clash Verge is not installed, the AI downloads the installer from Releases (you click through the installer/UAC).

## The AI must do this in order

1. Read `README.en.md`, `docs/INSTALL.en.md`, `AI_DEPLOY.en.md`, `docs/architecture.md`.
2. Check the environment and confirm details: Windows 11, admin; jump node (host/port/password or UUID/REALITY), residential SOCKS5 (host/port/user/pass).
3. If Clash Verge Rev is not installed, install it:
   - Releases: https://github.com/clash-verge-rev/clash-verge-rev/releases
   - Use the GitHub API to get the latest x64 installer and run it: https://api.github.com/repos/clash-verge-rev/clash-verge-rev/releases/latest
   - The installer/UAC needs the user to click; open it once so it creates its config directory, then exit completely (tray → Exit).
   - With winget: `winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements`
4. Generate and install the profile: copy `config/guard.example.yaml` to `%TEMP%\guard.yaml` and replace every `<...>` (nodes, residential, `<RESIDENTIAL_IP>`).
   - If the residential server is a hostname, replace the `IP-CIDR,<RESIDENTIAL_IP>/32` rule with `DOMAIN-SUFFIX,<residential-host>`.
   - **Never commit, upload, print or log the profile with credentials.**
   - With Clash Verge closed, run:

     ```powershell
     powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install_profile.ps1 -ProfilePath "$env:TEMP\guard.yaml"
     ```

     It backs up `profiles.yaml`, installs the profile as `guard` and makes it current; it also turns TUN and auto-launch on and DNS override off in `verge.yaml`. It refuses if placeholders remain or Clash Verge is still running.
5. Have the user: Settings → Service Mode (install service) → enable TUN.

   ![TUN mode requires the system service: click "Install Service"](docs/images/clash-verge-install-service.png)

   ![Settings → TUN mode (enabled)](docs/images/clash-verge-tun-switch.png)
6. As admin, run `scripts/deploy.ps1`. It does:
   - cutover: stop v2rayN/sing-box, clear the system proxy, disable `singbox_tun`
   - fix `config.yaml`/`dns_config.yaml` (`ipv6:false`, `strict-route:true`, `stack:mixed`, `dns-mode:hijack`) and start Clash Verge
   - preflight: TUN `Meta` Up, `clash_verge_service` Running, 7897 listening, `curl --noproxy '*'` 204
   - backup: v2rayN/Clash config + firewall profiles + existing outbound Allow names + services
   - kill switch: add allow rules → back up/disable existing Allow → stop SharedAccess/SSDP/UPnP → default Block → dual-channel 204
   - acceptance: `scripts/acceptance.ps1` (1-8; 9-11 need the user)
7. Give the user the 11 results; 9-11 can run automatically (admin): `powershell -File .\scripts\disruptive.ps1` (9/10 briefly cut the network; the script restores). Manual cooperation is in `docs/acceptance.md`. In service mode, exiting the GUI while the core/TUN stays up and traffic is still proxied (204) is a PASS for test 11, not a leak.
8. On failure: run `C:\Program Files\ClashGuard\off.ps1` first, then roll back per `docs/emergency.md`.

## Do not

- Do not commit `profiles/`, `clash-verge.yaml`, `acceptance.log`, `cutover.log`, `watchdog.log`, or the backup directory.
- Do not print node passwords, UUIDs, REALITY public keys, residential credentials, or real IPs in logs/chat.
- Do not set the default Block without the preflight.
- Do not write the profile before the user confirms the node/residential details.
- Do not run the kill switch before the user has installed Service Mode.

## Troubleshooting

- Install failure: `C:\Program Files\ClashGuard\killswitch-install.log`
- Watchdog: `C:\Program Files\ClashGuard\watchdog.log`
- No network: `docs/emergency.md`; run `off.ps1` first, then `restore.ps1`
