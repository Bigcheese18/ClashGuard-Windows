# Critical audit findings (from 9 completed audits; historical record)

> **Status: historical.** These findings come from auditing the original machine (2026-11-29) and are kept for traceability. The repo scripts have since been changed: privileged scripts live in `C:\Program Files\ClashGuard` with an explicit ACL, `harden_paths.ps1` verifies the backup `restore.ps1` SHA256 before copying, restores set firewall profiles before removing guard rules, `NotConfigured` values are written back as their effective local value (on / inbound Block / outbound Allow), and the generated backup restore stands down both watchdog tasks. Read the Issue/Evidence text as the original state, not as the current code.

## 1. service/install directory ACL (local privilege escalation)

**Issue:** Clash Verge and v2rayN are installed under D:, whose root grants Authenticated Users Modify with inheritance. The service-mode binaries and v2rayN.exe are unsigned and writable by any local authenticated user. Installing service mode creates a SYSTEM service from a user-writable path, and restore.ps1 (elevated) executes the service uninstaller and v2rayN.exe from those paths. Any local user can replace a binary and obtain SYSTEM/admin code execution.

**Evidence:** icacls D:/ shows NT AUTHORITY Authenticated Users:(M) plus (OI)(CI)(IO)(M); icacls D:/Clash Verge/resources/clash-verge-service.exe and D:/Software/v2rayN/v2rayN-windows-64/v2rayN.exe both show (I)(M); Get-AuthenticodeSignature returns NotSigned for clash-verge.exe, verge-mihomo.exe, clash-verge-service.exe, the service install/uninstall helpers, and v2rayN.exe; restore.ps1 lines 31-35 run the uninstaller and line 67 runs v2rayN.exe.

**Fix:** Before installing service mode, remove Authenticated Users Modify from D:/Clash Verge and D:/Software/v2rayN (and ideally D:/), leaving Administrators/SYSTEM Full and Users RX. Prefer installing under C:/Program Files. Record SHA256 of the service/install/uninstall and v2rayN binaries and verify before execution; do not run unsigned binaries from user-writable paths. Update restore.ps1 to verify hashes/signatures before Start-Process.

## 2. kill switch script location / ProgramData ACL (local privilege escalation)

**Issue:** C:/ProgramData has an explicit Everyone write ACE and Users container-inherit create-file/create-dir rights, so any local user can pre-create C:/ProgramData/ClashGuard and own it. The emergency doc and planned ClashGuard scheduled task run off.ps1/scripts from that directory as admin/SYSTEM; a standard user can replace the script and get admin/SYSTEM code execution. The directory does not exist yet, so pre-creation is possible. restore.ps1 removes the task/rules but not this directory/script.

**Evidence:** icacls C:/ProgramData shows Everyone:(R,W), BUILTIN Users:(CI)(WD,AD,WEA,WA), and CREATOR OWNER:(OI)(CI)(IO)(F); Test-Path C:/ProgramData/ClashGuard is False; 断网急救.txt lines 15-16 and 26 reference C:/ProgramData/ClashGuard/off.ps1; no ClashGuard task or firewall group exists; restore.ps1 has no removal for C:/ProgramData/ClashGuard.

**Fix:** Do not place privileged scripts in ProgramData with inherited ACL. Create C:/Program Files/ClashGuard or create the directory with an explicit ACL (Administrators/SYSTEM Full, Users RX), verify owner/ACL before writing, and use that path in the task and emergency doc. Repair the ProgramData ACL after confirming no app depends on the Everyone write ACE. Sign/hash off.ps1 and verify before execution; have restore.ps1 delete the directory or at least the writable script.

## 3. restore.ps1 integrity / state.json trust (local privilege escalation, destructive)

**Issue:** restore.ps1 is meant to run elevated but reads v2rayDir and vergeCfg from state.json in a user-writable backup directory, then performs recursive deletion and Start-Process on paths derived from it. A non-elevated process can edit state.json to delete arbitrary directories or execute an arbitrary v2rayN.exe as admin. restore.ps1 itself is also in the user-writable backup directory and can be replaced before the user runs it elevated.

**Evidence:** restore.ps1 lines 9-11 read state.json; lines 38-45 Remove-Item -Recurse and Copy-Item using $v2rayDir/$vergeCfg; lines 62-67 Start-Process (Join-Path $v2rayDir 'v2rayN.exe'); backup dir ACL is user/SYSTEM/Administrators but the user is non-elevated; no #Requires -RunAsAdministrator and no path allowlist.

