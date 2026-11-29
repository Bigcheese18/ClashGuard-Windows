# 一句话部署（给 AI 用）

[English](AI_DEPLOY.en.md) | 中文

把下面这句话发给任意能执行 PowerShell 的 AI（Claude Code / Codex / Cursor 等）：

> 请克隆 https://github.com/Bigcheese18/ClashGuard-Windows，按 AI_DEPLOY.md 帮我在 Windows 11 上部署 ClashGuard。我的跳板节点是 `<...>`，住宅 SOCKS5 是 `<...>`；装完跑 scripts/acceptance.ps1 并给我 11 项结果。

AI 会按下面的清单执行；你只需要提供节点/住宅信息，并在 Clash Verge 里点一次“虚拟网卡模式”和打开 TUN。

## AI 必须按这个顺序做

1. 读 `README.md`、`docs/INSTALL.md`、`AI_DEPLOY.md`、`docs/architecture.md`。
2. 向用户确认：Windows 11、管理员权限、已装 Clash Verge Rev、跳板节点（host/port/密码或 UUID/REALITY）、住宅 SOCKS5（host/port/user/pass）。
3. 把 `config/guard.example.yaml` 复制成 Clash Verge 的本地 profile，替换所有 `<...>`。
   - **不要把带凭据的 profile 提交、上传、打印或写进日志。**
4. 让用户在 Clash Verge 里：Settings → 虚拟网卡模式（装服务）→ 打开 TUN。

   ![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

   ![设置 → 虚拟网卡模式（已开启）](docs/images/clash-verge-tun-switch.png)
5. 以管理员运行 `scripts/deploy.ps1`。它会做：
   - cutover：停 v2rayN/sing-box、清系统代理、禁用 `singbox_tun`
   - 修 `config.yaml`/`dns_config.yaml`（`ipv6:false`、`strict-route:true`、`stack:mixed`、`dns-mode:hijack`）并启动 Clash Verge
   - preflight：TUN `Meta` Up、`clash_verge_service` Running、7897 监听、`curl --noproxy '*'` 204
   - 备份：v2rayN/Clash 配置 + firewall profile + 已有出站 Allow 名单 + 服务状态
   - 杀开关：加 allow → 备份/禁用已有 Allow → 停 SharedAccess/SSDP/UPnP → 默认 Block → 双通道 204
   - 验收：`scripts/acceptance.ps1`（1-8；9-11 需要用户配合）
6. 把 11 项结果给用户；9-11 的配合方式见 `docs/acceptance.md`。测试 11 在服务模式下退 GUI 时核心/TUN 仍在、流量仍代理（204）就是 PASS；不要把它当泄露。
7. 失败时：先跑 `C:\Program Files\ClashGuard\off.ps1`；再按 `docs/emergency.md` 回滚。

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
