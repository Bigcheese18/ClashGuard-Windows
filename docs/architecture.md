# 原理详解

这篇是写给想**搞懂原理**的个人开发者的：每一层解决什么问题、为什么这样配、脚本按什么顺序改了什么、验收又是怎么证明的。读完你应该能自己排错，也能把方案改成你想要的样子。

- 只想部署：用托盘程序的部署向导，见 [`../README.md`](../README.md)。
- 想一条条命令手敲：看 [`manual.md`](manual.md)。

---

## 1. 目标：什么叫“不漏”

一句话：**海外网站永远只能看到住宅 IP；任何故障都只能导致“断网”，不能导致“换成真实 IP 继续连”。**

拆成可验证的条件：

| 条件 | 对应层 | 对应验收 |
|---|---|---|
| 国内流量直连，海外流量只走住宅出口 | 分流规则 | 2、3、4、6 |
| DNS 查询不暴露（海外域名不经国内 DNS 解析） | DNS | 5 |
| 浏览器 WebRTC、QUIC 不暴露真实 IP | 海外 UDP 拒绝 + Chrome / Edge 策略 + Firefox relay_only + 断网保护 | 12 |
| 出口节点挂了不会自动换成直连 | 分流规则（海外组无 DIRECT） | 9 |
| 代理内核 / TUN 挂了，普通程序无法用物理网卡上网 | WFP 断网保护 | 8、10 |
| 断网保护被清掉能自己补回来、开机即生效 | 持久规则 + 开机副本 + 自愈任务 | 8 |

## 2. 整体结构

```
 ┌──────────────────────────── 你的电脑 ────────────────────────────┐
 │                                                                  │
 │  Chrome / 终端 / 任意程序                                         │
 │      │ ① 默认路由被 TUN 接管（auto-route + strict-route）           │
 │      ▼                                                           │
 │  虚拟网卡 Meta ──► Mihomo 内核（verge-mihomo.exe，以服务运行）       │
 │                      │ ② DNS 劫持 + fake-ip                       │
 │                      │ ③ 规则分流                                  │
 │          ┌───────────┴────────────┐                              │
 │       DIRECT                    Overseas                         │
 │          │                         │ ResidentialSOCKS5           │
 │          │                         │   dialer-proxy: Jump        │
 │          │                         ▼                             │
 │          │                     Jump 组（HY2 / VLESS…）             │
 │          ▼                         ▼                             │
 │   ════ 物理网卡 WLAN / 以太网 ════════════════════                 │
 │   ④ WFP 断网保护（ClashGuard 子层，先于 Windows 防火墙判定）        │
 │      只放行：Mihomo/服务 exe、经 Meta 的流量、loopback、LAN、DHCP      │
 └──────────────────────────────────────────────────────────────────┘
          │ 国内站看到：家宽 IP          │ 海外站看到：住宅 IP
```

四层各管一件事：①TUN 让所有程序的流量“进得来”；②DNS 保证域名解析不泄露；③规则决定“走哪儿”；④断网保护保证“出不去时就断”。前三层都是 Mihomo 的标准能力，第④层是本项目的核心。

## 3. 分流规则（`config/guard.example.yaml` 的 `rules:`）

Mihomo 规则**从上到下第一条命中生效**，所以顺序就是语义：

```yaml
rules:
  - DOMAIN-SUFFIX,claude.ai,Overseas          # ① 必须走海外的关键域名，放最前面兜底
  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve  # ② 局域网 / 保留地址（含 100.64/10）直连
  - IP-CIDR,<RESIDENTIAL_IP>/32,Jump,no-resolve  # ③ 住宅服务器本身经跳板连
  - DOMAIN-SUFFIX,bilibili.com,DIRECT         # ④ 个别要直连的国内服务
  - AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT # ⑧ 对时（NTP）直连
  - AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT  # ⑧ 去海外的 UDP 拒绝
  - GEOSITE,geolocation-!cn,Overseas          # ⑤ 海外域名名单 —— 必须在国内名单之前
  - RULE-SET,loyalsoldier-direct,DIRECT       # ⑥ 国内域名名单（Loyalsoldier，每天更新）
  - RULE-SET,loyalsoldier-cncidr,DIRECT,no-resolve  #   国内 IP 段
  - GEOSITE,cn,DIRECT
  - GEOIP,CN,DIRECT,no-resolve
  - NETWORK,UDP,REJECT                        # ⑧ 其余 UDP 拒绝
  - MATCH,Overseas                            # ⑦ 其余全部走海外
```