**Fix:** Generate restore.ps1 with literal canonical paths instead of state.json path inputs; validate each path against a fixed allowlist and abort on mismatch; store a hash/signature of state.json in an admin-only location or sign the script; place restore.ps1 in an admin-only directory; add #Requires -RunAsAdministrator; verify SHA256 of v2rayN.exe and the uninstaller before execution; never Start-Process a path from user-writable JSON.

## 4. v2rayN inbound exposure (open proxy)

**Issue:** v2rayN's SOCKS inbound listens on 0.0.0.0:10808 with AllowLANConn=true, UDP enabled, and no username/password; Windows Firewall is disabled on all profiles. Any LAN host (and possibly WAN if the router forwards 10808) can use it as an unauthenticated open proxy/UDP relay. The backup captured this state and restore.ps1 restores it; configPre.json had 127.0.0.1, so the open listen is a regression.

**Evidence:** guiNConfig.json Inbound: AllowLANConn=true, LocalPort=10808, UdpEnabled=true, User=null, Pass=null; binConfigs/config.json inbound listen=0.0.0.0, listen_port=10808; Get-NetTCPConnection shows 0.0.0.0:10808 owned by sing-box; Get-NetFirewallProfile shows Enabled=False for Domain/Private/Public; restore.ps1 lines 38-45 copy config.json/configPre.json back; configPre.json inbound listen=127.0.0.1.

**Fix:** Set AllowLANConn=false and bind 127.0.0.1 (or set a strong username/password if LAN access is truly required); disable UDP if not needed; enable Windows Firewall inbound block; after restore, force Inbound.AllowLANConn=false and verify 10808 is bound to 127.0.0.1, not 0.0.0.0.

## 5. Restore: destructive delete before verified copy

**Issue:** restore.ps1 deletes the live v2rayN guiConfigs/binConfigs and all Clash Verge config before checking that the backup sources exist or that the copy succeeded. $ErrorActionPreference='Continue' plus -ErrorAction SilentlyContinue means a missing or locked backup file silently leaves v2rayN with no guiNDB.db/nodes (or a partial Clash config), and the script continues to start v2rayN. This is permanent data loss.

**Evidence:** C:/Users/21238/clash-guard-backup/20261129-022526/restore.ps1:1 and :38-45 (Remove-Item guiConfigs/binConfigs and Get-ChildItem $vergeCfg | Remove-Item, then Copy-Item with no -ErrorAction Stop, no Test-Path, no hash check, no try/catch); C:/Users/21238/Desktop/01-项目/梯子问题/create_clash_guard_backup.ps1:15-16,19. The prior proven restore on this machine archived the current Clash appdata with Move-Item and copied with -ErrorAction Stop: C:/Users/21238/clash-guard-backup/20261126-211057/restore.ps1:141-156.

**Fix:** Preflight every required source (state.json, v2rayN/guiConfigs/guiNDB.db, guiNConfig.json, pac.txt, binConfigs/config.json, clash-verge/.../verge.yaml); abort before deleting anything if any is missing. Copy to staging dirs with -ErrorAction Stop, verify file counts and SHA256, then Move-Item the old dirs to .old, rename staging into place, and delete .old only after success. Wrap in try/catch with rollback; never use SilentlyContinue for delete/copy.

## 6. Restore: kill switch self-healing

**Issue:** Restore removes only one scheduled task ('ClashGuard') and one firewall group. The required kill switch must re-add itself when cleared (requirements line 10); the prior implementation used a second repair task and a watchdog that re-registers the main task and re-applies Enabled=True/outbound Block every 1-5 minutes. Those mechanisms survive this restore and can re-block the network minutes after it reports success. It also calls Unregister-ScheduledTask without Stop-ScheduledTask, which fails while the task is running.

**Evidence:** restore.ps1:19-20; C:/Users/21238/Desktop/01-项目/梯子问题/clash_guard_requirements.md:10,49. Prior implementation: guard-lib.ps1:2-5 defines local.clash-guard, local.clash-guard-backup, local.clash-guard-test; guard-lib.ps1:305-320 registers the main and backup tasks with 1/5-minute repetition; guard/guard.ps1:32-38 re-registers tasks if missing; guard/repair-task.ps1:8-15 re-registers and starts the main task. All under C:/Users/21238/clash-guard-backup/20261126-211057/.

