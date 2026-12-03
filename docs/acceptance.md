# 验收

托盘程序左栏的「验收」页可以直接运行两组验收，并逐项显示最近一次的结果；下面是脚本本身的说明。

界面上按组重新编号：**普通验收 1-9** 对应脚本的 1-8 和 12（不断网），**破坏性验收 1-3** 对应脚本的 9、10、11（会短暂断网）。脚本、日志和诊断包仍使用 1-12 的编号，本文也按脚本编号说明。

`scripts/acceptance.ps1` 默认跑 1-8 和 12；`-Disruptive` 再跑 9-11。`-Mode chain|direct|jump` 让测试 2 核对连接方式（默认 `auto`：都接受，日志里写 `mode=chain|direct|jump`）。

| # | 项目 | 期望 |
|---|---|---|
| 1 | 规则模式/TUN/自启/IPv6 off/strict-route/mixed/hijack | PASS |
| 2 | 最后规则 `MATCH` 指向唯一海外组；组内只有住宅 SOCKS5（可以有几个，此时组必须是 `select`、连法一致）；无 DIRECT；链式代理有 `dialer-proxy`，只用住宅没有。组里还可以有住宅所经过的跳板组（管理节点的「直连」选项）；用「直连」部署的配置组里只有跳板组（里面要有验收 9 用的 `Dead` 节点）。正在用直连时照样通过，详情里注明网站看到的是跳板的 IP | PASS |
| 3 | 国内直连，myip 显示中国；核心日志 `loyalsoldier-direct -> DIRECT` | PASS |
| 4 | ipify/ipinfo/httpbin 三源一致，country 不是 CN/HK/MO；核心日志 `DomainSuffix(claude.ai) -> 海外出口` | PASS |
| 5 | fake-ip/无 AAAA/DoH；DoH 查询的连接日志走海外出口 | PASS |
| 6 | 1.1.1.1 trace 出口=住宅，loc 不是 CN；核心日志 `Match -> 海外出口` | PASS |
| 7 | 安装段无 FAIL，off.flag 不存在 | PASS |
| 8 | ClashGuard 的 WFP 过滤规则全部就位（含开机副本；设置了直连程序时，直连放行规则和它的开机副本条数一致）；绑定物理网卡、绕过 TUN 的连接被过滤规则拒绝；两个自愈任务都在。旧版防火墙方案留下的规则只记录条数 | PASS |
| 12 | 海外 UDP：国内 STUN（对照）有回应；海外 STUN 按域名、按真实 IP、绑物理网卡、IPv6 都没回应或只看到住宅 IP；Chrome、Edge 的 WebRTC 策略和 Firefox 的 relay_only 设置就位 | PASS |
| 9 | 死节点：claude/ipify 失败、baidu 200、无 DIRECT 回退 | PASS |
| 10 | 停代理服务（TUN 消失）：普通 curl 被拦（exit 6/7/28） | PASS |
| 11 | 退 GUI：服务核心/TUN 仍在，流量仍代理，不是泄露 | PASS（无泄露） |

界面编号对照：普通验收 1-8 = 脚本 1-8，普通验收 9 = 脚本 12；破坏性验收 1、2、3 = 脚本 9、10、11。

## 自动跑 9-11

`scripts/disruptive.ps1` 会自己完成三项，不需要点 Clash Verge：

- 11：退出 GUI（服务模式下核心/TUN 保留）→ 204；自动重开 GUI。
- 9：自动识别模式。链式代理：通过核心 API 把跳板组切到死节点（`Dead`/`死节点`）→ claude/ipify 失败、baidu 200 → 自动切回。只用住宅：没有跳板可切，在脚本自己的临时 WFP 会话里加一条过滤规则挡住住宅服务器地址，模拟住宅挂掉 → 同样检查 → 删除（脚本退出时会话结束，规则也随之消失）。住宅是域名时用 223.5.5.5 解析真实 IP（TUN 下系统 DNS 返回的是 fake-ip）；日志只写地址个数，不写 IP。
- 10：停止 `clash_verge_service` → `Meta` 消失、普通 curl exit 7/28 → 自动启动服务并等 204。

9/10 会短暂断网，脚本每步都会自动恢复；加 `-Only 9|10|11` 单独跑，日志在 `scripts/disruptive.log`。组名会自动识别（住宅 `dialer-proxy` 指向的组，或 `跳板`/`Jump`；死节点 `死节点`/`Dead`），其他名字用 `-JumpGroup <组> -DeadNode <节点>`；`config/guard.example.yaml` 已自带 `Dead`（`127.0.0.1:1`）。10 需要管理员权限（要 Stop-Service），只用住宅的 9 也要（要加 WFP 过滤规则），链式代理的 9 和 11 普通权限即可。旧版本留下的防火墙测试规则（组 `ClashGuardTest`）会在跑 9 时先清掉。

## 测试 12：海外 UDP 不漏真实 IP

`acceptance.ps1` 在 8 之后、9-11 之前跑，用 `scripts/stun.ps1` 发 STUN Binding 请求（RFC 5389）。STUN 服务器回报它看到的公网地址，浏览器的 WebRTC 就是这样拿到地址交给网页的。

