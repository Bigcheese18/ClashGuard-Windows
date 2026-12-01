# 验收

`scripts/acceptance.ps1` 默认跑 1-8；`-Disruptive` 跑 9-11。`-Mode chain|direct` 让测试 2 核对连接方式（默认 `auto`：两种都接受，日志里写 `mode=chain|direct`）。

| # | 项目 | 期望 |
|---|---|---|
| 1 | 规则模式/TUN/自启/IPv6 off/strict-route/mixed/hijack | PASS |
| 2 | 最后规则 `MATCH` 指向唯一海外组；组内只有住宅 SOCKS5（可以有几个，此时组必须是 `select`、连法一致）；无 DIRECT；链式代理有 `dialer-proxy`，直连没有。组里还可以有住宅所经过的跳板组（管理节点的「只用跳板」选项），但当前选中它时判失败（海外流量没经过住宅） | PASS |
| 3 | 国内直连，myip 显示中国；核心日志 `loyalsoldier-direct -> DIRECT` | PASS |
| 4 | ipify/ipinfo/httpbin 三源一致，country 不是 CN/HK/MO；核心日志 `DomainSuffix(claude.ai) -> 海外出口` | PASS |
| 5 | fake-ip/无 AAAA/DoH；DoH 查询的连接日志走海外出口 | PASS |
| 6 | 1.1.1.1 trace 出口=住宅，loc 不是 CN；核心日志 `Match -> 海外出口` | PASS |
| 7 | 安装段无 FAIL，off.flag 不存在 | PASS |
| 8 | profiles Enabled+Block、规则 Enabled、watchdog 运行、已有 Allow=0 | PASS |
| 9 | 死节点：claude/ipify 失败、baidu 200、无 DIRECT 回退 | PASS |
| 10 | 关 TUN：普通 curl exit 7/28 被 Block | PASS |
| 11 | 退 GUI：服务核心/TUN 仍在，流量仍代理，不是泄露 | PASS（无泄露） |

## 自动跑 9-11

`scripts/disruptive.ps1` 会自己完成三项，不需要点 Clash Verge：

- 11：退出 GUI（服务模式下核心/TUN 保留）→ 204；自动重开 GUI。
- 9：自动识别模式。链式代理：通过核心 API 把跳板组切到死节点（`Dead`/`死节点`）→ claude/ipify 失败、baidu 200 → 自动切回。直连：没有跳板可切，临时加一条出站 Block 规则（组 `ClashGuardTest`）挡住住宅服务器地址，模拟住宅挂掉 → 同样检查 → 删规则。住宅是域名时用 223.5.5.5 解析真实 IP（TUN 下系统 DNS 返回的是 fake-ip）；日志只写地址个数，不写 IP。
- 10：停止 `clash_verge_service` → `Meta` 消失、普通 curl exit 7/28 → 自动启动服务并等 204。

9/10 会短暂断网，脚本每步都会自动恢复；加 `-Only 9|10|11` 单独跑，日志在 `scripts/disruptive.log`。组名会自动识别（住宅 `dialer-proxy` 指向的组，或 `跳板`/`Jump`；死节点 `死节点`/`Dead`），其他名字用 `-JumpGroup <组> -DeadNode <节点>`；`config/guard.example.yaml` 已自带 `Dead`（`127.0.0.1:1`）。10 需要管理员权限（要 Stop-Service），直连模式的 9 也要（要加防火墙规则），链式代理的 9 和 11 普通权限即可。脚本被中途打断时，直连模式的 Block 规则会在下次跑 9 时先清掉；也可以手动清：`Get-NetFirewallRule -Group ClashGuardTest | Remove-NetFirewallRule`。

## 说明

- 判断有没有漏：国内站（百度、B 站、`ippure.com`）显示国内 IP 是正常的；海外站才应该显示美国住宅 IP。推荐用 https://ipsuper.com 看 IP 类型（原生/家宽）、归属地和 WebRTC；旧标签页可能缓存 IP，用无痕窗口或硬刷新。
- 测试 3/4/5/6 会从 Clash Verge 核心的命名管道 `/logs` 抓取 `match 规则 using 出口` 行并写进 `acceptance.log`；管道不可用时显示 `log=n/a`，不判失败。
- 原清单里的 `https://isp.ac/dns-leak-test` 已失效：`isp.ac` 解析为 NXDOMAIN（域名不存在），无法调用。DNS 侧改用“DoH 查询的连接必须走海外出口”的核心日志证据；这个核心版本即使 debug 级别也不记录逐域名 DNS 查询。
- 出口检查：Clash Verge 首页「IP 信息」最直接（通过代理查询）；ipsuper 首页的搜索框可能记住上次查询的值，不代表当前出口，用无痕窗口或点 × 清空；`https://cf.ipsuper.com/cdn-cgi/trace` 可看站点后端实际看到的 `ip=` / `loc=`。
- 测试 9 手动做（`acceptance.ps1 -Disruptive`）时，需要你在 Clash Verge 里把跳板组（`跳板`/`Jump`）切到死节点（示例 profile 里的 `Dead`），测完切回。直连模式没有跳板组，`acceptance.ps1 -Disruptive` 会把 9 标成 SKIP，改用管理员跑 `scripts/disruptive.ps1 -Only 9`。
- 测试 10 需要你关掉 TUN；关掉后普通程序“没网”就是杀开关生效。
- 测试 11 在服务模式下退 GUI 不会停核心/TUN；流量仍走代理（204），不是泄露。真正验证“核心/TUN 挂了会不会漏”的是测试 10。
- 测试 8 的 task 检查在普通用户下可能读不到 SYSTEM 任务（`C:\Windows\System32\Tasks\ClashGuard` Access denied）；脚本用 5 分钟内的 `watchdog.log` 作为证据。
