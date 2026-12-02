# 原理详解

这篇是写给想**搞懂原理**的个人开发者的：每一层解决什么问题、为什么这样配、脚本按什么顺序改了什么、验收又是怎么证明的。读完你应该能自己排错，也能把方案改成你想要的样子。

- 只想部署：看 [`../README.md`](../README.md) 或把 [`../AI_DEPLOY.md`](../AI_DEPLOY.md) 交给 AI。
- 想一条条命令手敲：看 [`manual.md`](manual.md)。

---

## 1. 目标：什么叫“不漏”

一句话：**海外网站永远只能看到住宅 IP；任何故障都只能导致“断网”，不能导致“换成真实 IP 继续连”。**

拆成可验证的条件：

| 条件 | 对应层 | 对应验收 |
|---|---|---|
| 国内流量直连，海外流量只走住宅出口 | 分流规则 | 2、3、4、6 |
| DNS 查询不暴露（海外域名不经国内 DNS 解析） | DNS | 5 |
| 浏览器 WebRTC 不暴露本机网卡 IP | Chrome 策略 + 防火墙 | browserleaks 人工检查 |
| 出口节点挂了不会自动换成直连 | 分流规则（海外组无 DIRECT） | 9 |
| 代理内核 / TUN 挂了，普通程序无法用物理网卡上网 | 防火墙杀开关 | 10 |
| 杀开关被清掉能自己补回来、开机自动生效 | watchdog 计划任务 | 8 |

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
 │   ④ Windows 防火墙：出站默认 Block                                  │
 │      只放行：Mihomo/服务 exe、发往 Meta 的流量、loopback、LAN、DHCP    │
 └──────────────────────────────────────────────────────────────────┘
          │ 国内站看到：家宽 IP          │ 海外站看到：住宅 IP
```

四层各管一件事：①TUN 让所有程序的流量“进得来”；②DNS 保证域名解析不泄露；③规则决定“走哪儿”；④防火墙保证“出不去时就断”。前三层都是 Mihomo 的标准能力，第④层是本项目的核心。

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
- **⑧ UDP 规则**：“第一条命中生效”对 UDP 有例外。规则指向的代理不支持 UDP（住宅是 `udp: false`）时，Mihomo 跳过这条规则继续往下找，全部跳过后用 `DIRECT`（`tunnel/tunnel.go` 的 `match()`）。没有 ⑧ 的话，去海外的 UDP 会跳过 ① ⑤ ⑦，由内核用真实 IP 直连送出；内核是防火墙放行的，杀开关拦不住。实测海外 STUN 看到的是家宽 IP。所以 ⑤ 前面先拒掉命中海外名单的 UDP，`MATCH` 前面拒掉剩下的 UDP；国内 UDP 在中间的国内规则里已经直连了，不受影响。NTP（123 端口）放在最前面直连，否则 Windows 对时会失败、时钟慢慢跑偏。验收 12 检查这一项。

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

如果住宅服务商支持从你的网络直接连，可以不要跳板。只用住宅模板和链式代理模板只差三处，其余（规则、DNS、TUN、杀开关）完全一样：

- 住宅 SOCKS5 **没有** `dialer-proxy`，内核直接拨住宅服务器；
- 没有 `Jump` 组、跳板节点和 `Dead`；
- ③ 那条住宅服务器规则指向 `DIRECT`（`IP-CIDR,<RESIDENTIAL_IP>/32,DIRECT,no-resolve`）：AdsPower 这类程序自己连住宅时，和内核一样直接连过去。

链路是 `本机 → 住宅 SOCKS5 → 目标网站`。代价就是上一节说的：SOCKS5 握手（含账号密码）和目标域名会明文经过本地网络，住宅服务商看到的是你的真实 IP，跨境 SOCKS5 也更容易被干扰。杀开关不受影响：内核本来就在放行名单里，直接连住宅的流量也是内核发出的。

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
- **`strict-route`**：加严路由，防止流量绕过 TUN 走物理网卡。但它**拦不住**“程序主动把 socket 绑到 WLAN IP”的情况，Chrome WebRTC 就是这么做的，这也是第 6 节要加防火墙的原因之一。
- **`stack: mixed`**：TCP 用系统栈、UDP 用 gVisor，兼顾性能和兼容。

## 6. 杀开关（`scripts/killswitch_install.ps1`）

### 6.1 Windows 防火墙怎么判定

出站方向的判定顺序是：**显式 Block 规则 > 显式 Allow 规则 > 配置文件的默认动作**。所以：

- 默认出站改成 Block，没有任何 Allow 规则的程序就出不去了；
- 但**任何一条已有的出站 Allow 规则**都能让对应程序绕过默认 Block。普通 Windows 上有上百条（商店应用、svchost、各种安装包自己加的）。这就是“只改默认动作”不够的原因。

### 6.2 放行哪些（规则组 `ClashGuard`）

| 规则 | 为什么 |
|---|---|
| `ClashGuard Core ...` | 按程序路径放行 Mihomo 内核、服务、Clash Verge 主程序：它们要从物理网卡把代理流量发出去 |
| `ClashGuard TUN Meta` | 按网卡放行：普通程序发往 `Meta` 的流量允许（这些流量会进内核再出去）。TUN 消失后这条自然无效 |
| `ClashGuard Loopback` | `127.0.0.0/8`：程序连本机 `7897` 代理端口 |
| `ClashGuard LAN` | 局域网和 `100.64/10`：打印机、NAS、路由器管理页 |
| `ClashGuard DHCP` | `svchost` UDP 68→67：不放行就拿不到 IP |

于是：TUN 正常时，普通程序的流量走 `Meta`，放行；TUN 挂了，默认路由回落到 WLAN，普通程序的包要从 WLAN 出去，**没有任何 Allow 命中，被默认 Block 拦掉**。Chrome WebRTC 绑在 WLAN 上的 UDP 也是一样的结果。

### 6.3 安装顺序（每一步都保证“此刻不会断网”）

```
preflight：Meta Up、默认路由经 Meta、服务 Running、内核存在、7897 监听、经 TUN 能拿到 204
  │
  1. 复制 watchdog/off/restore/acceptance 到 C:\Program Files\ClashGuard（只有管理员能改）
  2. 快照原始防火墙配置 → firewall-original.json（已存在就绝不覆盖）
  3. 记录所有已启用的出站 Allow → firewall-allow-original.json（与旧记录合并）
  4. 记录并停止 SharedAccess / SSDPSRV / upnphost / fdPHost → firewall-services-original.json
     （这些服务会在 ActiveStore 里动态生成 Allow 规则，只能靠停服务让它们消失）
  5. 先加新的 ClashGuard 放行规则，再删旧的 ClashGuard 规则
  6. 禁用第 3 步记录的 Allow（默认存储 + ActiveStore 双写），并断言已无任何外部 Allow
  7. 最后一步才设三个配置文件 Enabled + 默认出站/入站 Block
  8. 验证：TUN 直连 204、经 7897 代理 204、规则数 ≥5、三个配置文件都是 Block
  9. 注册 watchdog 计划任务，删除 off.flag
  └─ 第 7 步之后任何一步失败 → 自动调用 off.ps1 回滚
