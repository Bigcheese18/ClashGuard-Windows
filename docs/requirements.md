# ClashGuard 需求（来自用户，原文是 macOS/Clash Verge 方案，本机需适配 Windows 11）

> 这是项目最初的需求原文，保留作记录。文中的“防火墙”指断网开关：0.4 及更早的版本用 Windows 防火墙实现，0.5 起改用 Windows 筛选平台（WFP），见 [`architecture.md`](architecture.md) 第 6 节。

## 目标

在这台 Windows 11 电脑上，用 Clash Verge Rev 2.x 实现：

1. 国内域名/国内 IP 直连，其余所有流量走「海外出口」策略组；「海外出口」手动选择、**没有 DIRECT**；选中的节点挂了就断网，不自动换节点、不回落直连。
2. 开启 TUN 虚拟网卡；客户端开机自启；终端程序（Claude Code、curl、git）和浏览器始终走同一个出口。
3. DNS：fake-ip；不返回 IPv6；海外域名由海外 DNS 经海外出口解析；国内域名和节点自身域名由国内 DNS（223.5.5.5、119.29.29.29）解析。
4. 断网开关：代理崩溃/被退出/虚拟网卡消失时，防火墙拦住普通程序外网，只允许局域网；开机自动生效，被清掉会自己补回来。
5. 一条命令还原到动手前。
6. 订阅文件本身不动，改动放在全局覆写/扩展里（Clash Verge 的 Merge.yaml / Script.js 或本地 profile）。
7. 先只读体检，再一次问完用户，用户同意后才动手。
8. 动手前完整备份客户端配置目录到 `~/clash-guard-backup/日期时间/`，写 `restore.sh`；Windows 对应 `%USERPROFILE%\clash-guard-backup\日期时间\restore.ps1`。备份没做完，不改任何东西。
9. 所有会断网的操作（退出/重开客户端、改配置、开关 TUN、装服务模式、装断网开关、切节点、演练、还原）写成脚本一次跑完；脚本自己判断成败，失败自动还原，保证结束时网是通的；日志落盘。
10. 需要管理员的脚本交给用户在终端运行，不向用户要密码；发之前先做不需要 sudo/管理员的语法、路径、规则检查。
11. 桌面写「断网急救.txt」并全文发给用户，用户手机拍照；按本机实际路径写。
12. 断网开关必须等 TUN 真的起来之后再装。
13. 代理核心以管理员/root 运行；断网规则只拦普通程序，不拦代理核心。
14. 机器上还有别的代理程序或 Tailscale 接管 DNS（100.100.100.100）要先告诉用户。
15. 11 项实测验收（见下）。

## 规则顺序（优先级从上到下）

1. Claude 自家域名走海外出口：`claude.ai`、`claude.com`、`anthropic.com`、`claudeusercontent.com`、`claudemcpclient.com`。
2. 局域网和保留地址直连，包括 `100.64.0.0/10`。
3. B 站和微信直连；B 站视频域名按关键词 `mirrorakam` 匹配（后缀匹配不上）。
4. 海外域名分类（Mihomo 里 `GEOSITE,geolocation-!cn`）走海外出口；**必须排在国内名单前面**，否则国内名单里混着的海外统计域名（googletagmanager、doubleclick 等）会用国内 IP 出去。
5. 国内域名名单、国内 IP 名单直连；名单用 Loyalsoldier/clash-rules 的 `direct.txt` 和 `cncidr.txt`，每天自动更新；IP 类规则不要为了匹配去本地解析域名（`no-resolve`）。
6. 剩下的全部走海外出口。

## 出口 A/B

- A：直接用一个海外节点当出口；香港、澳门、大陆节点不能当出口。
- B：用户单买了静态住宅 SOCKS5（IP、端口、账号、密码四样）；国内直连不上它，所以让它经一个高速节点「跳板」连出去；「海外出口」里只放住宅代理；「跳板」组保留其他能通节点；住宅代理自己的地址走跳板（`dialer-proxy`），UDP 关掉。
- 本机用户选择：**B**；SOCKS5 已提供（明文只在本地草稿，不写入本文档）；`住宅SOCKS5` 经 `跳板`（默认选第一个跳板节点）出口，`udp: false`；`海外出口` 组无 DIRECT。

