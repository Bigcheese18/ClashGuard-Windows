# ClashGuard Windows

[English](README.en.md) | 中文

Windows 11 + Clash Verge Rev + Mihomo TUN 的防漏配置：国内直连、海外走住宅 SOCKS5（经跳板 `dialer-proxy`）、WebRTC 防漏、出站默认 Block 的杀开关、watchdog 自愈、一键 off/restore、11 项验收。

> 这不是 Clash Verge 的官方项目，也不提供任何节点/订阅。示例配置里的 `<...>` 全部是占位符，请换成你自己的。

## 一句话部署（给 AI）

> 请克隆 https://github.com/Bigcheese18/ClashGuard-Windows，按 AI_DEPLOY.md 帮我在 Windows 11 上部署 ClashGuard。Clash Verge 从这里装：https://github.com/clash-verge-rev/clash-verge-rev/releases 。我的跳板节点是 `<...>`，住宅 SOCKS5 是 `<...>`；装完跑 scripts/acceptance.ps1（1-8）和 scripts/disruptive.ps1（9-11），把 11 项结果给我。

AI 会按 `AI_DEPLOY.md` 的清单执行；你只需要提供节点/住宅信息，并在 Clash Verge 里点一次“虚拟网卡模式”和打开 TUN。没装 Clash Verge 也没关系，AI 会从上面的 Releases 地址下载安装包（安装向导/UAC 需要你点一下），profile 也会用 `scripts/install_profile.ps1` 自动装进去。

## 它解决什么问题

普通 TUN 只负责“把流量路由进代理”：

- 代理/TUN 一挂，Windows 回落到 WLAN 默认路由，真实 IP 直接漏。
- Windows 防火墙的“显式 Allow”优先于默认 Block；ToDesk/Claude/svchost 等已有 Allow 规则的程序，即使 TUN 在也能绕过代理直连。
- Chrome 的 WebRTC 会枚举所有网卡，把 UDP 绑到 WLAN IP；sing-box 的 `strict_route` 不拦这种 source-bound 包，browserleaks 能看到真实 IP。

ClashGuard 在 TUN 之外再加一层：

- 出站默认 **Block**，只放行 TUN(Meta)、代理核心/服务、loopback、LAN、DHCP。
- 备份并禁用机器上已有的出站 Allow 规则（本机实测 144 条），否则默认 Block 挡不住它们。
- 停掉 SharedAccess/SSDP/UPnP 这些动态 Allow 规则对应的服务。
- watchdog 每分钟 + 开机自愈：补规则、重新禁用已有 Allow、重新封 Block、重建任务。
- `off.ps1` 一键关；`restore.ps1` 回 v2rayN；三个快照 + 失败自动还原。

## 目录

- `scripts/`：killswitch_install/off/watchdog、acceptance、restore、cutover、backup、harden、webrtc probe。
- `config/guard.example.yaml`：脱敏的 profile 模板（节点/住宅/规则/DNS/TUN 占位）。
- `docs/`：安装、手工步骤、急救、审计发现、验收记录。
- `AI_DEPLOY.md` / `AI_DEPLOY.en.md`：一句话部署清单。
- `README.md`：本文件。

## 快速开始

先在 Clash Verge 里装服务模式并打开 TUN：

