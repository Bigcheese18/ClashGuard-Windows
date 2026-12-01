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

上图是默认的**链式代理**（经跳板连住宅）。也可以选**直连**：不要跳板，本机直接连住宅，见[两种连接方式](#两种连接方式)。部署前 AI 会先问你选哪种。

> 这不是 Clash Verge 官方项目，也不提供任何节点、订阅或住宅代理。`config/guard.example.yaml` 里所有 `<...>` 都是占位符。

---

## 目录

- [一句话部署（发给 AI）](#一句话部署发给-ai)
- [你需要准备什么](#你需要准备什么)
- [两种连接方式](#两种连接方式)
- [部署流程：AI 做什么、你点什么](#部署流程ai-做什么你点什么)
- [原理速览：为什么普通 TUN 不够](#原理速览为什么普通-tun-不够)
- [仓库里每个文件是干嘛的](#仓库里每个文件是干嘛的)
- [装完之后机器上多了什么](#装完之后机器上多了什么)
- [日常使用：检查、关闭、回滚](#日常使用检查关闭回滚)
- [11 项验收](#11-项验收)
- [关键坑（实测）](#关键坑实测)
- [免责声明](#免责声明)

---

## 一句话部署（发给 AI）

> 不想装 AI 助手？从 [Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) 下载 zip，用托盘程序 `ClashGuard.exe` 里的**部署向导**，粘贴节点链接、点几下就行，见[日常使用](#日常使用检查关闭回滚)。

在新电脑上装一个能执行 PowerShell 的 AI 编程助手（Claude Code / Codex / Cursor 等），把下面这段话**填好尖括号**后发给它：

> 请按 https://github.com/Bigcheese18/ClashGuard-Windows 仓库里的 AI_DEPLOY.md，在这台 Windows 11 上部署 ClashGuard。
> 连接方式：链式代理 / 直连（不写的话 AI 会先问）
> 跳板节点：`<分享链接，例如 hysteria2://... 或 vless://...，或 host/port/密码>`（直连不用填）
> 住宅 SOCKS5：`<host:port:user:pass>`
> 部署完跑 acceptance.ps1（1-8）和 disruptive.ps1（9-11），把 11 项结果用表格给我。

AI 会严格按 [`AI_DEPLOY.md`](AI_DEPLOY.md) 的步骤执行：检查环境 → 问你用链式代理还是直连 → 装 Clash Verge → 生成并安装 profile → 等你点两下 → 部署杀开关 → 跑验收 → 报告。中途需要你做的事情只有：

1. 点 Clash Verge 安装向导和 UAC（管理员授权）弹窗；
2. 在 Clash Verge 里点一次“安装服务”，打开 TUN（下图）；
3. 部署脚本需要管理员时，在 UAC 弹窗点“是”。

> 凭据安全：AI 只会把节点/住宅信息写进本机 `%TEMP%\guard.yaml` 和 Clash Verge 的 profile 目录，不会提交到 git、不会打印到日志。

## 你需要准备什么

| 项目 | 说明 |
|---|---|
| Windows 11（或 Windows 10 22H2+） | 自带的 Windows PowerShell 5.1 即可，不需要额外安装 PowerShell 7 |
| 管理员账号 | 杀开关要改防火墙、注册 SYSTEM 计划任务 |
| 一个跳板节点（仅链式代理） | Hysteria2、VLESS+REALITY 等 Mihomo 支持的协议；例子里预留了 2 个位置，只有 1 个也行；选直连就不需要 |
| 住宅 SOCKS5 | host / port / username / password 四样；只用 TCP |
| 能访问 GitHub | 下载本仓库和 Clash Verge 安装包；全新电脑访问不了时，先用手机热点或临时代理下载 |

不需要提前装 Clash Verge、git 或 Python；AI 会处理。

## 两种连接方式

| 方式 | 链路 | 需要 | 模板 |
|---|---|---|---|
| 链式代理（推荐） | 本机 → 跳板节点 → 住宅 SOCKS5 → 网站 | 跳板节点 + 住宅 SOCKS5 | `config/guard.example.yaml` |
| 直连 | 本机 → 住宅 SOCKS5 → 网站 | 只要住宅 SOCKS5（服务商要支持从你的网络直接连） | `config/guard.direct.example.yaml` |

直连更简单，但 SOCKS5 本身不加密：账号密码和访问的域名会明文经过本地网络，住宅服务商能看到你的真实 IP，跨境 SOCKS5 也更容易被干扰、断流。不确定就选链式代理。两种方式的杀开关、DNS、分流规则完全一样，只差“怎么连到住宅”。

## 部署流程：AI 做什么、你点什么

| 步骤 | 谁 | 做什么 | 用到的文件 |
|---|---|---|---|
| 1 | AI | 检查系统、管理员权限、有没有其他代理软件/Tailscale | — |
| 2 | AI + 你 | 下载安装 Clash Verge Rev（你点安装向导/UAC），打开一次后退出 | — |
| 3 | AI | 问你选链式代理还是直连，用你的节点信息填对应模板 → `%TEMP%\guard.yaml`，装成 Clash Verge 的当前 profile | `config/guard.example.yaml` 或 `config/guard.direct.example.yaml`、`scripts/install_profile.ps1` |
| 4 | **你** | 打开 Clash Verge → 设置 → 虚拟网卡模式 → 安装服务 → 打开 TUN | 见下图 |
| 5 | AI（管理员） | 一键部署：切换客户端 → 备份 → WebRTC 策略 → 杀开关 → 验收 1-8 | `scripts/deploy.ps1` |
| 6 | AI（管理员） | 自动跑破坏性验收 9-11（会短暂断网，每步自动恢复） | `scripts/disruptive.ps1` |
| 7 | AI | 把 11 项结果和关闭/回滚命令告诉你 | — |

第 4 步的两个画面：

![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

![部署后的目标状态：TUN 开、开机自启开、IPv6 关、系统代理关](docs/images/clash-verge-tun-switch.png)

想自己一步步手动做、搞懂每条命令，看 [`docs/INSTALL.md`](docs/INSTALL.md)（半自动）或 [`docs/manual.md`](docs/manual.md)（纯手动）。

## 原理速览：为什么普通 TUN 不够

普通 TUN 只是**把默认路由指向虚拟网卡**，它不管“出不去时怎么办”。实测有三条漏法：

| 漏法 | 发生了什么 | ClashGuard 怎么堵 |
|---|---|---|
| 代理挂了 / TUN 掉了 | Windows 自动回落到 WLAN 默认路由，程序直接用真实 IP 上网 | 防火墙**出站默认 Block**，只放行 TUN 网卡、代理内核、loopback、局域网、DHCP |
| 防火墙里已有的 Allow 规则 | Windows 里“显式 Allow”优先于“默认 Block”；ToDesk、svchost、商店应用等自带的 Allow 规则能绕过 | 备份后**全部禁用**已有出站 Allow（实测一台机器 144 条）；停掉会动态生成 Allow 的服务（SharedAccess/SSDP/UPnP/fdPHost） |
| Chrome WebRTC | WebRTC 枚举所有网卡，把 UDP 绑在 WLAN IP 上，绕过 TUN | Chrome 策略 `WebRtcIPHandling=disable_non_proxied_udp`；杀开关本身也会挡掉这类包 |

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
│  ├─ StatusForm.cs             主界面：状态、断网保护开关、出口 IP、每个功能一个按钮
│  ├─ Theme.cs / Widgets.cs     界面的颜色、字体和自绘控件（卡片、按钮、开关、列表、线路图）
│  ├─ Preview.cs                界面截图预览（--preview-status / -run / -wizard / -nodes，示例数据，不执行任何操作）
│  ├─ screenshots.ps1           用预览重新生成 README 里的截图（docs\images\ui-*.png）
│  ├─ ExitWatch.cs              海外出口 IP 变化判断（第一次只记录，换了要再看到一次才算，管理节点里切换的不算）
│  ├─ WizardForm.cs             部署向导（AI_DEPLOY.md 的步骤，点着做）
│  ├─ NodesForm.cs              管理节点：加/删跳板、多个住宅出口（选一个用）、指纹浏览器用的住宅地址、切换链式代理/直连（不用关保护）
│  ├─ ProfileEditor.cs          就地修改当前 profile 里的节点和住宅规则，其余行原样保留
│  ├─ LinkParser.cs             解析分享链接（hysteria2 / vless+REALITY / trojan / ss / vmess）和住宅 SOCKS5
│  ├─ ProfileBuilder.cs         按 config/ 模板生成 profile（规则、DNS、TUN 原样保留）
│  ├─ Probe.cs                  读状态：防火墙、TUN、服务、自愈任务、国内/海外出口 IP
│  ├─ Runner.cs                 执行窗口：调用下面的脚本（需要时弹 UAC），实时显示日志和验收结果
│  └─ Diagnostics.cs            导出诊断包（自动去掉密码、节点地址、用户名，公网 IP 只留前两段）
├─ config/
│  ├─ guard.example.yaml        脱敏 profile 模板（链式代理）：跳板 + 住宅、分流规则、DNS、TUN
│  └─ guard.direct.example.yaml 脱敏 profile 模板（直连）：只有住宅，其余同上
├─ scripts/
│  ├─ install_profile.ps1       把填好的 YAML 装成 Clash Verge 当前 profile，并打开 TUN/自启、关 DNS 覆写
│  ├─ deploy.ps1          [管理员] 一键部署总入口，按顺序调用下面几个脚本
│  ├─ cutover.ps1         [管理员] 停掉 v2rayN/sing-box、清系统代理、修 Clash Verge 配置、重启并校验
│  ├─ create_clash_guard_backup.ps1  备份客户端配置/防火墙/服务/系统代理，并生成专用 restore.ps1
│  ├─ killswitch_install.ps1 [管理员] 装杀开关：加放行 → 禁用旧 Allow → 停服务 → 默认 Block → 注册 watchdog
│  ├─ killswitch_watchdog.ps1  watchdog 本体（装到 C:\Program Files\ClashGuard\watchdog.ps1）
│  ├─ killswitch_off.ps1     [管理员] 关杀开关（装到 C:\Program Files\ClashGuard\off.ps1）
│  ├─ restore.ps1            [管理员] 回到部署前的状态（装到 C:\Program Files\ClashGuard\restore.ps1）
│  ├─ acceptance.ps1         验收 1-8（普通权限即可）
│  ├─ disruptive.ps1         [管理员] 验收 9-11：死节点 / 停服务 / 退 GUI，自动恢复
│  ├─ harden_paths.ps1       [可选] 收紧 Clash Verge 目录权限，防止普通进程替换被放行的 exe
│  └─ webrtc_leak_probe.py   [可选] 用 STUN 探测 UDP 能否绕过 TUN
└─ docs/
   ├─ architecture.md        原理详解（推荐个人开发者先读这个）
   ├─ INSTALL.md             半自动安装步骤
   ├─ manual.md              纯手动步骤 + 加跳板 / 换住宅
   ├─ acceptance.md          11 项验收的含义和判定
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
  <img src="docs/images/ui-main.png" alt="主界面：状态、断网保护开关、出口 IP、功能按钮" width="300">
  <img src="docs/images/ui-nodes.png" alt="管理节点：现在的线路、保存后的线路、测速" width="440">
</p>
<p>
  <img src="docs/images/ui-wizard.png" alt="部署向导" width="440">
  <img src="docs/images/ui-runner.png" alt="执行窗口：验收结果" width="350">
</p>

（截图是示例数据，用 `powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1` 重新生成。）

- 获取：从 [GitHub Releases](https://github.com/Bigcheese18/ClashGuard-Windows/releases/latest) 下载 `ClashGuard-v*.zip`，解压到 `D:\ClashGuard` 这类非桌面目录（金山毒霸等会限制桌面上的未知程序），双击 `ClashGuard.exe`。exe 没有代码签名，SmartScreen 提示时点「更多信息 → 仍要运行」。也可以自己编译：`powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1`（需要 .NET SDK），产物在 `dist\ClashGuard\`。
- 部署向导（主界面「部署向导」，新电脑上第一次运行会自动打开）：检查环境（没装 Clash Verge 可以用 winget 装）→ 选链式代理/直连 → 粘贴跳板分享链接和住宅 `host:port:用户名:密码` → 生成配置并用 Clash Verge 的内核校验 → 写入 Clash Verge → 引导你装服务、开 TUN（自动检测五项就绪）→ 开启断网保护（验收 1-8）→ 可选跑破坏性验收 9-11。每一步都调用仓库里的同一套脚本，和发给 AI 部署结果一致。
- 管理节点（主界面或托盘右键「管理节点」）：最上面画出现在的线路（本机 → 跳板 → 住宅 → 网站），有待保存的切换时下面再画一条「保存后」的线路；粘贴分享链接加跳板、删跳板，粘贴 `host:port:用户名:密码` 换住宅出口或再加几个住宅出口（一次只用一个，选中点「用这个」再点「保存并生效」切过去，不会自己换 IP），添加 AdsPower 等指纹浏览器里用的其他住宅地址（让浏览器连它时先走跳板），选中某个跳板点「用这个」切换正在用的跳板。跳板和住宅列表都有「测速」：只测不切换，每一行显示延迟或「不通」，先测再切。最上面的「出口方式」选线路：「经过住宅」是本机 → 跳板 → 住宅 → 网站，「只用跳板」是本机 → 跳板 → 网站（不连住宅，网站看到的是跳板的 IP），两种方式用的是同一个跳板，跳板和住宅都留着，切回去不用重新粘贴链接。选线路、跳板、住宅都和加删节点一样，点「保存并生效」才切过去（只是切换时不改配置文件、不重启 Clash Verge；第一次选「只用跳板」会把「跳板」组加进海外出口组）。直连模式部署的配置，粘贴一个跳板链接就改成链式代理。不用改文件、不用关保护：保存时先用内核校验，备份原配置，自动重启 Clash Verge 加载，再检查外网和新跳板的延迟；90 秒内外网不通会提示一键恢复。只改节点、住宅和这几条住宅规则，其他配置一行不动。
- **别放在桌面上运行。** 金山毒霸等杀软会限制桌面上的程序以及它启动的脚本（读不到防火墙、连不上 Clash 内核）。把整个文件夹放到 `D:\ClashGuard` 这类位置；程序检测到被限制时会提示。
- 右下角盾牌的颜色就是状态：

| 图标 | 含义 |
|---|---|
| 绿色 √ | 保护中，海外出口正常 |
| 橙色 ! | 需要注意：节点/住宅挂了、TUN 没开、内核卡住。**这时不会漏 IP**，只是上不了网 |
| 橙色 — | 断网保护已关闭 |
| 红色 ! | 检测到泄漏（海外网站看到国内 IP），或防火墙没处于阻断状态 |
| 灰色 — | 还没部署 |

- 单击图标打开主界面：最上面是现在的状态和该怎么做，下面是「断网保护」开关、出口 IP 和运行状态（TUN、Clash Verge 服务、自愈任务），再下面每个功能一个按钮，写着它是干什么的：管理节点、运行验收 1-8、部署向导、打开 Clash Verge、导出诊断包、断网了怎么办；左下角「更多」里是恢复到部署前、开机自启、恢复网络快捷方式和退出。右键菜单是同样的功能。Windows 11 默认把新的托盘图标收进任务栏右下角的 `^` 里；找不到图标的话，再双击一次 `ClashGuard.exe` 就会打开主界面。屏幕比主界面矮时（比如 1080p 开 150% 缩放），主界面会出滚动条。
- 海外出口 IP 变了会提醒：托盘每分钟查一次海外 IP，换了 IP（隔 15 秒再查一次确认）就弹通知，主界面顶部也会一直显示，直到点「知道了」。在「管理节点」里自己切换的不提醒。不想要可以在「更多」里关掉「海外出口 IP 变了就提醒」。
- 托盘本身不以管理员身份运行；关/开/恢复这类操作每次单独弹 UAC，执行窗口实时显示脚本日志，跑完给出结论。
- 有问题点「导出诊断包」，把桌面上的 zip 附到 GitHub Issues。包里不含节点配置，密码、节点地址、用户名已替换，公网 IP 只保留前两段。
- 部署成功后 `deploy.ps1` 会在桌面放一个「ClashGuard 恢复网络」快捷方式。托盘打不开又断网时双击它，在 UAC 里点「是」。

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

## 11 项验收

`acceptance.ps1` 跑 1-8（不断网），`disruptive.ps1` 跑 9-11（会短暂断网，每步自动恢复）。下表是作者本机实测结果：

| # | 验证什么 | 结果 |
|---|---|---|
| 1 | 规则模式、TUN 开、开机自启、IPv6 关、strict-route、stack=mixed、dns-mode=hijack | PASS |
| 2 | 最后一条规则 `MATCH` 指向海外组；海外组里只有住宅 SOCKS5（链式代理经跳板，直连没有 `dialer-proxy`），没有 DIRECT；「只用跳板」选项可以留在组里，正在用它时不通过 | PASS |
| 3 | 国内站直连，myip 显示中国 | PASS |
| 4 | ipify / ipinfo / httpbin 三个源看到同一个海外 IP | PASS |
| 5 | DNS：fake-ip、不返回 AAAA、DoH 查询走海外出口 | PASS |
| 6 | 直接 curl 1.1.1.1 也从住宅出口出去 | PASS |
| 7 | 杀开关安装日志无 FAIL，`off.flag` 不存在 | PASS |
| 8 | 防火墙三个配置文件 Enabled+Block、规则启用、watchdog 在跑、已有 Allow=0 | PASS |
| 9 | 模拟出口挂掉（链式代理：跳板切到死节点；直连：临时用防火墙挡住住宅）：海外站必须失败、国内站照常、不回落直连 | PASS |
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
9. 本机有程序直接连住宅 SOCKS5（AdsPower 等指纹浏览器）时，住宅服务器地址本身必须走「跳板」（直连模式走 `DIRECT`）；否则会被 `MATCH` 送回住宅自己，表现为 TCP 能连、SOCKS5 握手立刻断。
10. PowerShell 变量名不区分大小写：脚本里写 `$mode = ...` 会覆盖参数 `$Mode`，参数带 `ValidateSet` 时直接报错退出。`acceptance.ps1` 曾因此在第 1 项就中断（已修复：改名 `$ruleMode`）。
11. 金山毒霸（铠甲防御）会限制**放在桌面上的未知程序及它启动的所有子进程**：写不了 AppData/Temp/文档，`HNetCfg.FwPolicy2` 返回 `E_ACCESSDENIED`，连 Clash 内核的命名管道也被拒。同一个程序放到 `D:\` 或 `%LOCALAPPDATA%\Programs` 就正常。托盘程序读防火墙失败时会改读注册表里的本地策略，并提示用户把文件夹移出桌面。

## 免责声明

- 仅用于你自己拥有或已获授权的网络与设备。
- 不提供任何节点、订阅、住宅代理；示例配置不含真实凭据。
- 杀开关会阻断普通程序直连；ToDesk、Steam 等依赖 UDP 直连的应用可能不可用，关掉杀开关即恢复。
- 先在测试机上或做好备份后使用；作者不对断网、数据或账号问题负责。
