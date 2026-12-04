# ClashGuard

[English](README.en.md) | 中文

[![Release](https://img.shields.io/github/v/release/liuyun-c/ClashGuard-Windows)](https://github.com/liuyun-c/ClashGuard-Windows/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

ClashGuard 是 Windows 上配合 [Clash Verge Rev](https://github.com/clash-verge-rev/clash-verge-rev)（Mihomo 内核）使用的防泄漏工具：国内网站直连，海外流量统一从住宅 IP 出口；代理一旦失效，整台电脑立即断网，任何程序都不会改用真实 IP 上网。

它由一个托盘程序和一组 PowerShell 脚本组成，负责部署、断网保护、泄漏监测和日常维护。部署全程在图形界面中完成，不需要编辑配置文件或输入命令。

<p align="center">
  <img src="docs/images/ui-main.png" alt="ClashGuard 主界面" width="760">
</p>

> ClashGuard 不是 Clash Verge 官方项目，不提供任何节点、订阅或住宅代理。

---

## 目录

- [主要功能](#主要功能)
- [工作原理](#工作原理)
- [系统要求](#系统要求)
- [连接方式](#连接方式)
- [安装与部署](#安装与部署)
- [日常使用](#日常使用)
- [检测项目与隐私](#检测项目与隐私)
- [验收](#验收)
- [应急与回滚](#应急与回滚)
- [部署后系统中的变更](#部署后系统中的变更)
- [从源码构建](#从源码构建)
- [文档](#文档)
- [已知限制](#已知限制)
- [免责声明](#免责声明)

## 主要功能

**断网保护**

- 基于 Windows 筛选平台（WFP）。过滤规则位于 ClashGuard 自己的最高权重子层，先于 Windows 防火墙判定：其他程序的防火墙放行规则绕不过它，关闭 Windows 防火墙也不影响它。
- 只放行虚拟网卡（TUN）、代理内核、本机回环、局域网和 DHCP，其余出站一律拦截，包括 TUN 以外的 DNS 查询。
- 规则持久保存，并带有开机副本：从系统启动的第一刻起就生效，不存在开机后的空窗期。
- 两个以 SYSTEM 身份运行的计划任务每分钟核对一次，规则缺失时自动补回。
- 可以把 ToDesk、Steam 等需要直接联网的程序设为「直连程序」：按程序路径放行，它们绕过代理、使用真实 IP，其余程序仍受保护。
- 开关是原子操作；不修改 Windows 防火墙的任何设置。
- 可以暂停保护 5 分钟到 2 小时：到时间后由 SYSTEM 计划任务自动恢复，即使托盘程序已退出或电脑重启过也会恢复；需要提前结束时点「立即恢复」。

**防泄漏**

- DNS：系统 DNS 由 Clash 接管（fake-ip），域名交给代理在出口一侧解析；托盘程序每 30 分钟做一次端到端的 DNS 泄漏测试。
- WebRTC / QUIC：去海外的 UDP 一律拒绝（浏览器会自动改用 TCP）；Chrome、Edge 设置只经代理发送 UDP 的策略，Firefox 设置 WebRTC 只经中继服务器；托盘程序每 5 分钟用 STUN 服务器实测一次，概览页逐个显示各浏览器的设置。
- IPv6：Clash 关闭 IPv6，断网保护同时拦截 IPv6 出站。

**出口监测**

- 实时显示海外网站、Claude、国内网站各自看到的 IP，并以线路图展示「本机 → 虚拟网卡 → 代理出口 → 海外网站」的连通状态。
- 汇总 IPSuper 安全分、IPPure 纯净度、ip.net.coffee 的 Claude 信任评分，并判断出口是住宅还是机房、原生还是广播 IP。
- 海外出口 IP 发生变化时弹出提醒；「记录」页保存最近 30 天，可逐日查看保护、断网和泄漏的时间段，以及当天发生过的事件。

**节点管理**

- 粘贴分享链接添加跳板节点（Hysteria2、VLESS + REALITY、Trojan、Shadowsocks、VMess），粘贴 `host:port:用户名:密码` 更换住宅出口。
- 支持多个住宅出口、跳板与住宅测速、在三种连接方式之间切换。保存前用 Mihomo 内核校验，无需关闭断网保护。

**验收与维护**

- 自动验收分两组：普通验收 1-9 不断网，约 1 分钟；破坏性验收 1-3 主动模拟故障，验证出口失效、服务停止时不会泄漏。
- Clash Verge 自动更新后，托盘程序等它运行稳定，在后台运行一次普通验收 1-9 并通知结果（更新有时会关闭虚拟网卡或服务模式）。可在设置中关闭。
- 一键关闭与开启保护、恢复到部署前、桌面「恢复网络」快捷方式、导出脱敏的诊断包、在线检查和安装更新（安装前核对发布者签名，未签名或签名不符的版本不会安装）。
- 界面支持中文和英文，默认跟随 Windows 的显示语言，可在「设置 → 语言」中切换。
- 程序文件夹只允许管理员、系统和当前用户修改：ClashGuard 会以管理员身份运行其中的脚本，其他账户能改动它就能借机提权。部署和开启保护时自动收紧，设置中也可以手动收紧。

## 工作原理

```
浏览器 / 终端 / 任意程序
        │  所有流量进入虚拟网卡 Meta（TUN）
        ▼
   Mihomo 规则分流 ──国内──► 直连（本地宽带 IP）
        │
        └──海外──► 跳板节点 ──► 住宅 SOCKS5 ──► 目标网站
                                        （网站看到的是住宅 IP）

   WFP 断网保护：只放行 TUN、代理内核、本机回环、局域网和 DHCP，其余一律拦截
   → 代理或 TUN 失效时，普通程序直接断网，而不是回落到真实 IP
```

单靠 TUN 只能把默认路由指向虚拟网卡，无法处理「出不去」的情况。ClashGuard 针对以下几类泄漏分别处理：

| 泄漏途径 | 发生的情况 | ClashGuard 的处理 |
|---|---|---|
| 代理或 TUN 失效 | Windows 回落到物理网卡的默认路由，程序用真实 IP 联网 | 断网保护拦截 TUN 以外的全部出站 |
| 防火墙放行规则 | 远程控制、商店应用等自带的「允许」规则优先于「默认阻止」 | 过滤规则位于最高权重的独立子层，先于 Windows 防火墙判定 |
| DNS | 查询直接发给运营商的 DNS，暴露访问的网站 | TUN 接管 DNS（fake-ip）；TUN 以外的 53、853 端口被拦截；定期端到端测试 |
| WebRTC、QUIC（UDP） | 住宅 SOCKS5 只支持 TCP，Mihomo 会把它无法代理的 UDP 改走直连 | 配置中去海外的 UDP 一律拒绝；Chrome、Edge 策略只允许经代理的 UDP，Firefox 只经中继；定期 STUN 实测 |
| IPv6 | TUN 只接管 IPv4 | 关闭 Clash 的 IPv6，断网保护同时拦截 IPv6 |

完整的设计说明见 [`docs/architecture.md`](docs/architecture.md)。

## 系统要求

| 项目 | 要求 |
|---|---|
| 操作系统 | Windows 11，或 Windows 10 22H2 及以上（所需的 .NET Framework 4.8 和 WebView2 运行库为系统自带） |
| 权限 | 管理员账号：部署、开启或关闭断网保护时会请求管理员确认（UAC） |
| 代理客户端 | Clash Verge Rev 2.x，服务模式。未安装时，部署向导可以通过 winget 安装 |
| 节点 | 跳板节点的分享链接，和/或住宅 SOCKS5（`host:port:用户名:密码`，只使用 TCP），视连接方式而定 |

部署前请退出 v2rayN 等其他代理软件，它们的虚拟网卡和系统代理会与 Clash Verge 冲突。

## 连接方式

| 方式 | 链路 | 需要 | 网站看到的 IP |
|---|---|---|---|
| 链式代理（推荐） | 本机 → 跳板节点 → 住宅 SOCKS5 → 网站 | 跳板节点和住宅 SOCKS5 | 住宅 IP |
| 直连 | 本机 → 跳板节点 → 网站 | 跳板节点 | 跳板的 IP（一般为机房 IP） |
| 只用住宅 | 本机 → 住宅 SOCKS5 → 网站 | 住宅 SOCKS5，且服务商允许从你的网络直接连接 | 住宅 IP |

三种方式的断网保护、DNS 和分流规则完全相同，区别只在海外流量的出口。只用住宅的配置最简单，但 SOCKS5 本身不加密，账号、密码和访问的域名会以明文经过本地网络，住宅服务商也能看到你的真实 IP，跨境连接更容易被干扰；不确定时请选择链式代理。暂时没有住宅代理时，可以先用直连完成部署，之后在「管理节点」中添加住宅，即可切换为链式代理，无需重新部署。

<p align="center">
  <img src="docs/images/ui-nodes.png" alt="管理节点" width="440">
</p>

## 安装与部署

1. 从 [Releases](https://github.com/liuyun-c/ClashGuard-Windows/releases/latest) 下载 `ClashGuard-v*.zip`，解压到 `D:\ClashGuard` 这类固定位置，单独一个文件夹，名字以 ClashGuard 开头。请勿放在桌面：部分安全软件会限制桌面上的程序及其启动的脚本。部署时会收紧这个文件夹的权限，只允许管理员、系统和你的账户修改。
2. 双击 `ClashGuard.exe`。程序没有代码签名，如出现 SmartScreen 提示，选择「更多信息 → 仍要运行」。
3. 首次运行会打开部署向导，按页面提示完成以下步骤，全程约 10 分钟：

   | 步骤 | 内容 |
   |---|---|
   | 欢迎 | 检查系统、管理员权限、Clash Verge 和其他代理软件 |
   | 连接方式 | 选择链式代理、直连或只用住宅 |
   | 节点信息 | 粘贴跳板分享链接和住宅 SOCKS5 |
   | 写入配置 | 生成分流配置，用 Mihomo 内核校验后写入 Clash Verge |
   | 服务和 TUN | 在 Clash Verge 中安装服务、打开虚拟网卡模式，向导自动检测是否就绪 |
   | 开启保护 | 备份当前设置，设置浏览器 WebRTC，安装断网保护和自愈任务，运行普通验收 1-9 |
   | 完成 | 可选运行破坏性验收 1-3 |

   中途关闭向导，下次启动时会从中断的步骤继续。

<p align="center">
  <img src="docs/images/ui-wizard.png" alt="部署向导" width="440">
</p>

如需在不使用托盘程序的情况下手动部署，请参阅 [`docs/INSTALL.md`](docs/INSTALL.md)。

## 日常使用

ClashGuard 常驻系统托盘，盾牌图标的颜色表示当前状态：

| 图标 | 含义 |
|---|---|
| 绿色 √ | 保护中，海外出口正常 |
| 橙色 ! | 需要注意：节点或住宅不可用、TUN 未连接等。此时处于断网状态，**不会泄漏 IP** |
| 橙色 — | 断网保护已关闭 |
| 红色 ! | 检测到泄漏（海外网站、Claude、UDP 或 DNS），或断网保护异常 |
| 灰色 — | 尚未部署 |

单击图标打开主界面，左侧栏切换页面：

| 页面 | 内容 |
|---|---|
| 概览 | 当前状态与处理建议、线路图、三项评分、各网站看到的出口、断网保护卡片（开关、暂停、虚拟网卡、Clash Verge 服务、自愈任务、DNS 与各浏览器的 WebRTC 防泄漏）、直连程序 |
| 验收 | 运行普通验收 1-9 或破坏性验收 1-3，逐项显示最近一次的结果，并可查看完整日志 |
| 记录 | 最近 30 天的保护记录，所选那一天的事件列表，以及原始日志的入口 |
| IP 检测 | 在程序内打开 IPSuper、IPPure、ip.net.coffee 的检测页面 |
| 管理节点 | 添加或删除跳板、更换住宅出口、测速、切换连接方式 |
| Clash Verge | 打开 Clash Verge 自身的窗口 |
| 遇到问题 | 断网时按顺序处理的步骤，以及导出诊断包 |
| 设置 | 开机自启、IP 变化提醒、自动检查更新、Clash Verge 更新后自动验收、界面语言、恢复网络快捷方式、部署向导、程序文件夹权限、恢复到部署前、关于 |

<p align="center">
  <img src="docs/images/ui-accept.png" alt="验收" width="760">
</p>

**直连程序**：断网保护会拦截所有绕过代理的连接，ToDesk、Steam 这类需要直接联网的程序因此可能无法使用。在概览的「直连程序」卡片中点击「添加程序…」选择它的 `.exe`，即可单独放行：该程序将绕过代理、使用真实 IP 联网，其他程序仍受保护。放行按程序路径匹配；Windows 自带的程序（如 svchost.exe、powershell.exe）会替很多程序联网，不能设为直连。添加和移除都需要管理员确认，列表在关闭再开启保护、开机和自愈时都会保留。

**记录**：按天显示最近 30 天的状态，点击某一天可查看当天 0 点到 24 点的时间轴，运行时长、断网次数、IP 泄漏次数和出口 IP 变化次数，以及当天的事件：断网和恢复、暂停、出口 IP 变化、Clash Verge 和 ClashGuard 的更新、验收和其他操作的结果（可直接打开对应日志）、自愈任务的修复。事件由已有的日志整理而来，不另外记录任何内容。

**侧边栏状态**：侧边栏底部始终显示当前的保护状态和海外出口，切换到其他页面时也能看到；点击它回到概览。

关闭主窗口后程序继续在托盘运行；右键托盘图标选择「退出 ClashGuard」才会退出。托盘程序以普通权限运行，需要管理员权限的操作会单独请求 UAC。断网保护由系统计划任务维持，即使托盘程序未运行也始终有效。

## 检测项目与隐私

| 检测项目 | 数据来源 | 频率 |
|---|---|---|
| 海外出口 | Cloudflare（`1.1.1.1/cdn-cgi/trace`） | 每分钟 |
| 国内出口 | ipip.net | 每分钟 |
| Claude 出口 | `claude.ai/cdn-cgi/trace` | 每 5 分钟 |
| WebRTC / QUIC | 国内与海外的 STUN 服务器 | 每 5 分钟 |
| DNS 泄漏 | [bash.ws](https://bash.ws) 的 DNS 泄漏测试 | 每 30 分钟 |
| IP 类型与纯净度 | IPPure、ip-api.com | 出口 IP 变化时，同一 IP 每天一次 |
| Claude 信任评分 | ip.net.coffee | 同上 |
| IPSuper 安全分 | ipsuper.com 页面 | 打开该页面时 |
| 版本更新 | GitHub API | 每天一次，可在设置中关闭 |

- 所有检测请求都经过代理发出，第三方服务只能看到出口 IP，也就是任何网站都能看到的那个地址。
- ip.net.coffee 的检测页会把它查到的 IP（包括国内 IP）回传给网站；在 ClashGuard 中打开时，这个回传请求会被拦截。
- 内嵌检测页中的 WebRTC 只允许经中继（TURN）连接，效果与部署时为浏览器做的设置相同。
- 日志、运行记录和「保护记录」只保存在本机（保留 31 天）。导出的诊断包不含节点配置，密码、节点地址和用户名已替换，公网 IP 只保留前两段。

## 验收

验收分为两组，可以在主界面「验收」页运行，也可以直接运行脚本：普通验收 `scripts/acceptance.ps1`（普通权限，不断网）和破坏性验收 `scripts/disruptive.ps1`（管理员权限，会短暂断网并自动恢复）。脚本和日志沿用 1-12 的编号，下表列出对应关系。

| 界面编号 | 日志编号 | 验证内容 |
|---|---|---|
| 普通 1 | 1 | Clash Verge 处于规则模式；TUN、开机自启开启；IPv6 关闭；strict-route、stack=mixed、dns-mode=hijack |
| 普通 2 | 2 | 兜底规则指向海外出口组，组内只有住宅 SOCKS5（或直连方式下的跳板组），没有 DIRECT |
| 普通 3 | 3 | 国内网站直连，显示国内 IP |
| 普通 4 | 4 | 多个海外查询源看到同一个海外出口 IP，且不在中国大陆、香港、澳门 |
| 普通 5 | 5 | DNS 使用 fake-ip、不返回 AAAA 记录，DoH 查询经海外出口 |
| 普通 6 | 6 | 直接访问 1.1.1.1 同样从海外出口发出 |
| 普通 7 | 7 | 断网保护的安装日志没有失败，保护未被关闭 |
| 普通 8 | 8 | WFP 过滤规则及开机副本全部就位（包括直连程序的放行规则）；绑定物理网卡、绕过 TUN 的连接被拦截；自愈任务正常 |
| 普通 9 | 12 | 海外 UDP（WebRTC、QUIC）不会以真实 IP 发出；Chrome、Edge 的 WebRTC 策略和 Firefox 的中继设置已就位 |
| 破坏性 1 | 9 | 出口失效时，海外访问失败、国内正常，不会回落直连 |
| 破坏性 2 | 10 | 停止代理服务（TUN 消失）后，普通程序无法联网 |
| 破坏性 3 | 11 | 退出 Clash Verge 界面后，服务模式下内核与 TUN 仍在，流量仍经代理 |

每一项的判定方法见 [`docs/acceptance.md`](docs/acceptance.md)。

## 应急与回滚

开着 ClashGuard 无法上网时，多数是代理本身出了问题，断网保护正在正常工作。请依次尝试：

1. 打开 Clash Verge，等待约 1 分钟。
2. 在主界面关闭「断网保护」开关。
3. 托盘程序无法打开时，双击桌面上的「ClashGuard 恢复网络」。
4. 脚本无法运行时，运行 `ClashGuard.exe --wfp-remove`。

完整步骤（包括全部手动命令）见 [`docs/emergency.md`](docs/emergency.md)，建议部署后拍照保存。

也可以在管理员 PowerShell 中直接运行：

```powershell
# 关闭断网保护（Clash Verge 继续使用）
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"

# 恢复到部署前（原来使用 v2rayN 的会切换回 v2rayN）
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"
```

## 部署后系统中的变更

| 位置 | 内容 |
|---|---|
| `C:\Program Files\ClashGuard\` | 自愈任务、关闭和恢复所用的脚本（`watchdog.ps1`、`off.ps1`、`restore.ps1`、`acceptance.ps1`、`wfp.cs`），首次备份的位置记录 `backup-path.txt`，直连程序列表 `direct-apps.txt`，以及各项日志 |
| Windows 筛选平台 | ClashGuard 子层和其中的 22 条持久过滤规则，另有 22 条开机副本；设置了直连程序时再加 4 条放行规则及其开机副本 |
| 计划任务 | `ClashGuard`（每分钟）、`ClashGuardRepair`（每 5 分钟及开机时），以 SYSTEM 身份运行 |
| Clash Verge | 配置 `guard` 设为当前；TUN、服务模式、开机自启开启；DNS 覆写、IPv6 关闭 |
| 注册表 | Chrome 策略 `WebRtcIPHandling`、Edge 策略 `WebRtcLocalhostIpHandling`；Clash Verge 与 ClashGuard 的开机自启 |
| Firefox | 每个配置文件的 `user.js` 末尾加一段 `media.peerconnection.ice.relay_only`（以 ClashGuard 注释标记，保留文件中原有的内容） |
| 桌面 | 「ClashGuard 恢复网络」快捷方式 |
| 程序文件夹（如 `D:\ClashGuard`） | 权限改为管理员和 SYSTEM 完全控制、当前用户可修改、其他账户只读（不再继承上级文件夹的权限）；只改名字以 ClashGuard 开头、且只有发布包内容的文件夹 |
| `%USERPROFILE%\clash-guard-backup\` | 部署前的完整备份，以及该备份专用的 `restore.ps1` |
| `%APPDATA%\ClashGuard\` | 托盘程序的日志、验收与操作记录、保护记录（最近 31 天） |

ClashGuard 不修改 Windows 防火墙。0.4 及更早的版本使用 Windows 防火墙实现断网保护；在 0.5 中关闭再重新开启保护，旧版改动的防火墙设置会被还原，并换用 WFP 方案。

## 从源码构建

需要 [.NET SDK](https://dotnet.microsoft.com/download)（目标框架为 .NET Framework 4.8）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1      # 生成 dist\ClashGuard\ 和 zip
powershell -NoProfile -ExecutionPolicy Bypass -File app\test.ps1       # 回归测试
powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1 # 用示例数据重新生成截图
```

每次推送都会由 GitHub Actions 编译并运行回归测试；推送 `v*` 标签时自动打包并上传到对应的 Release。发布前，维护者在本机用自己的私钥运行 `app\sign-release.ps1 -Tag vX.Y.Z`，为 zip 生成签名文件并上传；应用内更新只安装签名有效的版本。

```
ClashGuard-Windows/
├─ app/        托盘程序 ClashGuard.exe（C#，.NET Framework 4.8）、构建与测试脚本
├─ scripts/    部署、断网保护（wfp.cs）、自愈、关闭、恢复与验收脚本
├─ config/     分流配置模板（链式代理 / 只用住宅），所有凭据均为占位符
└─ docs/       设计说明、手动安装、验收说明、断网急救
```

## 文档

| 文档 | 内容 |
|---|---|
| [`docs/architecture.md`](docs/architecture.md) | 设计说明：流量路径、分流与 DNS、断网保护、自愈、验收依据 |
| [`docs/INSTALL.md`](docs/INSTALL.md) | 不使用托盘程序的半自动安装步骤 |
| [`docs/manual.md`](docs/manual.md) | 手动操作、添加跳板与更换住宅 |
| [`docs/acceptance.md`](docs/acceptance.md) | 普通验收、破坏性验收与 DNS 泄漏检测的判定方法 |
| [`docs/emergency.md`](docs/emergency.md) | 断网急救 |

## 已知限制

- 断网保护会阻止程序绕过代理直接联网：ToDesk、Steam 等依赖直连的应用可能无法使用。可以把它们设为直连程序（使用真实 IP），或临时关闭保护。
- 直连程序按路径放行：程序更新后换了安装位置，需要在「直连程序」中点击「重新选择」（找不到文件时托盘会提醒）。程序如果通过其他进程（例如单独的更新程序或服务）联网，那些进程也要分别添加。
- Firefox 的 WebRTC 设置为只经中继服务器：没有配置 TURN 服务器的网页视频通话在 Firefox 中可能无法建立连接；Chrome 和 Edge 不受影响。
- 住宅代理只支持 TCP，去海外的 UDP 一律拒绝：海外游戏、语音和视频通话等必须使用 UDP 的功能不可用（浏览器会自动改用 TCP，国内 UDP 不受影响）。
- 程序没有代码签名，首次运行可能出现 SmartScreen 提示。
- 内嵌的 IP 检测页面需要 WebView2 运行库；缺少时只有这几个页面无法显示。

## 免责声明

- 仅用于你自己拥有或已获授权的网络与设备。
- 本项目不提供任何节点、订阅或住宅代理，示例配置不含真实凭据。
- 部署会修改网络设置；请在部署前确认已有可用的应急手段（例如手机热点）。作者不对断网、数据或账号问题承担责任。

本项目以 [MIT 许可证](LICENSE) 发布。
