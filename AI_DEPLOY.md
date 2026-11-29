# 一句话部署（给 AI 用）

[English](AI_DEPLOY.en.md) | 中文

把下面这句话发给任意能执行 PowerShell 的 AI（Claude Code / Codex / Cursor 等）：

> 请克隆 https://github.com/Bigcheese18/ClashGuard-Windows，按 AI_DEPLOY.md 帮我在 Windows 11 上部署 ClashGuard。Clash Verge 从这里装：https://github.com/clash-verge-rev/clash-verge-rev/releases 。我的跳板节点是 `<...>`，住宅 SOCKS5 是 `<...>`；装完跑 scripts/acceptance.ps1（1-8）和 scripts/disruptive.ps1（9-11），把 11 项结果给我。

AI 会按下面的清单执行；你只需要提供节点/住宅信息，并在 Clash Verge 里点一次“虚拟网卡模式”和打开 TUN。没装 Clash Verge 也没关系，AI 会从 Releases 下载安装包（安装向导/UAC 需要你点）。

## AI 必须按这个顺序做

1. 读 `README.md`、`docs/INSTALL.md`、`AI_DEPLOY.md`、`docs/architecture.md`。
2. 检查环境并确认信息：Windows 11、管理员权限；跳板节点（host/port/密码或 UUID/REALITY）、住宅 SOCKS5（host/port/user/pass）。
3. 如果没装 Clash Verge Rev，先装：
   - 发布页：https://github.com/clash-verge-rev/clash-verge-rev/releases
   - 用 GitHub API 取最新版 x64 安装包并下载运行：https://api.github.com/repos/clash-verge-rev/clash-verge-rev/releases/latest
   - 安装向导/UAC 需要用户点；装完打开一次，让它生成配置目录，然后完全退出（托盘右键退出）。
   - 有 winget 也可以：`winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements`
4. 生成并安装 profile：把 `config/guard.example.yaml` 复制到 `%TEMP%\guard.yaml`，替换所有 `<...>`（节点、住宅、`<RESIDENTIAL_IP>`）。
   - 如果住宅服务器是域名，把那条 `IP-CIDR,<RESIDENTIAL_IP>/32` 换成 `DOMAIN-SUFFIX,<住宅域名>`。
   - **不要把带凭据的 profile 提交、上传、打印或写进日志。**
   - 关闭 Clash Verge 后运行：

     ```powershell
     powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install_profile.ps1 -ProfilePath "$env:TEMP\guard.yaml"
     ```

     它会备份现有 `profiles.yaml`，把 profile 装成 `guard` 并设为当前；同时把 `verge.yaml` 的 TUN、开机自启打开，DNS 覆写关闭。占位符没替换完或 Clash Verge 还开着时会拒绝执行。
5. 让用户在 Clash Verge 里：Settings → 虚拟网卡模式（装服务）→ 打开 TUN。

   ![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

   ![设置 → 虚拟网卡模式（已开启）](docs/images/clash-verge-tun-switch.png)
6. 以管理员运行 `scripts/deploy.ps1`。它会做：
   - cutover：停 v2rayN/sing-box、清系统代理、禁用 `singbox_tun`
   - 修 `config.yaml`/`dns_config.yaml`（`ipv6:false`、`strict-route:true`、`stack:mixed`、`dns-mode:hijack`）并启动 Clash Verge
   - preflight：TUN `Meta` Up、`clash_verge_service` Running、7897 监听、`curl --noproxy '*'` 204
   - 备份：v2rayN/Clash 配置 + firewall profile + 已有出站 Allow 名单 + 服务状态
   - 杀开关：加 allow → 备份/禁用已有 Allow → 停 SharedAccess/SSDP/UPnP → 默认 Block → 双通道 204
   - 验收：`scripts/acceptance.ps1`（1-8；9-11 需要用户配合）
7. 把 11 项结果给用户；9-11 可以自动跑（管理员）：`powershell -File .\scripts\disruptive.ps1`（9/10 会短暂断网，脚本自动恢复）。手动配合方式见 `docs/acceptance.md`。测试 11 在服务模式下退 GUI 时核心/TUN 仍在、流量仍代理（204）就是 PASS；不要把它当泄露。
8. 失败时：先跑 `C:\Program Files\ClashGuard\off.ps1`；再按 `docs/emergency.md` 回滚。

## 禁止

- 不要把 `profiles/`、`clash-verge.yaml`、`acceptance.log`、`cutover.log`、`watchdog.log`、备份目录提交到 git。
- 不要在日志/聊天里打印节点密码、UUID、REALITY 公钥、住宅账号密码、真实 IP。
- 不要跳过 preflight 直接设默认 Block。
- 不要在用户没确认节点/住宅信息前写 profile。
- 不要在用户没点“虚拟网卡模式”前跑 kill switch。

## 失败排查

- 安装失败：`C:\Program Files\ClashGuard\killswitch-install.log`
- watchdog：`C:\Program Files\ClashGuard\watchdog.log`
- 断网：`docs/emergency.md`；先 `off.ps1`，再 `restore.ps1`