几个不显然的点：

- **⑤ 在 ⑥ 前面**：国内名单里混着一些海外统计/广告域名（`googletagmanager`、`doubleclick` 等），如果国内名单先命中，这些请求会用国内 IP 发出去，而它们恰恰是跨站追踪的那一批。
- **③ 住宅服务器走 Jump**：如果本机有程序（例如 AdsPower 之类指纹浏览器）自己直接连住宅 SOCKS5，这个连接的目标是住宅服务器 IP，它会落到 ⑦ `MATCH,Overseas`，也就是“经住宅代理去连住宅代理自己”，表现为 TCP 能连、SOCKS5 握手立刻被关。单独给它一条走 `Jump` 的规则就好了。
- **`no-resolve`**：IP 类规则遇到域名时不去本地解析，避免为了匹配规则而发出一次 DNS 查询。
- **`Overseas` 组里只有住宅代理，没有 DIRECT**：所以住宅或跳板挂了，海外请求直接失败，而不是悄悄换成直连（验收 9 就是在验证这一点）。
- **⑧ UDP 规则**：“第一条命中生效”对 UDP 有例外。规则指向的代理不支持 UDP（住宅是 `udp: false`）时，Mihomo 跳过这条规则继续往下找，全部跳过后用 `DIRECT`（`tunnel/tunnel.go` 的 `match()`）。没有 ⑧ 的话，去海外的 UDP 会跳过 ① ⑤ ⑦，由内核用真实 IP 直连送出；内核本身是断网保护放行的，拦不住。实测海外 STUN 看到的是家宽 IP。所以 ⑤ 前面先拒掉命中海外名单的 UDP，`MATCH` 前面拒掉剩下的 UDP；国内 UDP 在中间的国内规则里已经直连了，不受影响。NTP（123 端口）放在最前面直连，否则 Windows 对时会失败、时钟慢慢跑偏。验收 12 检查这一项。

### 链式代理：为什么要“跳板”

```yaml
- name: "ResidentialSOCKS5"
  type: socks5
  udp: false
  dialer-proxy: "Jump"
```

住宅 SOCKS5 通常在海外，国内直连不稳定甚至连不上；而且 SOCKS5 是明文协议，直连会被看到。`dialer-proxy: Jump` 的意思是：**连住宅服务器这一步本身，先经过 `Jump` 组里选中的节点**。最终链路是 `本机 → 跳板（加密）→ 住宅 SOCKS5 → 目标网站`，网站看到的是住宅 IP。

`udp: false`：多数住宅 SOCKS5 不支持 UDP。注意这**不会**让海外 UDP 自己失败：Mihomo 会跳过指向它的规则，最后用 `DIRECT` 送出（见上面 ⑧）。是 ⑧ 的 `REJECT` 让海外 UDP（例如 QUIC）失败，浏览器再自动退回 TCP/HTTPS 走住宅。

`Dead` 节点（`127.0.0.1:1`）放在 `Jump` 组最后，平时不会被选中，只给验收 9 用：把跳板切到它，证明“跳板挂了 = 海外断网”。

### 只用住宅：不经跳板（`config/guard.direct.example.yaml`）

如果住宅服务商支持从你的网络直接连，可以不要跳板。只用住宅模板和链式代理模板只差三处，其余（规则、DNS、TUN、断网保护）完全一样：

- 住宅 SOCKS5 **没有** `dialer-proxy`，内核直接拨住宅服务器；
- 没有 `Jump` 组、跳板节点和 `Dead`；
- ③ 那条住宅服务器规则指向 `DIRECT`（`IP-CIDR,<RESIDENTIAL_IP>/32,DIRECT,no-resolve`）：AdsPower 这类程序自己连住宅时，和内核一样直接连过去。

链路是 `本机 → 住宅 SOCKS5 → 目标网站`。代价就是上一节说的：SOCKS5 握手（含账号密码）和目标域名会明文经过本地网络，住宅服务商看到的是你的真实 IP，跨境 SOCKS5 也更容易被干扰。断网保护不受影响：内核本来就在放行名单里，直接连住宅的流量也是内核发出的。

### 直连：只走跳板，不用住宅