**Fix:** Use shared constants for every guard task name/prefix. For each: Stop-ScheduledTask, poll until State != Running, Unregister-ScheduledTask -ErrorAction Stop, verify absent, fallback schtasks /End + /Delete /F. Remove rules by group AND name/display-name regex (not one literal). Delete the guard helper dir after removal. Wait longer than the repair interval (e.g. 2 x 5 min) and verify no guard task/rule reappears; fail loudly if it does.

## 7. Restore: firewall profile restore

**Issue:** The firewall restore passes DefaultInboundAction=0 (NotConfigured) for local profiles in the same Set-NetFirewallProfile call as -Enabled. Microsoft documents NotConfigured as valid only when configuring a GPO; on a local computer this can fail the whole call. Because it is combined with -Enabled and all errors are SilentlyContinue, the profiles can remain Enabled=True with DefaultOutboundAction=Block from the kill switch, leaving the user offline. The state value itself is correct (Action enum NotConfigured=0, Allow=2, Block=4), but it is not a settable local value.

**Evidence:** C:/Users/21238/clash-guard-backup/20261129-022526/state.json:10-29 (Enabled 0, DefaultInboundAction 0, DefaultOutboundAction 2); restore.ps1:21-25. C:/Windows/System32/WindowsPowerShell/v1.0/Modules/NetSecurity/NetFirewallProfile.cmdletDefinition.cdxml:150-160 (Action NotConfigured=0/Allow=2/Block=4). Microsoft Learn Set-NetFirewallProfile -DefaultInboundAction: 'NotConfigured: Valid only when configuring a Group Policy Object (GPO).' The prior proven restore set only Enabled False + DefaultOutboundAction Allow, with a fallback, and never set inbound: 20261126-211057/restore.ps1:136-139 and guard/guard-lib.ps1:91-107 (try setting the captured value, catch, fall back to Allow).

**Fix:** Split per-profile calls: first Set-NetFirewallProfile -Name $p.Name -Enabled ([bool]$p.Enabled) -ErrorAction Stop; then set DefaultOutboundAction only when the value is 2 or 4; when DefaultInboundAction is 0, either skip it with a log entry or map it to Block (the Windows local default). Then verify with Get-NetFirewallProfile that Enabled=False and DefaultOutboundAction=Allow; fail loudly on mismatch. Never use SilentlyContinue for this step. Emergency fallback: netsh advfirewall set allprofiles state off.

## 8. IPv6 关闭（DNS/TUN）

**Issue:** guard.yaml 的 ipv6:false 和 dns.ipv6:false 在 Clash Verge 下会被 base config.yaml 的 ipv6:true 覆盖；TUN 开启时 use_tun 还会把 dns.ipv6 改为 true 并加 fake-ip-range6。结果是 AAAA 正常返回、TUN 拿到 IPv6 地址和默认路由，违反「不返回 IPv6」，11 项验收第 1 项会失败。

**Evidence:** guard.yaml:5,97；<USER_HOME>\AppData\Roaming\io.github.clash-verge-rev.clash-verge-rev\config.yaml:8 为 ipv6:true。Clash Verge v2.5.10 src-tauri/src/config/clash.rs:78 模板写 ipv6:true；src-tauri/src/enhance/mod.rs:588 merge_default_config 用 app base 覆盖 profile，:308/:326 CONTROL_PLANE_KEYS 含 ipv6，:457 enforce_control_plane 在 Merge/Script 后再次恢复；src-tauri/src/enhance/tun.rs:23-33 use_tun 用顶层 ipv6 写 dns.ipv6，:43-44 加 fake-ip-range6=2001:2::0/64。Mihomo v1.19.33 config/config.go:1680 parseIPV6 在 IPv6=true 时保留 Inet6Address（默认 fdfe:dcba:9876::1/126，:552），RawConfig 默认 IPv6=true（:489）。

**Fix:** 停掉 Clash Verge 后，把 %APPDATA%\io.github.clash-verge-rev.clash-verge-rev\config.yaml 的 ipv6 改为 false（等价于设置→Clash→IPv6 关闭）；保持 enable_dns_settings:false；同时把 dns_config.yaml:5 的 ipv6 改为 false，防止误开 DNS 覆写。启动后检查生成的 clash-verge.yaml 应为 ipv6:false、dns.ipv6:false、无 fake-ip-range6、无 inet6-address；用 Resolve-DnsName -Type AAAA 验证空解析。不要依赖 guard.yaml 的 ipv6 值。

