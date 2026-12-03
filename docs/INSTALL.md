# 安装

[English](INSTALL.en.md) | 中文

## 前置

- Windows 11（Windows 10 22H2+ 也可）
- 管理员权限
- Clash Verge Rev 2.x（[下载](https://github.com/clash-verge-rev/clash-verge-rev/releases)）
- 住宅 SOCKS5（host / port / username / password）
- 先选连接方式：
  - **链式代理**（推荐）：本机 → 跳板节点 → 住宅。还需要跳板节点（Hysteria2 / VLESS+REALITY 等）。
  - **只用住宅**：本机 → 住宅。不要跳板；住宅服务商要支持直接连。SOCKS5 不加密，账号密码和访问的域名会明文经过本地网络，服务商能看到你的真实 IP。
  - **直连**（只走跳板，还没有住宅）：本机 → 跳板 → 网站。只要跳板节点，网站看到的是跳板的 IP；以后在 ClashGuard「管理节点」里加住宅。
- v2rayN 等别的代理软件先退出：它们的虚拟网卡和系统代理会抢走流量，开 TUN 后的检查过不去。

## 步骤

### 1. 安装 Clash Verge Rev

从 https://github.com/clash-verge-rev/clash-verge-rev/releases 下载安装，或：

```powershell
winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements
```

装好后打开一次，确认能进主界面。

### 2. 装服务模式

Settings → 虚拟网卡模式（那个齿轮/警告三角）→ 安装服务。

![TUN 模式需要系统服务：点“安装服务”](images/clash-verge-install-service.png)

装完确认：

```powershell
Get-Service clash_verge_service | Select Status
```

### 3. 放 profile

按连接方式选模板，复制成 Clash Verge 的本地 profile，替换所有 `<...>`：

- 链式代理：`config/guard.example.yaml`
- 只用住宅：`config/guard.direct.example.yaml`（没有跳板，下面 `<JUMP_...>` 那几项跳过）

- `<JUMP_NODE_1>` / `<JUMP_NODE_2>`：跳板节点名
- `<JUMP_1_HOST>` / `<JUMP_1_PORT>` / `<JUMP_1_PASSWORD>` / `<JUMP_1_SNI>`
- `<JUMP_2_HOST>` / `<JUMP_2_PORT>` / `<JUMP_2_UUID>` / `<JUMP_2_SNI>` / `<JUMP_2_REALITY_PUBLIC_KEY>` / `<JUMP_2_REALITY_SHORT_ID>`
- `<RESIDENTIAL_HOST>` / `<RESIDENTIAL_PORT>` / `<RESIDENTIAL_USERNAME>` / `<RESIDENTIAL_PASSWORD>`
- `<RESIDENTIAL_IP>`：住宅服务器地址。如果本机有程序直接连它（AdsPower 等），这条规则让它走 `Jump`（只用住宅模板里是 `DIRECT`），否则会被 `MATCH` 送回住宅自己。

关闭 Clash Verge，把填好的 YAML 装进去：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install_profile.ps1 -ProfilePath "$env:TEMP\guard.yaml"
```

脚本会备份 `profiles.yaml` 并把 `guard` 设为当前；也可以手动把文件放进 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles\` 再在界面里选中。加跳板/换住宅见 `docs/manual.md` 第 8 节。

### 4. 打开 TUN

打开 TUN，等 `Meta` 起来：

![设置 → 虚拟网卡模式（已开启）](images/clash-verge-tun-switch.png)

> 这张图是部署完成后的目标状态：TUN 开、开机自启开、IPv6 关、系统代理关；`deploy.ps1` 会校验这些项。

```powershell
Get-NetAdapter -Name Meta | Select Status
Get-NetTCPConnection -LocalPort 7897 -State Listen
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

注意：Clash Verge 的 `config.yaml`/`dns_config.yaml` 会覆盖 profile。如果 TUN 起来后 IPv6 没关、`strict-route` 没开，改这两个文件里的 `ipv6: false`、`tun.strict-route: true`、`tun.stack: mixed`、`tun.dns-mode: hijack`、`dns.ipv6: false`。`scripts/deploy.ps1` 会自动改并校验。

### 5. 一键部署

管理员 PowerShell：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1 -Mode chain   # 直连（只走跳板）用 -Mode jump，只用住宅用 -Mode direct
```

它会做 preflight → 备份 → 浏览器 WebRTC 设置（Chrome、Edge 策略，Firefox 的 user.js）→ 断网保护（WFP 过滤规则和两个自愈任务）→ 桌面「ClashGuard 恢复网络」快捷方式 → 验收。它也会先停 v2rayN/sing-box、清系统代理、禁用 `singbox_tun`，确保 Clash Verge 是唯一活动客户端。

### 6. 验收

`scripts/acceptance.ps1` 默认跑 1-8 和 12；`-Disruptive` 再跑 9-11；`-Mode chain|direct|jump` 让测试 2 核对连接方式。  
9-11 也可以用管理员权限单独运行 `scripts/disruptive.ps1`：切死节点、停服务、退出 Clash Verge 界面都由脚本自动完成，9、10 会短暂断网，每步测完自动恢复。部署了托盘程序的话，主界面的「验收」页可以直接运行这两组：界面上的普通验收 1-9 对应脚本的 1-8 和 12，破坏性验收 1-3 对应 9-11。详见 `docs/acceptance.md`。

### 7. 回滚

- 临时关：`C:\Program Files\ClashGuard\off.ps1`
- 彻底回 v2rayN：`C:\Program Files\ClashGuard\restore.ps1`
- 断网：`docs/emergency.md`

## 注意

- 断网保护会阻断普通程序的直连；ToDesk、Steam 等应用可能无法使用。可以在托盘程序的「直连程序」里单独放行它们（它们会使用真实 IP），或临时关闭保护。
- 服务模式下退 GUI 不会停核心/TUN；流量仍走代理，不是泄露。
- 不要把带凭据的 profile 提交到 git。