```

### 6.4 关闭顺序（`killswitch_off.ps1`）

关闭要**反过来**：

1. 写 `off.flag`、停掉 watchdog（不然它会在你关的时候把 Block 补回去）；
2. **先**把配置文件恢复成原始默认动作（来自 `firewall-original.json`）；
3. 重新启用原来的 Allow 规则、恢复服务；
4. 验证能上网；
5. **最后**才删 `ClashGuard` 规则。

如果先删规则再恢复配置文件，中间会有一段“默认 Block + 零放行”，直接断网；万一恢复配置文件那一步又报错（PowerShell 5.1 的 GpoBoolean 坑），就再也连不上了。

## 7. watchdog（`killswitch_watchdog.ps1`）

两个 SYSTEM 计划任务运行同一个脚本：`ClashGuard`（开机 + 每 1 分钟）和 `ClashGuardRepair`（开机 + 每 5 分钟，作为备份）。每次运行：

1. 有 `off.flag` → 什么都不做（用户主动关闭了）。
2. 补齐/启用所有 `ClashGuard` 放行规则（先放行，再动默认动作）。
3. 把又被启用的原有 Allow 重新禁用；安装之后**新出现**的 Allow 也禁用，并追加记录，方便 off 时恢复。
4. 确保那几个动态 Allow 服务仍是停止状态。
5. 三个配置文件强制 Enabled + Block。
6. 两个计划任务互相检查，被删就重建。

两个任务可能同时跑，日志写入用命名互斥锁串行化。

## 8. 部署链路（`scripts/deploy.ps1`）

```
deploy.ps1（管理员）
 ├─ 0. cutover.ps1      TUN 没起来或 Clash Verge 配置不对时：停 v2rayN/sing-box、记录并清除系统代理、
 │                      修 config.yaml/dns_config.yaml、重启 Clash Verge、等 TUN 和 204；失败则恢复原客户端
 ├─ 1. preflight        Meta Up、服务 Running、7897 监听、204
 ├─ 2. create_clash_guard_backup.ps1
 │                      备份 v2rayN/Clash Verge 配置、防火墙、服务、系统代理、Chrome 策略到
 │                      %USERPROFILE%\clash-guard-backup\deploy-<时间>\，并生成该备份专用的 restore.ps1；
 │                      首次备份路径写入 C:\Program Files\ClashGuard\backup-path.txt
 ├─ 2b. Chrome 策略     HKLM\SOFTWARE\Policies\Google\Chrome\WebRtcIPHandling = disable_non_proxied_udp
 ├─ 3. killswitch_install.ps1   见第 6 节
 └─ 4. acceptance.ps1   验收 1-8、12