## 9. Config generation (IPv6 / strict-route)

**Issue:** guard.yaml's ipv6:false and tun.strict-route:true are silently discarded by Clash Verge: config.yaml is merged over the profile and its values are re-enforced, so the effective config is ipv6:true and tun.strict-route:false. That fails acceptance items 1 and 3 and leaves DNS-leak protection incomplete.

**Evidence:** drafts/guard.yaml:5 ipv6:false, :134 strict-route:true; C:/Users/21238/AppData/Roaming/io.github.clash-verge-rev.clash-verge-rev/config.yaml:8 ipv6:true, :16 strict-route:false; generated clash-verge.yaml:5 ipv6:true, :21 strict-route:false. Source src-tauri/src/enhance/mod.rs merge_default_config() merges clash_config over the profile; CONTROL_PLANE_KEYS includes ipv6 and constants::tun::GUI_KEYS includes strict-route (v2.5.10).

**Fix:** Edit config.yaml (not only guard.yaml): set ipv6:false; tun.strict-route:true; tun.dns-mode:hijack; leave tun.enable:false so enable_tun_mode controls it. Restart the core and verify generated clash-verge.yaml has ipv6:false, tun.strict-route:true and dns.ipv6:false. UI equivalents: Settings -> Clash -> IPv6 off; Settings -> TUN -> Strict Route on.

## 10. Service mode install

**Issue:** A bare clash-verge-service-install.exe installs the service but cannot stage the core from D:/Clash Verge because that directory is writable by Authenticated Users; the service ends up with no approved verge-mihomo.exe and TUN cannot start.

**Evidence:** Get-Acl 'D:/Clash Verge' shows NT AUTHORITY/Authenticated Users: Modify (inherited). Installer source v2.7.7 src/bin/install_service.rs install_bundled_cores() calls require_trusted_core_source(); src/core/trusted_core_location.rs rejects writable sources and says pass --sha256 <digest>. Prior working install used --prepare-install --prompt ... --core verge-mihomo.exe 'D:/Clash Verge/verge-mihomo.exe' (C:/ProgramData/clash-guard/apply-clash.ps1:105).

**Fix:** Run the staged installer as admin: & 'D:/Clash Verge/resources/clash-verge-service-install.exe' --prepare-install --prompt 'Install Clash Verge service' --core verge-mihomo.exe 'D:/Clash Verge/verge-mihomo.exe' (repeat --core for alpha). Alternative: --install-service --install-core '<path>' --sha256 (Get-FileHash -Algorithm SHA256 '<path>'). Then verify Get-Service clash_verge_service Running/Automatic and C:/ProgramData/clash-verge-service/cores/verge-mihomo.exe. Tighten the D:/Clash Verge ACL if possible.

## 11. Effective runtime config: IPv6 and strict-route (req 3; acceptance 1)

**Issue:** guard.yaml sets ipv6:false, dns.ipv6:false and tun.strict-route:true, but Clash Verge 2.5.10 overlays its own Clash config (config.yaml) on top of the profile. The live config.yaml has ipv6:true (line 8), tun.stack:mips (14) and tun.strict-route:false (16). merge_default_config inserts every app Clash-config key over the profile and merges tun key-by-key; use_tun then sets dns.ipv6 from the top-level ipv6. The effective runtime will therefore have IPv6 on and strict-route off. This fails acceptance #1 ('DNS IPv6 off') and requirement 3, and on Windows Mihomo's DNS hijack needs strict-route to stop LAN-router DNS leaks.

**Evidence:** <USER_HOME>\AppData\Roaming\io.github.clash-verge-rev.clash-verge-rev\config.yaml:8,14,16; drafts/guard.yaml:5,97,134; Clash Verge v2.5.10 src-tauri/src/enhance/mod.rs (merge_default_config) and src-tauri/src/enhance/tun.rs; Mihomo TUN docs state dns-mode:hijack needs strict-route on Windows.

**Fix:** Before starting TUN, edit the app Clash config while Clash Verge is stopped: set ipv6:false, tun.strict-route:true, and tun.stack:mixed (or keep mips and update the plan). This is the 'IPv6' switch the requirements warn about; verge.patch.yaml cannot set it because it only patches verge.yaml. After start, verify the effective clash-verge.yaml contains ipv6:false, dns.ipv6:false and tun.strict-route:true; add this edit to the cutover script and to the restore baseline.

## 12. Kill switch implementation (req 4, 12, 13; acceptance 7, 8)