还没有住宅时用：链式代理模板删掉住宅节点和 ③ 那条住宅服务器规则，`Overseas` 组里只放 `Jump` 组。链路是 `本机 → 跳板 → 目标网站`，网站看到的是跳板的 IP。`Jump` 组和 `Dead` 节点照旧（验收 9 照样把跳板切到 `Dead`）。以后在「管理节点」里加住宅，就变回链式代理。

部署时用 `-Mode chain|direct|jump` 告诉验收你选的是哪种；验收 2 会按住宅有没有 `dialer-proxy`（海外组里只有跳板组、没有住宅就是 `jump`）判断 profile 的实际模式并核对。

## 4. DNS（`dns:` 段）

| 配置 | 作用 |
|---|---|
| `enhanced-mode: fake-ip` | 程序查询任何域名，Mihomo 立刻返回一个 `198.18.x.x` 假地址；真正的解析在代理出口那一侧完成。好处：本机不需要真的去解析海外域名，也就不会把海外域名发给国内 DNS |
| `nameserver: https://1.1.1.1/dns-query#Overseas` | 需要真解析时，用 DoH，并且 **DoH 连接本身走 `Overseas`**（`#组名` 语法） |
| `nameserver-policy: geosite:cn → 阿里/腾讯 DoH` | 国内域名用国内 DNS，拿到就近的 CDN 地址 |
| `proxy-server-nameserver` / `default-nameserver` | 解析**节点自己的域名**和 DoH 服务器地址时用国内 DNS，避免“要连上代理才能解析代理地址”的死循环 |
| `ipv6: false` | 不返回 AAAA，所有流量只走 IPv4，少一条可能绕过的路径 |
| `tun.dns-hijack: any:53` | 程序自己指定 DNS（比如写死 8.8.8.8）也会被劫持进 Mihomo |

> 注意：Clash Verge 自己的 `config.yaml`、`dns_config.yaml` 和“DNS 覆写”开关会**覆盖** profile 里的设置。`install_profile.ps1` 会关掉 DNS 覆写，`cutover.ps1` 会把 `ipv6: false`、`strict-route: true`、`stack: mixed`、`dns-mode: hijack` 写回去。

## 5. TUN（`tun:` 段 + Clash Verge 服务模式）

- **服务模式**：Clash Verge 把内核装成 Windows 服务 `clash_verge_service`，内核 `C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe` 以 SYSTEM 身份运行。创建虚拟网卡需要这个权限。副作用：**退出 Clash Verge 界面不会停内核**，所以验收 11 的“退 GUI 后仍能上网”是正确行为。
- **`auto-route`**：把系统默认路由指向虚拟网卡 `Meta`。
- **`strict-route`**：加严路由，防止流量绕过 TUN 走物理网卡。但它**拦不住**“程序主动把 socket 绑到 WLAN IP”的情况，Chrome WebRTC 就是这么做的，这也是第 6 节要加断网保护的原因之一。
- **`stack: mixed`**：TCP 用系统栈、UDP 用 gVisor，兼顾性能和兼容。

## 6. 断网保护（`scripts/wfp.cs`、`scripts/killswitch_install.ps1`）

### 6.1 为什么用 WFP，而不是 Windows 防火墙

0.4 及更早的版本用 Windows 防火墙实现：三个配置文件出站默认 Block，再加一组放行规则。它的问题在于防火墙的判定顺序是**显式 Block > 显式 Allow > 默认动作**：任何一条已有的出站 Allow 规则（商店应用、svchost、各种安装包自己加的，普通电脑上有上百条）都能绕过默认 Block，所以只能把它们全部禁用并持续盯防；关闭时还必须严格按顺序恢复，否则会出现“默认 Block + 零放行”的断网状态。

Windows 防火墙本身也是建立在 Windows 筛选平台（WFP）之上的。0.5 起 ClashGuard 直接使用 WFP：