![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

![部署后的目标状态：TUN 开、开机自启开、IPv6 关、系统代理关](docs/images/clash-verge-tun-switch.png)

然后：

1. 管理员运行 `scripts/deploy.ps1`：cutover → 备份 → 杀开关 → 验收 1-8。
2. 它要求 Clash Verge 已装服务模式、`config/guard.example.yaml` 已改成当前 profile（替换所有 `<...>` 占位符）。
3. `scripts/deploy.ps1` 会修好 `config.yaml`/`dns_config.yaml` 的 IPv6、strict-route、stack、dns-mode，并停掉 v2rayN。
4. 跑 `scripts/acceptance.ps1`（1-8 安全项；`-Disruptive` 跑 9-11）。
5. 关：管理员 `C:\Program Files\ClashGuard\off.ps1`；回 v2rayN：`restore.ps1`。
6. 想手动一步步做，看 `docs/manual.md`。

## 关键坑（实测）

1. `Set-NetFirewallProfile -Enabled` 在 PowerShell 5.1 里必须写裸 `True`/`False`；传 `[bool]$x` 会抛 GpoBoolean 转换错误，而且是在删完规则之后抛——直接断网。
2. 关闭时一定**先恢复 profile，再删规则**；反过来会在“默认 Block + 零放行规则”的状态下断网。
3. `Set-NetFirewallRule -PolicyStore ActiveStore` 对持久规则不一定生效；要默认存储 + ActiveStore 双写。断言包含 Dynamic：动态规则只能靠停服务消失，不能靠排除。
4. 动态规则（SharedAccess/SSDP/UPnP）要靠停服务，不是只禁用规则。
5. 重装时不要覆盖 `firewall-original.json`；先检测是否已处于 Block，是则走 off/restore。
6. `curl` 在 PowerShell 5.1 是 `Invoke-WebRequest` 的别名；脚本里函数名不要叫 `Curl`。
7. UTF-8 无 BOM 的脚本在 5.1 里会按 ANSI 读，中文路径/`中国` 会乱码；脚本要存成 UTF-8 BOM，或读文件时显式 `-Encoding UTF8`。
8. Clash Verge 服务模式下退 GUI 不会停核心/TUN；测“退客户端”要验证核心/TUN 状态，否则会把“仍在代理”误判成失败。
9. 本机有程序直接连住宅 SOCKS5（AdsPower 这类指纹浏览器）时，住宅服务器地址本身必须走「跳板」；否则会被最后一条 `MATCH` 送回住宅自己，表现为 TCP 能连、SOCKS5 握手立刻被关。

## 验收（本机结果）

9-11 可以自动跑（管理员 PowerShell）：`powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\disruptive.ps1`（9/10 会短暂断网，脚本每步自动恢复；日志在 `scripts\disruptive.log`）。

| # | 项目 | 结果 |
|---|---|---|
| 1 | 规则模式/TUN/自启/IPv6 off/strict-route/mixed/hijack | PASS |
| 2 | 最后规则 `MATCH` 指向唯一海外组；组内只有住宅 SOCKS5（经跳板） | PASS |
| 3 | 国内直连，myip 显示中国 | PASS |
| 4 | ipify/ipinfo/httpbin 三源一致，country=US | PASS |
| 5 | fake-ip/无 AAAA/DoH `#海外出口` | PASS |
| 6 | 1.1.1.1 trace 出口=住宅，loc=US | PASS |
| 7 | 安装段无 FAIL，off.flag 不存在 | PASS |
| 8 | profiles Enabled+Block、规则 Enabled、watchdog 运行、已有 Allow=0 | PASS |
| 9 | 死节点：claude/ipify 失败、baidu 200、无 DIRECT 回退 | PASS |
| 10 | 关 TUN：普通 curl exit 7/28 被 Block | PASS |
| 11 | 退 GUI：服务核心/TUN 仍在，流量仍代理，不是泄露 | PASS（无泄露） |

## 怎么判断有没有漏（国内站 vs 海外站）

规则是「国内直连、其余走海外」，所以**同一个浏览器访问不同站点，看到的出口 IP 本来就不一样**：

| 类型 | 例子 | 预期看到的 IP |
|---|---|---|
| 国内站（直连） | 百度、B 站、淘宝、微信、`ippure.com`、`myip.ipip.net` | 你的国内家宽 IP，归属地中国 |
| 海外站（走住宅） | `ipsuper.com`、`ipinfo.io`、`ipify.org`、`browserleaks.com`、Claude、Google | 美国住宅 IP（住宅池可能轮换） |

注意：**中文站不等于国内站**。`ippure.com` 走直连（显示国内 IP），`ipsuper.com` 走海外（显示美国 IP），两者都正常；判断标准是规则命中，不是语言。

推荐用 **https://ipsuper.com** 做日常检查：它会显示 IP 类型（原生/家宽）、归属地和综合安全分，还有 WebRTC 泄露检测。打开后确认「IP 地址」是美国住宅即可。

检查时注意：

- **Clash Verge 首页的「IP 信息」卡片**最直接：它通过代理查询，显示美国 / Comcast 这类住宅出口就是对的。
- `ipsuper.com` 首页的**搜索框会记住上次查询的值**，那不是“当前出口”；点 × 清空，或用无痕窗口打开。想看站点后端实际看到的 IP，访问 `https://cf.ipsuper.com/cdn-cgi/trace`，看 `ip=` 和 `loc=`。
- 判断以“检测结果 / 后端看到的 IP”为准，不看搜索框里的历史值。
- 用**无痕窗口**或刚硬刷新（`Ctrl+Shift+R`）的页面；开了很久的标签页可能显示缓存的旧 IP。
- 国内站显示国内 IP 是**预期行为**，不是泄露；只有海外站显示国内 IP 才是问题。
- 想看 WebRTC，用 `https://browserleaks.com/webrtc`，Public IP 不应是国内 IP。

## 免责声明

- 仅用于你自己拥有/授权的网络与设备。
- 不提供任何节点、订阅、住宅代理；示例配置不含真实凭据。
- 杀开关会阻断普通程序的直连；ToDesk/Steam 等 UDP 应用可能暂时不可用，关掉杀开关即恢复。
- 先在测试机/备份后使用；作者不对断网、数据或账号问题负责。