**Issue:** No kill-switch implementation exists: there is no install.ps1/off.ps1, no ClashGuard firewall rule group, no ClashGuard scheduled task, and no C:\ProgramData\ClashGuard directory. The context only describes the design. Acceptance #7 (install script 0 errors) and #8 (rules attached, boot service running) cannot be executed, and requirements 4/12/13 are untraceable. The emergency file points at a non-existent off.ps1.

**Evidence:** Test-Path C:\ProgramData\ClashGuard\off.ps1 = False; Get-NetFirewallRule -Group ClashGuard = none; Get-ScheduledTask -TaskName ClashGuard = none; <USER_HOME>\Desktop\断网急救.txt:16; clash_guard_context.md item 4; requirements lines 45-50.

**Fix:** Write and test install.ps1/off.ps1 and a ClashGuard task. install.ps1 (elevated) must: enable Domain/Private/Public profiles and set DefaultOutboundAction=Block; add allow rules for verge-mihomo.exe (and clash-verge-service.exe), the TUN interface, loopback, RFC1918/100.64/10 LAN, DHCP and LAN DNS; not block the core; register a SYSTEM/Highest task at startup with repetition; write C:\ProgramData\ClashGuard\install.log; be idempotent; and only run after TUN is verified up (req 12). off.ps1 must remove task/rules and restore original profile settings in one command. Add #Requires -RunAsAdministrator and exit codes. Acceptance: with TUN down install must abort; with TUN up it must exit 0 and leave normal curl blocked when TUN is later removed.

## 13. cutover/config-merge (TUN/DNS/IPv6)

**Issue:** guard.yaml 的 ipv6=false、tun.stack=mixed、tun.strict-route=true 会被 Clash Verge 全局 config.yaml 覆盖，最终运行配置实际是 ipv6=true、stack=mips、strict-route=false；IPv6 没关，Windows 上 DNS hijack/防泄漏依赖的 strict-route 也没开。

**Evidence:** <USER_HOME>\AppData\Roaming\io.github.clash-verge-rev.clash-verge-rev\config.yaml:8 ipv6: true、:14 stack: mips、:16 strict-route: false；drafts\guard.yaml:5 ipv6: false、:132 stack: mixed、:134 strict-route: true。Clash Verge 2.5.10 的 src-tauri/src/enhance/mod.rs 先用 merge_default_config 把 config.yaml 合并到 profile 之上，再 capture/enforce GUI_KEYS；src-tauri/src/constants.rs 的 GUI_KEYS 含 stack/strict-route，CONTROL_PLANE_KEYS 含 ipv6，最后 authoritative.enforce 覆盖 Merge/Script。Mihomo TUN 文档（https://wiki.metacubex.one/en/config/inbound/tun/）明确 Windows 上 strict-route 会加防火墙规则阻止 DNS 泄漏，且 DNS hijack 模式需要 strict-route。

**Fix:** 在 Clash Verge 关闭时修改 ...\config.yaml：ipv6: false、tun.strict-route: true、tun.stack: mixed（或明确接受 mips）；同时把 dns_config.yaml 的 ipv6 改为 false。不要只改 guard.yaml。改完用 verge-mihomo -t -d <该配置目录> -f <guard.yaml> 验证，并检查 Clash Verge 生成的运行配置中这三个键。

## 14. cutover/service-install & TUN activation

**Issue:** 计划顺序是“启动 Clash Verge -> 安装/确保服务 -> 开 TUN”，但 2.5.10 服务安装必须在 app/core 未以 sidecar 占用执行权时完成；否则服务会拒绝 core 执行，app 回退 sidecar 并剥离 TUN，7897 仍会监听，形成“端口通但 TUN 没起来”的假成功。

**Evidence:** <CLASH_VERGE_DIR>\resources\clash-verge-service-install.exe 字符串含 --prepare-install/--install-service/--install-core/--sha256/--ensure-service/--core/--prompt，并含 another Service or Sidecar owns core execution。服务 IPC v2.7.7 的 src/management.rs 显示先 --prepare-install 暂存 core，再提权执行 --install-service --install-core ... --sha256 ... --ensure-service；单独的 --ensure-service 不是安装命令。app 的 src/hooks/use-service-installer.ts 安装成功后调用 restartCore()。src-tauri/src/core/manager/state.rs 的 sidecar_config_without_tun 证明 sidecar 会去掉 TUN。本机 logs\sidecar\sidecar_latest.log 显示 sidecar 只监听 127.0.0.1:7897，没有 TUN。