- 所有过滤规则放在 ClashGuard **自己的子层**里，子层权重为最高（0xFFFF），先于 Windows 防火墙的子层判定。这里的拦截不会被任何防火墙 Allow 规则推翻，关闭 Windows 防火墙也不影响它；这里的放行是“软放行”，防火墙或安全软件别处的拦截依然有效。
- 规则是**持久**的：重启电脑、重启基础筛选引擎（BFE）后都还在。每条规则另有一份**开机副本**（BOOTTIME），从 TCP/IP 启动的那一刻生效，直到 BFE 接手，所以开机过程中没有空窗。
- 每条规则的键由它的名字固定算出，普通权限也能判断它在不在（引擎对存在的对象回答“拒绝访问”，对不存在的回答“未找到”）。托盘程序就是这样在不提权的情况下显示「WFP 过滤规则 22/22 条」的。
- 不修改 Windows 防火墙的任何设置，也不用停任何系统服务。

`wfp.cs` 是 C# 5 写的，由 Windows PowerShell 5.1 的 `Add-Type` 当场编译，脚本不需要额外的 exe；托盘程序也链接同一个文件来读取状态。

### 6.2 规则（按权重从高到低，第一条命中即定论）

| 权重 | 规则 | 为什么 |
|---|---|---|
| 15 | 放行 Clash 内核与服务（按程序路径） | `verge-mihomo.exe`、服务程序和 Clash Verge 主程序要从物理网卡把代理流量发出去 |
| 15 | 放行用户设置的直连程序（按程序路径，可选） | ToDesk、Steam 这类需要直接联网的程序。列表在 `C:\Program Files\ClashGuard\direct-apps.txt`（只有管理员能改），由主界面「直连程序」通过 `direct_apps.ps1` 写入；列表为空时没有这几条规则 |
| 14 | 放行本机回环 | 程序连本机 `7897` 代理端口等 |
| 13 | 放行 TUN（按 TUN 的本机地址 `198.18.0.1`） | 普通程序经 `Meta` 的流量会进内核再出去。地址在 TUN 出现之前就能设好，TUN 消失后这条自然不再命中 |
| 12 | 放行 DHCP / DHCPv6 | 不放行就拿不到 IP |
| 11 | 拦截 TUN 以外的 DNS（53、853 端口） | 代理断开时，域名也不会发给路由器或运营商的 DNS。它排在局域网放行之前 |
| 10 | 放行局域网（`10/8`、`172.16/12`、`192.168/16`、`169.254/16`、`100.64/10`） | 打印机、NAS、路由器管理页 |
| 0 | 拦截其余全部 | — |

这些规则装在 IPv4、IPv6 的“发起连接”（ALE_AUTH_CONNECT）和“接受连接”（ALE_AUTH_RECV_ACCEPT）层上（TUN 和局域网只有 IPv4，DHCP 和 DHCPv6 各管一侧，DNS 只管发起连接），共 22 条，外加 22 条开机副本；设置了直连程序时，再加 4 条放行规则（四个层各一条，列表里的程序写成多个按程序路径的 OR 条件）和 4 条开机副本。于是：TUN 正常时，普通程序的流量走 `Meta`，放行；TUN 挂了，默认路由回落到物理网卡，普通程序从物理网卡发出的连接一条放行都命中不了，被最后一条拦掉。Chrome WebRTC 绑在物理网卡上的 UDP、IPv6 直连也是同样的结果。

### 6.3 安装（`killswitch_install.ps1`）

```
preflight：Meta Up、默认路由经 Meta、服务 Running、内核存在、7897 监听、经 TUN 能拿到 204
  │
  1. 按这台电脑生成计划：存在的内核 / 服务程序路径、TUN 的地址
  2. 一个事务里写入全部过滤规则：要么全部生效，要么一条都没有；写完逐条核对
  3. 验证：经 TUN 204、经 7897 代理 204，并且一个绑定物理网卡、绕过 TUN 的连接被拒绝
  4. 复制 watchdog / off / restore / acceptance 和 wfp.cs 到 C:\Program Files\ClashGuard（只有管理员能改）
  5. 从 0.4 升级的电脑：此时 WFP 已经接手，才把旧版改过的 Windows 防火墙恢复原样，再验证一次绕过被拒绝
  6. 注册两个自愈任务，删除 off.flag
  └─ 第 2 步之后任何一步失败 → 删除全部过滤规则（网络保持可用），安装报错退出
```

### 6.4 关闭（`killswitch_off.ps1`）

1. 写 `off.flag`、结束正在运行的 watchdog、删除两个计划任务（否则它会在关闭途中把规则补回去）；
2. 一个事务里删除全部过滤规则和 ClashGuard 子层；失败时逐条删除，拦截规则优先；
3. 这台电脑还留有旧版防火墙方案时，一并恢复。

