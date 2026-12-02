# ClashGuard Windows

[English](README.en.md) | 中文

**一句话：** 在 Windows 11 上用 Clash Verge Rev（Mihomo 内核）实现“国内直连、海外全部走住宅 IP、代理一挂就断网、绝不偷偷漏出真实 IP”。

```
浏览器 / 终端 / 任意程序
        │  所有流量先进虚拟网卡 Meta（TUN）
        ▼
   Mihomo 规则分流 ──国内──► 直连（你的家宽 IP）
        │
        └──海外──► 住宅 SOCKS5 ──(经 dialer-proxy)──► 跳板节点 ──► 目标网站
                                                         （网站看到的是住宅 IP）

   Windows 防火墙：出站默认 Block，只放行 TUN / 代理内核 / 局域网
   → 代理挂了、TUN 掉了，普通程序直接“没网”，而不是回落到真实 IP
```

上图是默认的**链式代理**（经跳板连住宅）。也可以选**直连**（只走跳板，不用住宅，还没有住宅时先用它），或者**只用住宅**（不要跳板，本机直接连住宅），见[连接方式](#连接方式)。部署前 AI 会先问你选哪种。

> 这不是 Clash Verge 官方项目，也不提供任何节点、订阅或住宅代理。`config/guard.example.yaml` 里所有 `<...>` 都是占位符。

---

## 目录

- [一句话部署（发给 AI）](#一句话部署发给-ai)
- [你需要准备什么](#你需要准备什么)
- [连接方式](#连接方式)
- [部署流程：AI 做什么、你点什么](#部署流程ai-做什么你点什么)
- [原理速览：为什么普通 TUN 不够](#原理速览为什么普通-tun-不够)
- [仓库里每个文件是干嘛的](#仓库里每个文件是干嘛的)
- [装完之后机器上多了什么](#装完之后机器上多了什么)
- [日常使用：检查、关闭、回滚](#日常使用检查关闭回滚)
- [12 项验收](#12-项验收)
- [关键坑（实测）](#关键坑实测)
- [免责声明](#免责声明)

---

## 一句话部署（发给 AI）

> 不想装 AI 助手？从 [Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) 下载 zip，用托盘程序 `ClashGuard.exe` 里的**部署向导**，粘贴节点链接、点几下就行，见[日常使用](#日常使用检查关闭回滚)。

在新电脑上装一个能执行 PowerShell 的 AI 编程助手（Claude Code / Codex / Cursor 等），把下面这段话**填好尖括号**后发给它：

> 请按 https://github.com/Bigcheese18/ClashGuard-Windows 仓库里的 AI_DEPLOY.md，在这台 Windows 11 上部署 ClashGuard。
> 连接方式：链式代理 / 直连（只走跳板）/ 只用住宅（不写的话 AI 会先问）
> 跳板节点：`<分享链接，例如 hysteria2://... 或 vless://...，或 host/port/密码>`（只用住宅不用填）
> 住宅 SOCKS5：`<host:port:user:pass>`（直连不用填）
> 部署完跑 acceptance.ps1（1-8、12）和 disruptive.ps1（9-11），把 12 项结果用表格给我。

AI 会严格按 [`AI_DEPLOY.md`](AI_DEPLOY.md) 的步骤执行：检查环境 → 问你选哪种连接方式 → 装 Clash Verge → 生成并安装 profile → 等你点两下 → 部署杀开关 → 跑验收 → 报告。中途需要你做的事情只有：

1. 点 Clash Verge 安装向导和 UAC（管理员授权）弹窗；
2. 在 Clash Verge 里点一次“安装服务”，打开 TUN（下图）；
3. 部署脚本需要管理员时，在 UAC 弹窗点“是”。

> 凭据安全：AI 只会把节点/住宅信息写进本机 `%TEMP%\guard.yaml` 和 Clash Verge 的 profile 目录，不会提交到 git、不会打印到日志。

## 你需要准备什么

| 项目 | 说明 |
|---|---|
| Windows 11（或 Windows 10 22H2+） | 自带的 Windows PowerShell 5.1 即可，不需要额外安装 PowerShell 7 |
| 管理员账号 | 杀开关要改防火墙、注册 SYSTEM 计划任务 |
| 一个跳板节点（仅链式代理） | Hysteria2、VLESS+REALITY 等 Mihomo 支持的协议；例子里预留了 2 个位置，只有 1 个也行；选只用住宅就不需要 |
| 住宅 SOCKS5 | host / port / username / password 四样；只用 TCP |
| 能访问 GitHub | 下载本仓库和 Clash Verge 安装包；全新电脑访问不了时，先用手机热点或临时代理下载 |

不需要提前装 Clash Verge、git 或 Python；AI 会处理。

## 连接方式

| 方式 | 链路 | 需要 | 模板 |
|---|---|---|---|
| 链式代理（推荐） | 本机 → 跳板节点 → 住宅 SOCKS5 → 网站 | 跳板节点 + 住宅 SOCKS5 | `config/guard.example.yaml` |
| 直连（不用住宅） | 本机 → 跳板节点 → 网站 | 只要跳板节点；网站看到的是跳板的 IP（一般是机房 IP） | `config/guard.example.yaml` 删掉住宅 |
| 只用住宅（不用跳板） | 本机 → 住宅 SOCKS5 → 网站 | 只要住宅 SOCKS5（服务商要支持从你的网络直接连） | `config/guard.direct.example.yaml` |

只用住宅更简单，但 SOCKS5 本身不加密：账号密码和访问的域名会明文经过本地网络，住宅服务商能看到你的真实 IP，跨境 SOCKS5 也更容易被干扰、断流。不确定就选链式代理。直连时网站看到的是跳板的 IP（一般是机房 IP），适合先把断网保护部署好，住宅以后在「管理节点」里加，加上就是链式代理，不用重新部署。三种方式的杀开关、DNS、分流规则完全一样，只差海外流量从哪里出去。

## 部署流程：AI 做什么、你点什么

| 步骤 | 谁 | 做什么 | 用到的文件 |
|---|---|---|---|
| 1 | AI | 检查系统、管理员权限、有没有其他代理软件/Tailscale | — |
| 2 | AI + 你 | 下载安装 Clash Verge Rev（你点安装向导/UAC），打开一次后退出 | — |
| 3 | AI | 问你选哪种连接方式，用你的节点信息填对应模板 → `%TEMP%\guard.yaml`，装成 Clash Verge 的当前 profile | `config/guard.example.yaml` 或 `config/guard.direct.example.yaml`、`scripts/install_profile.ps1` |
| 4 | **你** | 打开 Clash Verge → 设置 → 虚拟网卡模式 → 安装服务 → 打开 TUN | 见下图 |
| 5 | AI（管理员） | 一键部署：切换客户端 → 备份 → WebRTC 策略 → 杀开关 → 验收 1-8、12 | `scripts/deploy.ps1` |
| 6 | AI（管理员） | 自动跑破坏性验收 9-11（会短暂断网，每步自动恢复） | `scripts/disruptive.ps1` |
| 7 | AI | 把 12 项结果和关闭/回滚命令告诉你 | — |

第 4 步的两个画面：

![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

![部署后的目标状态：TUN 开、开机自启开、IPv6 关、系统代理关](docs/images/clash-verge-tun-switch.png)

想自己一步步手动做、搞懂每条命令，看 [`docs/INSTALL.md`](docs/INSTALL.md)（半自动）或 [`docs/manual.md`](docs/manual.md)（纯手动）。

## 原理速览：为什么普通 TUN 不够

普通 TUN 只是**把默认路由指向虚拟网卡**，它不管“出不去时怎么办”。实测有四条漏法：

| 漏法 | 发生了什么 | ClashGuard 怎么堵 |
|---|---|---|
| 代理挂了 / TUN 掉了 | Windows 自动回落到 WLAN 默认路由，程序直接用真实 IP 上网 | 防火墙**出站默认 Block**，只放行 TUN 网卡、代理内核、loopback、局域网、DHCP |
| 防火墙里已有的 Allow 规则 | Windows 里“显式 Allow”优先于“默认 Block”；ToDesk、svchost、商店应用等自带的 Allow 规则能绕过 | 备份后**全部禁用**已有出站 Allow（实测一台机器 144 条）；停掉会动态生成 Allow 的服务（SharedAccess/SSDP/UPnP/fdPHost） |
| Chrome WebRTC | WebRTC 枚举所有网卡，把 UDP 绑在 WLAN IP 上，绕过 TUN | Chrome 策略 `WebRtcIPHandling=disable_non_proxied_udp`；杀开关本身也会挡掉这类包 |
| 海外 UDP 被内核直连送出 | 住宅 SOCKS5 只走 TCP（`udp: false`）。mihomo 遇到“规则指向的代理不支持 UDP”会跳过这条规则，所有规则都跳过后改走 `DIRECT`：QUIC（HTTP/3）、WebRTC、游戏的 UDP 带着真实 IP 出去，而内核本身是防火墙放行的 | 模板里去海外的 UDP 一律 `REJECT`（浏览器自动退回 TCP 走住宅），只有对时（NTP）直连；验收 12 用 STUN 实测，托盘每 5 分钟查一次 |

再加两条保证：

- **自愈**：两个 SYSTEM 计划任务（每 1 分钟、每 5 分钟、开机各跑一次）检查规则、Block 状态、被重新启用的 Allow，缺什么补什么。
- **可回退**：动手前完整备份；`off.ps1` 一条命令关杀开关；`restore.ps1` 回到部署前；任何一步失败都会自动回滚，保证结束时网是通的。

完整原理（流量路径、DNS 设计、防火墙操作顺序为什么不能错、watchdog 逻辑、每项验收证明了什么）见 [`docs/architecture.md`](docs/architecture.md)。

## 仓库里每个文件是干嘛的

```
ClashGuard-Windows/
├─ .github/workflows/build.yml  CI：每次推送都编译并跑 app\test.ps1；打 v* 标签时打包 zip 传到对应的 Release
├─ AI_DEPLOY.md / .en.md        给 AI 的部署清单（步骤、成功判据、禁止事项）
├─ app/                         托盘程序 ClashGuard.exe（C#，.NET Framework 4.8，Win10/11 自带）
│  ├─ build.ps1                 编译并打包成 dist\ClashGuard\ 和 zip
│  ├─ test.ps1                  回归测试：假链接 → 生成配置 / 管理节点的各种改法 → 用 mihomo 内核校验
│  ├─ StatusForm.cs             主界面（可调大小）：左边侧栏切换页面；概览是状态、三个网站的评分、各网站看到的出口、断网保护（开关、运行状态、最近一次验收）
│  ├─ Dashboard.cs              主界面专用控件：侧栏按钮、状态横幅、线路图、评分卡、出口检测行
│  ├─ History.cs                「过去 24 小时」：记录保护状态的变化（只有状态和时间），画成时间条和统计
│  ├─ Updater.cs                检查更新、下载并校验发布的 zip、替换程序文件夹后重新打开
│  ├─ Dialog.cs                 程序自己的深色对话框（替代系统的白色消息框）
│  ├─ Pages.cs                  主界面右边的页面：内嵌网页（WebView2：IPSuper、IPPure、ip.net.coffee）、嵌进来的工具窗口、设置等卡片页
│  ├─ Theme.cs / Widgets.cs     界面的颜色、字体和自绘控件（卡片、按钮、开关、列表、线路图）
│  ├─ Preview.cs                界面截图预览（--preview-status / -run / -wizard / -nodes / -dialog，示例数据，不执行任何操作）
│  ├─ screenshots.ps1           用预览重新生成 README 里的截图（docs\images\ui-*.png）
│  ├─ ExitWatch.cs              海外出口 IP 变化判断（第一次只记录，换了要再看到一次才算，管理节点里切换的不算）
│  ├─ WizardForm.cs             部署向导（AI_DEPLOY.md 的步骤，点着做）
│  ├─ NodesForm.cs              管理节点：加/删跳板、多个住宅出口（选一个用）、指纹浏览器用的住宅地址、切换链式代理 / 直连 / 只用住宅（不用关保护）
│  ├─ ProfileEditor.cs          就地修改当前 profile 里的节点和住宅规则，其余行原样保留
│  ├─ LinkParser.cs             解析分享链接（hysteria2 / vless+REALITY / trojan / ss / vmess）和住宅 SOCKS5
│  ├─ ProfileBuilder.cs         按 config/ 模板生成 profile（规则、DNS、TUN 原样保留）
│  ├─ Probe.cs                  读状态：防火墙、TUN、服务、自愈任务、国内/海外出口 IP、Claude 出口、IPPure、ip.net.coffee 和 ip-api.com 的 IP 判断
│  ├─ Stun.cs                   海外 UDP 检测：像浏览器的 WebRTC / QUIC 一样经 TUN 发 STUN 请求，国内服务器作对照，海外服务器只能看到住宅 IP 或不通
│  ├─ Runner.cs                 执行页面（显示在主界面右边）：调用下面的脚本（需要时弹 UAC），实时显示日志和验收结果
│  └─ Diagnostics.cs            导出诊断包（自动去掉密码、节点地址、用户名，公网 IP 只留前两段）
├─ config/
│  ├─ guard.example.yaml        脱敏 profile 模板（链式代理）：跳板 + 住宅、分流规则、DNS、TUN
│  └─ guard.direct.example.yaml 脱敏 profile 模板（只用住宅）：只有住宅，其余同上
├─ scripts/
│  ├─ install_profile.ps1       把填好的 YAML 装成 Clash Verge 当前 profile，并打开 TUN/自启、关 DNS 覆写
│  ├─ deploy.ps1          [管理员] 一键部署总入口，按顺序调用下面几个脚本
│  ├─ cutover.ps1         [管理员] 停掉 v2rayN/sing-box、清系统代理、修 Clash Verge 配置、重启并校验
│  ├─ create_clash_guard_backup.ps1  备份客户端配置/防火墙/服务/系统代理，并生成专用 restore.ps1
│  ├─ killswitch_install.ps1 [管理员] 装杀开关：加放行 → 禁用旧 Allow → 停服务 → 默认 Block → 注册 watchdog
│  ├─ killswitch_watchdog.ps1  watchdog 本体（装到 C:\Program Files\ClashGuard\watchdog.ps1）
│  ├─ killswitch_off.ps1     [管理员] 关杀开关（装到 C:\Program Files\ClashGuard\off.ps1）
│  ├─ restore.ps1            [管理员] 回到部署前的状态（装到 C:\Program Files\ClashGuard\restore.ps1）
│  ├─ acceptance.ps1         验收 1-8、12（普通权限即可）
│  ├─ stun.ps1               验收 12 用的 STUN 探测（acceptance.ps1 自动加载）
│  ├─ disruptive.ps1         [管理员] 验收 9-11：死节点 / 停服务 / 退 GUI，自动恢复
│  └─ harden_paths.ps1       [可选] 收紧 Clash Verge 目录权限，防止普通进程替换被放行的 exe
└─ docs/
   ├─ architecture.md        原理详解（推荐个人开发者先读这个）
   ├─ INSTALL.md             半自动安装步骤
   ├─ manual.md              纯手动步骤 + 加跳板 / 换住宅
   ├─ acceptance.md          12 项验收的含义和判定
   ├─ emergency.md           断网急救（建议打印/拍照）
   ├─ audit-findings.md      审计时发现的问题和修复记录
   └─ requirements.md        原始需求
```

## 装完之后机器上多了什么

| 位置 | 内容 |
|---|---|
| `C:\Program Files\ClashGuard\` | `watchdog.ps1`、`off.ps1`、`restore.ps1`、`acceptance.ps1`；防火墙/Allow 名单/服务的原始快照 `firewall-*.json`；`backup-path.txt`（首次备份位置）；各种 `.log` |
| `%USERPROFILE%\clash-guard-backup\deploy-<时间>\` | 部署前备份 + 这次备份专用的 `restore.ps1` + `deploy.log` |
| 防火墙规则组 `ClashGuard` | `ClashGuard Core ...`（内核/服务 exe）、`TUN Meta`、`Loopback`、`LAN`、`DHCP` |
| 防火墙配置文件 | Domain/Private/Public 三个都是 Enabled、入站/出站默认 Block |
| 计划任务 `ClashGuard` / `ClashGuardRepair` | SYSTEM 身份运行 watchdog |
| Clash Verge | profile `guard` 设为当前；TUN、开机自启开；DNS 覆写、IPv6 关 |
| 注册表 | Chrome 策略 `WebRtcIPHandling`；`HKCU\...\Run` 的 Clash Verge 开机自启 |
| 桌面 | `ClashGuard 恢复网络` 快捷方式：以管理员运行 `off.ps1`，托盘打不开时用 |
| 用了托盘程序的话 | `%APPDATA%\ClashGuard\`（托盘日志、脚本运行日志）；`HKCU\...\Run` 的 ClashGuard 开机自启（托盘菜单里可关） |

## 日常使用：检查、关闭、回滚

**最省事：托盘程序 `ClashGuard.exe`。** 日常查看和开关都在这里；第一次用时它会打开**部署向导**，不用 AI 也能部署。

<p>
  <img src="docs/images/ui-main.png" alt="主界面：侧栏（IP 检测网站、管理节点）、状态、IPSuper 安全分 / IPPure 纯净度 / Claude 信任评分、各网站看到的出口、断网保护和运行状态" width="760">
</p>
<p>
  <img src="docs/images/ui-nodes.png" alt="管理节点：现在的线路、保存后的线路、测速" width="440">
  <img src="docs/images/ui-runner.png" alt="执行页面：验收结果" width="350">
</p>
<p>
  <img src="docs/images/ui-wizard.png" alt="部署向导" width="440">
</p>

（截图是示例数据，用 `powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1` 重新生成。）

- 获取：从 [GitHub Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) 下载 `ClashGuard-v*.zip`，解压到 `D:\ClashGuard` 这类非桌面目录（金山毒霸等会限制桌面上的未知程序），双击 `ClashGuard.exe`。exe 没有代码签名，SmartScreen 提示时点「更多信息 → 仍要运行」。也可以自己编译：`powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1`（需要 .NET SDK），产物在 `dist\ClashGuard\`。
- 主界面里的 IP 检测网页用 WebView2（Edge 内核，Win10/11 一般自带 WebView2 Runtime）显示。程序目录里的 `Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll` 和 `runtimes\` 文件夹（共约 1.3 MB）是它要用的，和 exe 放在一起别删。没有 WebView2 Runtime 时那几个页面会提示去装，其他功能不受影响。这几个页面里的 WebRTC 只能走中继（TURN），不收集本机和 STUN 地址，效果和部署时给 Chrome 设的 `WebRtcIPHandling` 策略一样。WebView2 不读这条策略，不限制的话，国内 STUN 服务器（按规则走 DIRECT）会看到真实 IP，IPPure 的 WebRTC 泄露检测就会报出来。
- 部署向导（还没部署时在主界面侧栏，部署以后在「设置 → 部署」）：没完成部署之前，每次启动 ClashGuard 都会打开它的欢迎页；上次已经写入配置的，欢迎页会显示「欢迎回来」，从「服务和 TUN」接着做，不用重新填节点（做过「恢复到部署前」的不会自动打开）。检查环境（没装 Clash Verge 可以用 winget 装；v2rayN 等别的代理软件还开着会提示「关掉它们」，不然「服务和 TUN」那步过不去）→ 选连接方式：链式代理 / 直连（只走跳板，还没有住宅也能先部署，以后在「管理节点」里加住宅）/ 只用住宅→ 粘贴跳板分享链接和住宅 `host:port:用户名:密码` → 生成配置并用 Clash Verge 的内核校验 → 写入 Clash Verge → 引导你装服务、开 TUN（自动检测五项就绪）→ 开启断网保护（验收 1-8、12）→ 可选跑破坏性验收 9-11。每一步都调用仓库里的同一套脚本，和发给 AI 部署结果一致。检查没过时，第一个没过的项下面直接写该怎么做；「服务和 TUN」连续 45 秒没过、写入或部署失败时，页面上会出现「导出诊断包」，把桌面上的 zip 发给帮你部署的人。
- 管理节点（主界面或托盘右键「管理节点」）：最上面画出现在的线路（本机 → 跳板 → 住宅 → 网站），有待保存的切换时下面再画一条「保存后」的线路；粘贴分享链接加跳板、删跳板，粘贴 `host:port:用户名:密码` 换住宅出口或再加几个住宅出口（一次只用一个，选中点「用这个」再点「保存并生效」切过去，不会自己换 IP），添加 AdsPower 等指纹浏览器里用的其他住宅地址（让浏览器连它时先走跳板），选中某个跳板点「用这个」切换正在用的跳板。跳板和住宅列表都有「测速」：只测不切换，每一行显示延迟或「不通」，先测再切。最上面的「出口方式」选线路：「链式代理」是本机 → 跳板 → 住宅 → 网站，「直连」是本机 → 跳板 → 网站（不连住宅，网站看到的是跳板的 IP），两种方式用的是同一个跳板，跳板和住宅都留着，切回去不用重新粘贴链接。选「直连」时节点列表合成一个「直连节点」目录，直接选一个节点当出口；住宅出口那块先收起来（配置不动），选回「链式代理」就又显示。选线路、跳板、住宅都和加删节点一样，点「保存并生效」才切过去（只是切换时不改配置文件、不重启 Clash Verge；第一次选「直连」会把「跳板」组加进海外出口组）。只用住宅部署的配置，粘贴一个跳板链接就改成链式代理。不用改文件、不用关保护：保存时先用内核校验，备份原配置，自动重启 Clash Verge 加载（旧内核卡住退不掉、新内核起不来时，弹一次管理员授权结束旧内核，再重开 Clash Verge），再检查外网和新跳板的延迟；90 秒内外网不通会提示一键恢复。只改节点、住宅和这几条住宅规则，其他配置一行不动。
- **别放在桌面上运行。** 金山毒霸等杀软会限制桌面上的程序以及它启动的脚本（读不到防火墙、连不上 Clash 内核）。把整个文件夹放到 `D:\ClashGuard` 这类位置；程序检测到被限制时会提示。
- 右下角盾牌的颜色就是状态：

| 图标 | 含义 |
|---|---|
| 绿色 √ | 保护中，海外出口正常 |
| 橙色 ! | 需要注意：节点/住宅挂了、TUN 没开、内核卡住。**这时不会漏 IP**，只是上不了网 |
| 橙色 — | 断网保护已关闭 |
| 红色 ! | 检测到泄漏（海外网站、Claude 或海外 UDP 看到的是国内 IP），或防火墙没处于阻断状态 |
| 灰色 — | 还没部署 |

- 单击图标打开主界面。它是普通窗口：可以拖大、最大化，下次打开还是原来的位置和大小。关掉窗口 ClashGuard 继续在托盘运行（第一次关时会提示一次），右键托盘图标 →「退出 ClashGuard」才是真正退出。
  - 左边侧栏切换右边的页面，所有功能都在主窗口里打开，不弹新窗口：
    - 「概览」：现在的状态和各项检查（见下）。还没部署时下面多一项「部署向导」。
    - 「IP 检测」：IPSuper、IPPure、ip.net.coffee 三个网站的检测页直接显示在右边（走 Clash，和其他海外网站是同一个出口）。页面上方有「重新检测」和「在浏览器打开」；页面里的外部链接用默认浏览器打开。
    - 「代理」：管理节点；Clash Verge（打开它自己的窗口，看节点延迟、连接和日志）。
    - 底部是「遇到问题」（断网了怎么办：按顺序的应急步骤，每步带按钮；还有导出诊断包）和「设置」（开机自启、出口 IP 变了就提醒、自动检查更新、恢复网络快捷方式、部署向导、恢复到部署前、关于和检查更新、退出）。有新版本时，侧栏底部多一项「更新到 vX」。

    验收、部署这些脚本的执行过程也显示在右边，侧栏多出一项正在执行的操作，跑完点「返回」。鼠标停在侧栏按钮上会显示它是干什么的。
  - 概览最上面是现在的状态和该怎么做，右上角是「隐藏 IP」「立即检查」和上次检查的时间。下面是线路图：这台电脑 → 虚拟网卡 TUN → 代理出口 → 海外网站，每一站写着它的 IP 或状态；保护正常时线上有光点流动（Windows 关了动画效果就不动），TUN 掉了画成断开并写明「已断网，不漏 IP」，检测到泄漏时画一条从电脑绕过代理的红线。线路图下面一栏写着线路方式（链式代理 / 直连 / 只用住宅）和正在用的节点：跳板（带协议，比如 Hysteria2）和住宅出口，直连时是出口节点（从 Clash Verge 当前配置和内核的选择读出，只读不切换）。
  - 下面三个评分：IPSuper 综合安全分（越大越好）、IPPure 纯净度（风险系数，越小越干净）、Claude 信任评分（ip.net.coffee，越大越好，下面写着有没有 VPN、代理、滥用标记）。点哪个就打开哪个网站的页面。
  - 「各网站看到的出口」：海外网站（Cloudflare，下面一行是 IPPure 查到的地点和运营商）、Claude（claude.ai）、IP 类型（IPPure 和 ip-api.com 认作住宅还是机房、原生还是广播 IP）、海外 UDP（STUN 服务器）、国内网站（ipip.net）各自看到什么。
  - 「断网保护」：开关，运行状态（TUN、Clash Verge 服务、自愈任务），最近一次验收的结果（失败的项目逐条列出）。「运行验收」跑一遍 1-8、12（不断网，约 1 分钟），「看日志」打开完整日志。
  - 「过去 24 小时」：一条按时间着色的横条（绿色保护中，橙色断网但没漏 IP，红色漏 IP，灰色是 ClashGuard 没运行或电脑在睡眠），指着色条显示那一段的起止时间；下面是保护正常的时间比例、断网次数和最长一次、漏 IP 次数、出口 IP 变了几次（自己在管理节点切换的分开算）。记录在数据文件夹的 `history.log`，只有状态和时间，没有 IP 和节点名，保留 8 天。

  窗口拖窄了侧栏收成图标、内容变成一列，内容比窗口长时出滚动条；最大化时概览一屏就能放下。右键菜单是同样的功能。Windows 11 默认把新程序的托盘图标藏起来，ClashGuard 第一次运行时把自己设成直接显示在任务栏上（之后你在 Windows 设置里把它关掉，它不会再改回来）；找不到图标的话，再双击一次 `ClashGuard.exe` 就会打开主界面。
- 各项检查是怎么查的：
  - 「Claude」：每 5 分钟请求一次 `https://claude.ai/cdn-cgi/trace`（Cloudflare 返回它看到的 IP 和地区；不登录、不带 Cookie）。Claude 的流量走配置最前面的 Claude 域名规则，和其他海外网站不是同一条，所以单独查；看到国内 IP 判为泄漏。
  - 「IPPure 纯净度」和「IP 类型」：海外出口 IP 变了才查（同一个 IP 一天查一次）。纯净度请求 IPPure 公开的 `https://my.ippure.com/v1/info`，得到风险系数（0-100，越大越可能被风控；30 以下算纯净，60 以上算高风险）、是不是住宅 IP、是不是广播 IP（从别的地区宣告过来的，不是原生 IP）；IP 类型请求 `http://ip-api.com/json/`，看它把出口认作住宅、机房（数据中心）、移动网络还是代理 / VPN。两个请求都从住宅出口发出，对方只看到住宅 IP，也就是任何网站都看得到的那个。认作机房或代理、或者风险系数到 60 时，状态里会提示，因为网站可能也这样看；这些是第三方的判断，仅供参考。
  - 「IPSuper 安全分」：IPSuper 汇总 IPQualityScore、Scamalytics、AbuseIPDB、IP2Location 等多个库，给出综合安全分（0-100，越大越好；80 以上安全，50 以下危险）。它的查询接口有防机器人校验，程序不直接调用：点侧栏「IPSuper」或概览里的安全分，右边用它自己的 `https://ipsuper.com/?ip=<当前出口>` 链接打开页面，由页面自己查；查完程序从页面上读出安全分、评级和威胁数，记到概览。只记当前出口的结果，在页面里查别的 IP 不算；出口换了，概览会提示重新打开查一次。
  - 「Claude 信任评分」（ip.net.coffee）：海外出口 IP 变了才查（同一个 IP 一天查一次），请求它公开的 `https://ip.net.coffee/api/iprisk/<出口 IP>`，得到 Claude 信任评分（0-100，越大越可信；95 以上极度纯净，80 以上纯净，50 以上良好，25 以上中性，再低算可疑），以及 VPN、代理、Tor、爬虫、滥用记录、机房 / 住宅这些标记。低于 50 时状态里会提示。它的 Claude 检测页会把查到的几个 IP（包括你的国内 IP）回传给网站；在主界面里打开时，程序把这个回传请求拦掉，页面照常显示。
  - 「国内网站」：ipip.net（ip.net 会跳到这里）看到的 IP，应该是你本地宽带的国内 IP。
  - 「隐藏 IP」：截图前点一下，主界面上的 IP 只显示前两段，再点「显示 IP」恢复；设置会记住。
  - 电脑睡眠唤醒后马上全部重查一次（包括海外 UDP 和 Claude）；改了系统时间或时区也会重查，自愈任务的“上次运行”按新时区计算。
- 海外出口 IP 变了会提醒：托盘每分钟查一次海外 IP，换了 IP（隔 15 秒再查一次确认）就弹通知，主界面顶部也会一直显示，直到点「知道了」。在「管理节点」里自己切换的不提醒。不想要可以在「设置」里关掉「海外出口 IP 变了就提醒」。
- 检查更新：每天最多一次请求 `https://api.github.com/repos/Bigcheese18/ClashGuard-Windows/releases/latest`（只连 GitHub，User-Agent 是 `ClashGuard/版本号`，不发送这台电脑的任何信息）。有新版本就弹一次通知，托盘菜单和主界面侧栏出现「更新到 vX」。点它会列出这次的改动，确认后从 GitHub 下载发布的 zip，核对 GitHub 登记的大小和 SHA-256，解压后由一个小脚本等 ClashGuard 退出、把新文件复制到程序文件夹，再重新打开 ClashGuard（结果记在数据文件夹的 `update.log`）。断网保护由防火墙规则和系统计划任务维持，更新期间一直有效；节点和设置都不动。程序放在没有写权限的位置（比如 `C:\Program Files`）时不会自动更新，会提示去发布页手动下载。「设置」里可以关掉自动检查，「关于」里可以手动检查。
- 托盘本身不以管理员身份运行；关/开/恢复这类操作每次单独弹 UAC，主界面右边实时显示脚本日志，跑完给出结论。
- 有问题在「遇到问题」里点「导出到桌面」，把桌面上的诊断包 zip 附到 GitHub Issues。包里不含节点配置，密码、节点地址、用户名已替换，公网 IP 只保留前两段；也带上「过去 24 小时」的记录（只有状态和时间）。
- 程序里的确认框和提示都是程序自己画的深色对话框，按钮直接写要做的事（比如「关闭保护 / 先不关」）；Enter 按绿色的那个，Esc 取消，Ctrl+C 复制整段文字（方便贴给别人看）。
- 部署成功后 `deploy.ps1` 会在桌面放一个「ClashGuard 恢复网络」快捷方式（ClashGuard 会给它换上橙色盾牌图标）。托盘打不开又断网时双击它，在 UAC 里点「是」。

**手动检查有没有漏。** 规则是“国内直连、其余走海外”，所以不同网站看到不同 IP 是正常的：

| 类型 | 例子 | 应该看到 |
|---|---|---|
| 国内站（直连） | 百度、B 站、`myip.ipip.net`、`ippure.com` | 你的国内家宽 IP |
| 海外站（住宅） | `ipsuper.com`、`ipinfo.io`、`browserleaks.com`、Claude、Google | 住宅 IP（例如美国） |

- 最直接：Clash Verge 首页的「IP 信息」卡片（它走代理查询）。
- 日常推荐 https://ipsuper.com （能看 IP 类型、归属地、WebRTC）。注意它的搜索框会记住上次查过的值，那不是当前出口；用无痕窗口，或看 `https://cf.ipsuper.com/cdn-cgi/trace` 里的 `ip=` / `loc=`。
- WebRTC：`https://browserleaks.com/webrtc`，Public IP 不应是国内 IP。
- **中文站不等于国内站**，以规则命中为准。只有“海外站显示国内 IP”才是漏。

**关闭 / 回滚**（管理员 PowerShell）：

```powershell
# 临时关杀开关（恢复原防火墙，Clash Verge 继续用）
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"

# 彻底回到部署前（有 v2rayN 就回 v2rayN，没有就保留 Clash Verge）
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"

# 重新开启杀开关：仓库根目录再跑一次
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1
```

断网了、脚本也跑不了：看 [`docs/emergency.md`](docs/emergency.md)，建议部署完就拍照存手机。

加跳板节点、换住宅 IP：看 [`docs/manual.md`](docs/manual.md) 第 8 节。

## 12 项验收

`acceptance.ps1` 跑 1-8 和 12（不断网），`disruptive.ps1` 跑 9-11（会短暂断网，每步自动恢复）。下表是作者本机实测结果：

| # | 验证什么 | 结果 |
|---|---|---|
| 1 | 规则模式、TUN 开、开机自启、IPv6 关、strict-route、stack=mixed、dns-mode=hijack | PASS |
| 2 | 最后一条规则 `MATCH` 指向海外组；海外组里只有住宅 SOCKS5（链式代理经跳板，只用住宅没有 `dialer-proxy`），没有 DIRECT；也可以是跳板组（「直连」：部署时还没有住宅，或在管理节点里选了它），这时通过并注明网站看到的是跳板的 IP | PASS |
| 3 | 国内站直连，myip 显示中国 | PASS |
| 4 | ipify / ipinfo / httpbin 三个源看到同一个海外 IP | PASS |
| 5 | DNS：fake-ip、不返回 AAAA、DoH 查询走海外出口 | PASS |
| 6 | 直接 curl 1.1.1.1 也从住宅出口出去 | PASS |
| 7 | 杀开关安装日志无 FAIL，`off.flag` 不存在 | PASS |
| 8 | 防火墙三个配置文件 Enabled+Block、规则启用、watchdog 在跑、已有 Allow=0 | PASS |
| 12 | 海外 UDP（WebRTC、QUIC）不漏真实 IP：国内 STUN 作对照；海外 STUN（按域名、按 IP、绑物理网卡绕 TUN、IPv6）要么没回应，要么只看到住宅 IP；Chrome WebRTC 策略在 | 加 UDP 规则前 FAIL（海外 STUN 看到家宽 IP，见[关键坑](#关键坑实测) 12）；规则效果用独立的 mihomo 实例验证过 |
| 9 | 模拟出口挂掉（链式代理：跳板切到死节点；只用住宅：临时用防火墙挡住住宅）：海外站必须失败、国内站照常、不回落直连 | PASS |
| 10 | 停掉代理服务（TUN 消失）：普通程序 curl 外网必须被拦（exit 7/28） | PASS |
| 11 | 退出 Clash Verge 界面：服务模式下内核/TUN 仍在、流量仍走代理，不是泄露 | PASS（无泄露） |

每项的判定细节见 [`docs/acceptance.md`](docs/acceptance.md)。

## 关键坑（实测）

1. PowerShell 5.1 里 `Set-NetFirewallProfile -Enabled` 要传裸 `True`/`False`；传 `[bool]$x` 会抛 GpoBoolean 转换错误，而且是在删完规则之后才抛——直接断网。
2. 关杀开关一定**先恢复 profile 默认动作，再删规则**；反过来会进入“默认 Block + 零放行”状态，断网。
3. `Set-NetFirewallRule -PolicyStore ActiveStore` 对持久规则不一定生效，要默认存储 + ActiveStore 双写；动态规则只能靠停服务消失。
4. 重装时不能覆盖 `firewall-original.json`（否则会把“已 Block”当成原始状态）；检测到已处于 Block 就先 off/restore。
5. PowerShell 5.1 里 `curl` 是 `Invoke-WebRequest` 的别名；脚本里一律用 `curl.exe`，函数名也别叫 `Curl`。
6. 含中文的脚本在 5.1 里必须存成 **UTF-8 BOM**，否则按 ANSI 读，`中国`/`跳板` 会乱码。
7. Clash Verge 的 `config.yaml`/`dns_config.yaml` 会覆盖 profile 里的 IPv6/TUN 设置；`deploy.ps1` 会自动修正。
8. 服务模式下退出 GUI 不会停内核/TUN；测“退客户端”要看内核/TUN 状态，否则会把“仍在代理”误判成失败。
9. 本机有程序直接连住宅 SOCKS5（AdsPower 等指纹浏览器）时，住宅服务器地址本身必须走「跳板」（只用住宅走 `DIRECT`）；否则会被 `MATCH` 送回住宅自己，表现为 TCP 能连、SOCKS5 握手立刻断。
10. PowerShell 变量名不区分大小写：脚本里写 `$mode = ...` 会覆盖参数 `$Mode`，参数带 `ValidateSet` 时直接报错退出。`acceptance.ps1` 曾因此在第 1 项就中断（已修复：改名 `$ruleMode`）。
11. 金山毒霸（铠甲防御）会限制**放在桌面上的未知程序及它启动的所有子进程**：写不了 AppData/Temp/文档，`HNetCfg.FwPolicy2` 返回 `E_ACCESSDENIED`，连 Clash 内核的命名管道也被拒。同一个程序放到 `D:\` 或 `%LOCALAPPDATA%\Programs` 就正常。托盘程序读防火墙失败时会改读注册表里的本地策略，并提示用户把文件夹移出桌面。
12. **海外 UDP 会被内核直连送出，带着真实 IP。** mihomo 匹配规则时，如果规则指向的代理不支持 UDP（住宅 SOCKS5 是 `udp: false`），就跳过这条规则接着往下找；全部跳过后用 `DIRECT`（`tunnel.go` 的 `match()`）。所以 TCP 全走住宅、验收 1-8 全过的机器上，QUIC（HTTP/3）、WebRTC 照样能用家宽 IP 连海外网站；内核是防火墙放行的，杀开关拦不住。实测：海外的 Google / Cloudflare STUN 看到的是家宽 IP。修法是模板里的三条规则：`AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT`（对时）、`AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT`、`MATCH` 前的 `NETWORK,UDP,REJECT`。旧配置打开「管理节点」会自动补上，点「保存并生效」写入。
13. **Clash Verge 服务模式下，旧内核不退出时新内核起不来。** 重启 Clash Verge 时服务要先停掉旧内核（`verge-mihomo.exe`）再起新的；旧内核卡住时服务拒绝起第二个（日志里是 `refusing a second core`），Clash Verge 报「已有内核进程正在运行」并提示更新系统服务，点「修复服务」也没用，以前只能重启电脑。旧内核是系统身份运行的进程，要管理员权限才能结束。ClashGuard 重启 Clash Verge 后读它的日志，认出卡住的进程就结束它（一次 UAC）再重开 Clash Verge；整个过程防火墙保护一直在，不漏 IP。
14. 桌面文件夹带「低完整性」标签时（有的沙盒工具会给它打上），桌面上新建的快捷方式都继承这个标签，资源管理器不显示它们的图标。ClashGuard 启动时把指向自己的桌面快捷方式改回普通完整性，桌面文件夹本身不动。

## 免责声明

- 仅用于你自己拥有或已获授权的网络与设备。
- 不提供任何节点、订阅、住宅代理；示例配置不含真实凭据。
- 杀开关会阻断普通程序直连；ToDesk、Steam 等依赖 UDP 直连的应用可能不可用，关掉杀开关即恢复。
- 住宅代理只走 TCP，去海外的 UDP 一律拒绝：海外游戏、语音视频通话这类必须用 UDP 的功能用不了（浏览器会自动退回 TCP）；国内的 UDP 照常直连。
- 先在测试机上或做好备份后使用；作者不对断网、数据或账号问题负责。