```

任何一步失败都会 `exit 1` 并在 `deploy.log` 写 `FAIL:` 原因；杀开关自己的失败会自动回滚。

## 9. 回滚与状态文件

| 文件 | 写入者 | 用途 |
|---|---|---|
| `C:\Program Files\ClashGuard\firewall-original.json` | install（只写一次） | 原始三个配置文件的 Enabled/默认动作 |
| `...\firewall-allow-original.json` | install、watchdog（追加） | 被禁用的 Allow 规则名单 |
| `...\firewall-services-original.json` | install（只写一次） | 被停服务的原始状态 |
| `...\backup-path.txt` | deploy（只写一次） | 部署前的备份目录，`restore.ps1` 默认用它 |
| `...\off.flag` | off | 存在时 watchdog 不工作 |
| `%USERPROFILE%\clash-guard-backup\deploy-<时间>\` | backup | 客户端配置 + `state.json` + 专用 `restore.ps1` |

“只写一次”是刻意的：重复部署时机器已经处于 Block 状态，如果重新快照，就会把“已加固”当成“原始状态”，以后再也回不去了。

- `off.ps1`：只撤销杀开关（防火墙、服务、计划任务），Clash Verge 照常用。
- `restore.ps1`：在 off 的基础上，恢复客户端配置和系统代理；本机原来有 v2rayN 就切回 v2rayN，没有就保留 Clash Verge。

## 10. 验收是怎么“证明”的

`acceptance.ps1` 全程用**普通权限** + `curl.exe --noproxy '*'`（不走任何代理环境变量，模拟最普通的程序），并且通过 Clash Verge 内核的命名管道 `\\.\pipe\verge-mihomo-*` 订阅实时日志，抓取每个请求实际命中的 `规则 → 出口链`。所以它不只看“返回了什么 IP”，还看“内核确实把它分到了哪个出口”：

- 3：`www.baidu.com` 命中国内名单 → `DIRECT`，且 myip 显示中国。
- 4：ipify / ipinfo / httpbin 三个独立来源看到同一个 IP，国家不是 CN/HK/MO。
- 5：fake-ip 生效、没有 AAAA、DoH 连接本身走海外出口。
- 6：直接请求 IP `1.1.1.1`（不经 DNS）也命中 `MATCH → Overseas`，说明 TUN 接管了纯 IP 流量。
- 12：UDP 用 STUN 测（`scripts/stun.ps1`）。国内 STUN 作对照，拿到真实 IP；海外 STUN 按域名、按真实 IP、绑物理网卡绕 TUN、走 IPv6 各发一次，只能没有回应或看到住宅 IP。3-6 都是 TCP，测不出 ⑧ 那种 UDP 直连。

`disruptive.ps1` 用**真故障**验证：通过内核 API 把 `Jump` 切到 `Dead`（9；只用住宅没有跳板，改成临时加一条出站 Block 规则挡住住宅服务器地址——Block 优先于内核的 Allow——测完删掉）、`Stop-Service clash_verge_service` 让 TUN 消失（10）、杀掉 GUI 进程（11），每次都测完立刻恢复并等到 204。

## 11. 已知局限

- **局域网放行**：同一局域网里如果有别的设备做代理/网关，程序仍可经它出去。这是为了打印机、NAS 等可用而做的取舍。
- **WebRTC 策略只写了 Chrome**。Edge、Firefox 没有设策略：它们绑定 WLAN 的 UDP 会被防火墙拦掉，走 TUN 去海外 STUN 的 UDP 被规则 ⑧ 拒绝。去国内 STUN 的 UDP 按规则直连，国内 STUN 看到的是真实 IP；网页如果指定国内 STUN 服务器，就能通过这些浏览器的 WebRTC 拿到它。Chrome 有策略，不受影响。
- **UDP 应用**（ToDesk、Steam、部分游戏）：海外 UDP 被规则 ⑧ 拒绝（住宅不支持 UDP），程序自己直连的 UDP 被杀开关拦；关掉杀开关只恢复后者，海外 UDP 仍然不通。
- **管理员级恶意程序**不在防护范围内：能拿到管理员的程序可以直接改防火墙。可选的 `harden_paths.ps1` 会收紧 Clash Verge 目录权限，防止普通进程替换被放行的 exe（放行规则是按程序路径匹配的）。
- 原需求里的 `isp.ac` DNS 泄漏 API 已失效（NXDOMAIN），验收 5 改用内核日志证据，见 [`acceptance.md`](acceptance.md)。

更多审计过程中发现并修复的问题见 [`audit-findings.md`](audit-findings.md)。