WFP 的事务让开和关都是原子的，不存在旧方案那种“顺序错了就断网”的中间状态。托盘程序打不开、PowerShell 也被拦截时，`ClashGuard.exe --wfp-remove` 用编译进程序的同一份代码完成上面的步骤，见 [`emergency.md`](emergency.md)。

## 7. 自愈（`killswitch_watchdog.ps1`）

两个 SYSTEM 计划任务运行同一个脚本：`ClashGuard`（开机 + 每 1 分钟）和 `ClashGuardRepair`（开机 + 每 5 分钟，作为备份）。每次运行：

1. 有 `off.flag` → 什么都不做（用户主动关闭了）。
2. 按这台电脑重新生成计划（Clash Verge 换了安装位置、内核换了路径、TUN 地址变了都会反映进来），和已装的规则逐条比较；有缺失、被禁用或不一致的，在一个事务里整体重写，并在 `watchdog.log` 记一行 `WFP filters repaired`。
3. 两个计划任务互相检查，被删就重建。

两个任务可能同时运行，日志写入用命名互斥锁串行化。

## 8. 部署链路（`scripts/deploy.ps1`）

```
deploy.ps1（管理员）
 ├─ 0. cutover.ps1      TUN 没起来或 Clash Verge 配置不对时：停 v2rayN/sing-box、记录并清除系统代理、
 │                      修 config.yaml/dns_config.yaml、重启 Clash Verge、等 TUN 和 204；失败则恢复原客户端
 ├─ 1. preflight        Meta Up、服务 Running、7897 监听、204
 ├─ 2. create_clash_guard_backup.ps1
 │                      备份 v2rayN/Clash Verge 配置、防火墙配置、服务、系统代理、Chrome / Edge 策略到
 │                      %USERPROFILE%\clash-guard-backup\deploy-<时间>\，并生成该备份专用的 restore.ps1；
 │                      首次备份路径写入 C:\Program Files\ClashGuard\backup-path.txt
 ├─ 2b. 浏览器 WebRTC   browsers.ps1：Chrome 策略 WebRtcIPHandling、Edge 策略 WebRtcLocalhostIpHandling
 │                      = disable_non_proxied_udp；当前用户每个 Firefox 配置文件的 user.js 写 relay_only
 ├─ 3. killswitch_install.ps1   见第 6 节
 ├─ 3b. 桌面快捷方式    「ClashGuard 恢复网络」：以管理员身份运行 off.ps1
 └─ 4. acceptance.ps1   验收 1-8、12（界面上的普通验收 1-9）
```

任何一步失败都会 `exit 1` 并在 `deploy.log` 写 `FAIL:` 原因；断网保护自己的失败会自动撤掉已写入的规则。托盘程序的部署向导和「断网保护」开关调用的都是这同一套脚本。

## 9. 回滚与状态文件