## DNS

- fake-ip；不返回 IPv6。
- 海外域名由海外 DNS 经海外出口解析。
- 国内域名和节点自身域名由国内 DNS（223.5.5.5、119.29.29.29）解析。
- 重载配置后 fake-ip 变化导致旧地址短暂连不上是正常的。

## 断网开关

- 代理崩了、被退出、虚拟网卡没了时，系统防火墙拦住普通程序，流量出不了网卡，只有局域网能通。
- 开机自动生效；被别的程序清掉会自己补回来。
- macOS 原文用 pf + `com.apple/clash-guard` 锚点 + LaunchDaemon `local.clash-guard`；Windows 需用 Windows Firewall + 计划任务实现，名字可映射为 `ClashGuard`。
- 必须等 TUN 起来后再装；`off.ps1` 一条命令解除。

## 备份/还原/急救

- 备份目录：`<BACKUP_DIR>`（已创建）。
- 还原脚本：`<BACKUP_DIR>\restore.ps1`（已生成，语法已校验）。
- 急救文件：`<USER_HOME>\Desktop\断网急救.txt`（已写）。
- 还原要回到动手前的样子：v2rayN + 原配置 + 原系统代理 + 原防火墙状态；断网时也能用；结尾重开客户端并确认代理端口通，不通就等端口空出来再开一次。

## 11 项验收（全部用普通用户身份，不加管理员；curl 清代理环境变量并加 `--noproxy '*'`）

1. 运行模式是规则模式，虚拟网卡开着，客户端开机自启已开启，DNS 的 IPv6 关着。
2. 规则最后一条兜底指向海外出口；指向直连的只有上面说的那几类；海外出口组里没有 DIRECT。
3. baidu.com、bilibili.com 能开，走直连；myip.ipip.net 显示本机国内 IP。
4. api.ipify.org、ipinfo.io、claude.ai、statsig.anthropic.com、httpbin.org、googletagmanager.com 全走海外出口，显示同一个海外地址，不是香港、澳门、大陆。
5. DNS 泄漏测试：向 DoH 请求 3 个随机子域名，拿到响应后查代理日志，这 3 个域名必须出现在代理日志里并走海外出口；再调 https://isp.ac/dns-leak-test API，确认 DNS 出口全是海外且没有中国大陆服务器。
6. 终端直连 IP（curl 1.1.1.1）也走虚拟网卡出去，日志里能看到。
7. 装断网开关的脚本跑完是 0 错误。
8. 防火墙规则真的挂上了，开机自启服务在运行。
9. 把海外出口切到一个连不上的地址：claude.ai 和 api.ipify.org 必须失败，不能偷偷换节点，更不能变成国内 IP；同时 baidu.com 照常能开；测完切回正常节点。
10. 关掉虚拟网卡：普通用户 curl 任何外网都必须被防火墙拒绝（exit 7 或 28），不可能用本地网络连出去；测完开回虚拟网卡。
11. 退出客户端，等 3 秒：普通用户 curl 任何外网同样必须被防火墙拒绝；测完重开客户端，确认 claude.ai 恢复正常。

## Clash Verge 已知坑（原文）

- 开 TUN 要先装服务模式。
- 设置里的「DNS 覆写」和「IPv6」两个开关会盖掉手写 DNS 设置，都要关。
- 刚重启时代理端口可能几十秒起不来，等一下；还不行让核心重载配置。
- 卸载服务模式后要清掉 `/tmp/verge` 留下的 sock/pid 文件（Windows 对应 `%TEMP%\verge` 或类似），否则核心起不来。
- 订阅的扩展文件可能只有注释，读出来是空的，别当字典用。
- 客户端被强行退出时，系统代理可能还指着它的端口；还原和急救都要顺手关系统代理。

## 平台差异（必须审计）

原文的 macOS 命令/路径不能直接用：`pf`、`pfctl`、`launchctl`、`networksetup`、`sudo sh`、`/Library/Application Support/clash-guard/`、`~/clash-guard-backup/`、`com.apple/clash-guard`、`local.clash-guard`。
本机是 Windows 11 + Clash Verge 2.5.10 + Mihomo；需要 Windows Firewall/计划任务/PowerShell 等价实现，并明确哪些项做不到、原因是什么。