- **对照**：国内 STUN（`stun.miwifi.com`、`stun.qq.com`、`stun.chat.bilibili.com`，按规则直连）。有回应说明 UDP 探测本身能用，回应里的地址就是真实 IP（和测试 3 的 myip 一起作为“真实 IP”集合）。
- **海外，按域名**（`stun.l.google.com:19302`、`stun.cloudflare.com:3478`，系统解析拿到 fake-ip，和浏览器一样）。
- **海外，按真实 IP**：用 DoH（经海外出口）查到 Cloudflare STUN 的真实地址再发，走规则里的 IP 匹配。
- **绕 TUN**：同一个真实地址，socket 绑定物理网卡的 IPv4 并设 `IP_UNICAST_IF`，模拟程序绕过 TUN；断网保护在时应该超时或被拒。
- **IPv6**：网卡有公网 IPv6（2000::/3）时，直接用 IPv6 发给 Google STUN 的真实 AAAA 地址；TUN 只管 IPv4，所以必须没有回应。没有公网 IPv6 时记 `ipv6=no-ipv6`。
- **浏览器设置**（`deploy.ps1` 通过 `scripts/browsers.ps1` 写入）：
  - Chrome：`HKLM\SOFTWARE\Policies\Google\Chrome\WebRtcIPHandling` 必须是 `disable_non_proxied_udp`；
  - Edge：`HKLM\SOFTWARE\Policies\Microsoft\Edge\WebRtcLocalhostIpHandling` 必须是 `disable_non_proxied_udp`；
  - Firefox：没有管 WebRTC 的企业策略，所以在当前用户每个配置文件（`%APPDATA%\Mozilla\Firefox\profiles.ini` 里列出的）的 `user.js` 中写 `user_pref("media.peerconnection.ice.relay_only", true);`，所有配置文件都要有。没有装 Firefox 时这一条不计。

判定：任何一个海外探测回应里的地址属于“真实 IP”集合、或者和测试 4 的住宅 IP 不同 → FAIL；IPv6 有回应 → FAIL；任何一个浏览器设置不对 → FAIL。连国内对照都没有一个回应、海外也都没回应 → SKIP（无法判断，不当成通过）。其余 PASS：海外 UDP 没回应（被规则拒绝）或只看到住宅 IP。

为什么需要这一项：住宅 SOCKS5 是 `udp: false`。mihomo 匹配规则时，规则指向的代理不支持 UDP 就跳过这条规则，全部跳过后用 `DIRECT`；内核本身是断网保护放行的，所以测试 1-8 全过的机器上，QUIC（HTTP/3）、WebRTC 也会用真实 IP 连海外网站。模板里的三条规则（`AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT`、`AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT`、`MATCH` 前的 `NETWORK,UDP,REJECT`）把去海外的 UDP 改成拒绝。旧配置 FAIL 时打开托盘的「管理节点」，它会自动补上这三条，点「保存并生效」。

托盘程序也会做同样的检查（只有按域名的国内对照和海外两项，最多 5 分钟一次，点「立即检查」马上查），结果在主界面「断网保护」卡片的「防泄漏 · WebRTC」一行；漏了会把整体状态变成红色的“检测到泄漏”。

## 托盘的 DNS 泄漏检测

除了测试 5，托盘程序每 30 分钟做一次端到端的 DNS 泄漏测试，结果在「防泄漏 · DNS」一行：

- 向 [bash.ws](https://bash.ws) 申请一个一次性 ID，经 TUN 访问几个 `<n>.<ID>.bash.ws`（和普通程序一样走 fake-ip、按规则交给代理），再取回 bash.ws 的权威 DNS 记录到的解析服务器列表。
- 解析服务器里有中国大陆的 → 判为泄漏（整体状态变红）；和出口不在同一个国家 → 提示（部分网站会据此判断用了代理）；正常情况下解析发生在出口一侧，服务器和出口同属一个国家。
- 同时用一个随机域名查本机 DNS：返回 `198.18.0.0/15` 里的地址，说明查询被 Clash 接管（fake-ip），没有直接发给运营商的 DNS。
- bash.ws 只看到海外出口的 IP（和任何网站看到的一样）。出口变化、泄漏或测试失败时会更快重查。

## 说明

- 判断有没有漏：国内站（百度、B 站、`ippure.com`）显示国内 IP 是正常的；海外站才应该显示美国住宅 IP。推荐用 https://ipsuper.com 看 IP 类型（原生/家宽）、归属地和 WebRTC；旧标签页可能缓存 IP，用无痕窗口或硬刷新。
- 测试 3/4/5/6 会从 Clash Verge 核心的命名管道 `/logs` 抓取 `match 规则 using 出口` 行并写进 `acceptance.log`；管道不可用时显示 `log=n/a`，不判失败。
- 原清单里的 `https://isp.ac/dns-leak-test` 已失效：`isp.ac` 解析为 NXDOMAIN（域名不存在），无法调用。DNS 侧改用“DoH 查询的连接必须走海外出口”的核心日志证据；这个核心版本即使 debug 级别也不记录逐域名 DNS 查询。
- 出口检查：Clash Verge 首页「IP 信息」最直接（通过代理查询）；ipsuper 首页的搜索框可能记住上次查询的值，不代表当前出口，用无痕窗口或点 × 清空；`https://cf.ipsuper.com/cdn-cgi/trace` 可看站点后端实际看到的 `ip=` / `loc=`。
- 测试 9 手动做（`acceptance.ps1 -Disruptive`）时，需要你在 Clash Verge 里把跳板组（`跳板`/`Jump`）切到死节点（示例 profile 里的 `Dead`），测完切回。只用住宅没有跳板组，`acceptance.ps1 -Disruptive` 会把 9 标成 SKIP，改用管理员跑 `scripts/disruptive.ps1 -Only 9`。
- 测试 10 需要你关掉 TUN；关掉后普通程序“没网”就是断网保护生效。
- 测试 11 在服务模式下退 GUI 不会停核心/TUN；流量仍走代理（204），不是泄露。真正验证“核心/TUN 挂了会不会漏”的是测试 10。
- 测试 8 的 task 检查在普通用户下可能读不到 SYSTEM 任务（`C:\Windows\System32\Tasks\ClashGuard` Access denied）；脚本用 5 分钟内的 `watchdog.log` 作为证据。