| 文件 | 写入者 | 用途 |
|---|---|---|
| `C:\Program Files\ClashGuard\backup-path.txt` | deploy（只写一次） | 部署前的备份目录，`restore.ps1` 默认用它 |
| `...\off.flag` | off | 存在时 watchdog 不工作 |
| `...\watchdog.log`、`killswitch-install.log`、`killswitch-off.log` | 各脚本 | 运行记录；诊断包会带上 |
| `...\firewall-*.json` | 0.4 及更早版本的 install | 旧防火墙方案的原始状态；升级时用来恢复，之后不再使用 |
| `%USERPROFILE%\clash-guard-backup\deploy-<时间>\` | backup | 客户端配置 + `state.json` + 专用 `restore.ps1` |

“只写一次”是刻意的：重复部署时机器已经处于保护状态，如果重新记录，就会把“已加固”当成“原始状态”。

- `off.ps1`：只撤销断网保护（过滤规则、计划任务），Clash Verge 照常用。
- `restore.ps1`：在 off 的基础上，恢复客户端配置和系统代理；本机原来有 v2rayN 就切回 v2rayN，没有就保留 Clash Verge。

## 10. 验收是怎么“证明”的

`acceptance.ps1` 全程用**普通权限** + `curl.exe --noproxy '*'`（不走任何代理环境变量，模拟最普通的程序），并且通过 Clash Verge 内核的命名管道 `\\.\pipe\verge-mihomo-*` 订阅实时日志，抓取每个请求实际命中的 `规则 → 出口链`。所以它不只看“返回了什么 IP”，还看“内核确实把它分到了哪个出口”：

- 3：`www.baidu.com` 命中国内名单 → `DIRECT`，且 myip 显示中国。
- 4：ipify / ipinfo / httpbin 三个独立来源看到同一个 IP，国家不是 CN/HK/MO。
- 5：fake-ip 生效、没有 AAAA、DoH 连接本身走海外出口。
- 6：直接请求 IP `1.1.1.1`（不经 DNS）也命中 `MATCH → Overseas`，说明 TUN 接管了纯 IP 流量。
- 8：22 条过滤规则和开机副本都在（普通权限按固定键读取），并实际发起一个绑定物理网卡、绕过 TUN 的连接，必须被拒绝。
- 12：UDP 用 STUN 测（`scripts/stun.ps1`）。国内 STUN 作对照，拿到真实 IP；海外 STUN 按域名、按真实 IP、绑物理网卡绕 TUN、走 IPv6 各发一次，只能没有回应或看到住宅 IP。3-6 都是 TCP，测不出 ⑧ 那种 UDP 直连。

`disruptive.ps1` 用**真故障**验证：通过内核 API 把 `Jump` 切到 `Dead`（9；只用住宅没有跳板，改为在脚本自己的临时 WFP 会话里加一条规则挡住住宅服务器地址，测完会话结束、规则消失）、`Stop-Service clash_verge_service` 让 TUN 消失（10）、结束 GUI 进程（11），每次都测完立刻恢复并等到 204。

托盘程序在验收之外持续检测：每 5 分钟用 STUN 查海外 UDP，每 30 分钟做一次端到端的 DNS 泄漏测试（bash.ws：经代理访问一次性域名，看是哪些 DNS 服务器去解析了它们），结果显示在主界面的「防泄漏」一栏。判定方法见 [`acceptance.md`](acceptance.md)。

## 11. 已知局限

- **局域网放行**：同一局域网里如果有别的设备做代理/网关，程序仍可经它出去。这是为了打印机、NAS 等可用而做的取舍。
- **浏览器 WebRTC**：Chrome、Edge 用机器策略（只发经代理的 UDP），Firefox 没有对应的企业策略，改为在 `user.js` 里设 `media.peerconnection.ice.relay_only`（只经 TURN 中继）。代价是在 Firefox 里，没有配置 TURN 服务器的网页通话可能连不上。设置在部署（或关闭再开启保护）时写入；之后新建的 Firefox 配置文件、其他 Windows 用户的 Firefox，以及其他 Chromium 内核浏览器（如 360、QQ 浏览器）没有这项设置：它们绑定物理网卡的 UDP 仍被断网保护拦掉，去海外 STUN 的 UDP 被规则 ⑧ 拒绝，但网页如果指定国内 STUN 服务器，就能拿到真实 IP。
- **直连程序**按程序路径放行，绕过代理、使用真实 IP，这正是它的用途；放行后该程序的全部流量都不受断网保护限制。Windows 目录下的程序（svchost、powershell 等会替其他程序联网）、Clash Verge 和 ClashGuard 自己的程序不能加入。程序换了安装位置需要重新添加；通过其他进程联网的程序，那些进程也要分别添加。
- **UDP 应用**（ToDesk、Steam、部分游戏）：程序经 TUN 去海外的 UDP 被规则 ⑧ 拒绝（住宅不支持 UDP），程序自己直连的 UDP 被断网保护拦。把程序设为直连程序（或关掉断网保护）只恢复后者：它自己绑定物理网卡发出的连接可以通过，经 TUN 的海外 UDP 仍然不通。
- **管理员级恶意程序**不在防护范围内：拿到管理员权限的程序可以删掉过滤规则。放行内核是按程序路径匹配的，可选的 `harden_paths.ps1` 会收紧 Clash Verge 目录权限，防止普通进程替换被放行的 exe。
- 原需求里的 `isp.ac` DNS 泄漏 API 已失效（NXDOMAIN），验收 5 改用内核日志证据；端到端的 DNS 泄漏测试由托盘程序做，见 [`acceptance.md`](acceptance.md)。

更多审计过程中发现并修复的问题见 [`audit-findings.md`](audit-findings.md)（其中关于 Windows 防火墙的条目属于 0.4 及更早的版本）。