**Fix:** 把服务安装提前到 cutover 之前（v2rayN 还在时）：用 Clash Verge UI 的 Service Mode -> Install，或完整执行 staged installer 流程；确认 Get-Service clash_verge_service 为 Running、IPC ready。然后以普通用户启动 Clash Verge。启动后必须验证 TUN 适配器 Up、0.0.0.0/0 指向该适配器、curl --noproxy '*' 成功；不能只看 7897 或 claude.ai 经系统代理成功。

## 15. cutover/TUN adapters (two TUNs)

**Issue:** 当前 singbox_tun 是活动默认路由（0.0.0.0/0、ifIndex 18、metric 0），系统里还已有一个幽灵 Meta Tunnel wintun 设备；停 v2rayN 若强杀，singbox_tun/路由可能残留，Mihomo 再起 TUN 就会出现两个默认路由/接口，auto-detect-interface 可能选错甚至回环。

**Evidence:** Get-NetAdapter 显示 singbox_tun Up ifIndex 18；Get-NetRoute 显示 0.0.0.0/0 ifIndex 18 NextHop 172.18.0.2 RouteMetric 0，WLAN ifIndex 14 metric 35；Get-PnpDevice -Class Net 显示 Meta Tunnel SWD\WINTUN\{...} Status Unknown、Problem CM_PROB_PHANTOM (Code 45)；state.json:41-45 记录 singbox_tun Up。

**Fix:** 停 v2rayN 时先 graceful close，等 sing-box/TUN 退出；需要时再 Stop-Process -Force，并轮询 singbox_tun 消失。若适配器/路由仍在，Disable-NetAdapter -Name singbox_tun -Confirm:$false 或 pnputil /remove-device <instance-id>。确认 Get-NetRoute 0.0.0.0/0 只剩 WLAN 后才启动 Clash。建议在 guard.yaml/config.yaml 固定 tun.device（如 Meta Tunnel），cutover/restore 都按这个名字清理。

## 16. cutover/system-proxy dead port

**Issue:** 当前系统代理是 127.0.0.1:10808（v2rayN mixed 入站）；计划先停 v2rayN 再处理系统代理，会让 Chrome/Edge 等 WinINET 程序在 Clash 启动前连死端口。draft 又把 enable_system_proxy 设为 false，Clash Verge 只会在 app/core 启动后清代理；手工设 7897 也会在 core 重启时被清掉。

**Evidence:** HKCU Internet Settings: ProxyEnable=1、ProxyServer=127.0.0.1:10808；state.json:5-9 记录同一值；v2rayN binConfigs/config.json 的 inbound 是 mixed 0.0.0.0:10808。Clash Verge 2.5.10 的 src-tauri/src/core/sysopt.rs 中 update_sysproxy 在 core start/restart 时执行，enable_system_proxy=false 会同时关闭 global/PAC；drafts\verge.patch.yaml:2 设 false。

**Fix:** 在停 v2rayN 之前显式把 HKCU ProxyEnable 设为 0，并 netsh winhttp reset proxy；TUN 起来后要么保持系统代理关闭（推荐，靠 TUN），要么把 verge.yaml 的 enable_system_proxy 设为 true 让 Clash Verge 自己写 7897。不要手工设 7897 同时保留 enable_system_proxy=false。

## 17. rollback/restore safety

**Issue:** restore.ps1 用 $ErrorActionPreference='Continue' 且大量 -ErrorAction SilentlyContinue，没有管理员检查、没有步骤成败检查、没有退出码；如果 v2rayN 最终没起来，ProxyEnable 仍为 1 指向 10808 死端口，用户会既没有 Clash 也没有 v2rayN，直接断网。

**Evidence:** restore.ps1:1 Continue；:14-16 Stop-Process；:62-86 启动 v2rayN 并只记录 port10808/claude_http，不检查失败；全文无 IsInRole/Administrator、无 exit、无最终系统代理/防火墙/TUN 校验。

**Fix:** 开头加管理员检查并 self-elevate/abort；每步记录 $LASTEXITCODE/异常；v2rayN 启动失败时清 ProxyEnable、清 WinHTTP、打印 断网急救.txt 路径；最后验证 10808 由 v2rayN/sing-box 监听、系统代理=10808、singbox_tun Up、防火墙 profile 已恢复、ClashGuard 任务/规则不存在；失败 exit 1。

