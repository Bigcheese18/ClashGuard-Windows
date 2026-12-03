# 手动操作版

不使用托盘程序、逐步手动部署时参考。按顺序做，别跳步；第 5 步会开始拦截代理以外的流量，开始前先确认第 4 步经 TUN 能拿到 204。

## 0. 备份

```powershell
$b = '<BACKUP_DIR>'
New-Item -ItemType Directory -Path $b -Force | Out-Null
Copy-Item '<V2RAYN_DIR>\guiConfigs' "$b\v2rayN-guiConfigs" -Recurse -Force
Copy-Item '<V2RAYN_DIR>\binConfigs' "$b\v2rayN-binConfigs" -Recurse -Force
Copy-Item "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev" "$b\clash-verge" -Recurse -Force
```

## 1. 修 WebRTC

```powershell
New-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name WebRtcIPHandling -Value disable_non_proxied_udp
New-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Name WebRtcLocalhostIpHandling -Value disable_non_proxied_udp
```

Firefox 没有对应的策略：在每个配置文件夹（`about:profiles` 里的「根目录」）的 `user.js` 末尾加一行：

```js
user_pref("media.peerconnection.ice.relay_only", true);
```

重启浏览器，开 browserleaks 看 WebRTC 的 Public IP 不再是真实 IP。

## 2. Clash Verge + 服务模式 + TUN

- 装 Clash Verge Rev。
- Settings → 虚拟网卡模式（齿轮/警告三角），装服务。

![TUN 模式需要系统服务：点“安装服务”](images/clash-verge-install-service.png)

- 打开 TUN。

![设置 → 虚拟网卡模式（已开启）](images/clash-verge-tun-switch.png)

- 确认 `Get-NetAdapter -Name Meta` 是 Up，`Get-NetTCPConnection -LocalPort 7897 -State Listen` 有监听。
- **注意**：Clash Verge 的 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\config.yaml` 和 `dns_config.yaml` 会覆盖 profile。要确认里面有 `ipv6: false`、`tun.strict-route: true`、`tun.stack: mixed`、`tun.dns-mode: hijack`、`dns.ipv6: false`；`deploy.ps1` 会自动改，手动做就自己改。

## 3. 放 profile

链式代理用 `config/guard.example.yaml`，只用住宅用 `config/guard.direct.example.yaml`，替换所有 `<...>`：

- `proxies`：跳板节点、住宅 SOCKS5（`udp: false`、`dialer-proxy: Jump`）。只用住宅没有跳板节点，住宅也不写 `dialer-proxy`。
- 如果本机有程序（AdsPower 等指纹浏览器）直接连住宅 SOCKS5，规则里要给住宅服务器地址加一条 `IP-CIDR,<住宅IP>/32,跳板,no-resolve`（只用住宅是 `DIRECT`；域名则用 `DOMAIN-SUFFIX`），否则这条连接会被 `MATCH` 送回住宅自己，握手失败。
- `proxy-groups`：`Jump`（select，只用住宅没有；里面留一个 `Dead` 死节点给验收 9 用，平时别选它）、`Overseas`（select，**只放住宅**；可以放几个住宅，一次只用一个）。
- `rules`：Claude 域名 → Overseas；私有/局域网 → DIRECT；`AND,((NETWORK,UDP),(DST-PORT,123)),DIRECT`（对时）、`AND,((NETWORK,UDP),(GEOSITE,geolocation-!cn)),REJECT`；`GEOSITE,geolocation-!cn` → Overseas；`GEOSITE,cn`/`GEOIP,CN` → DIRECT；`NETWORK,UDP,REJECT`；最后 `MATCH,Overseas`。**不要有 DIRECT 回退**。三条 UDP 规则不能省：住宅是 `udp: false`，Mihomo 会跳过指向它的规则，最后把海外 UDP 用 `DIRECT` 送出（见 `docs/architecture.md` 第 3 节）。
- `dns`：fake-ip；`nameserver` 用 `https://1.1.1.1/dns-query#Overseas`；`proxy-server-nameserver` 用国内 DNS；`fake-ip-filter` 加 `geosite:cn`/`geosite:private`。
- `tun`：`stack: mixed`、`strict-route: true`、`dns-mode: hijack`；`ipv6: false`。

## 4. 切 v2rayN → Clash

```powershell
Get-Process v2rayN -ErrorAction SilentlyContinue | Stop-Process -Force
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
Set-ItemProperty $is -Name ProxyEnable -Value 0
Set-ItemProperty $is -Name ProxyServer -Value ''
Set-ItemProperty $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy
```

在 Clash Verge 里打开 TUN，等 `Meta` Up，然后：

```powershell
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

## 5. 断网保护

断网保护是 Windows 筛选平台（WFP）里的一组过滤规则（设计见 `docs/architecture.md` 第 6 节）。Windows 没有现成的命令能写这类规则，所以这一步用仓库里的脚本完成：它把 `scripts/wfp.cs` 当场编译，在一个事务里写入全部规则，再验证代理仍然可用、绕过 TUN 的连接被拒绝，任何一步失败都会把规则全部撤掉。

### 5.1 安装

管理员 PowerShell，在仓库根目录：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\killswitch_install.ps1
```

它要求 `Meta` 是 Up、默认路由经过 `Meta`、`clash_verge_service` 在运行、7897 在监听、经 TUN 能拿到 204。日志在 `C:\Program Files\ClashGuard\killswitch-install.log`，最后一行应为 `killswitch install OK`。安装同时会把 `watchdog.ps1`、`off.ps1`、`restore.ps1`、`acceptance.ps1` 和 `wfp.cs` 复制到 `C:\Program Files\ClashGuard\`，并注册两个自愈任务。

Clash Verge 不在 `C:\Program Files\Clash Verge` 时，加 `-ClashVergeDir <安装目录>`。

### 5.2 验证

```powershell
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
curl.exe -x http://127.0.0.1:7897 -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204

# 规则状态（普通权限即可）：On=True，Filters 和 BootFilters 都等于 Slots
Add-Type -Path 'C:\Program Files\ClashGuard\wfp.cs'
[ClashGuardWfp.Guard]::Read()
```

前两个都应该是 204。

### 5.3 自愈任务（两个，SYSTEM）

安装脚本会注册它们，这里列出来便于核对：

| 任务 | 触发 | 作用 |
|---|---|---|
| `ClashGuard` | 开机、每 1 分钟 | 运行 `C:\Program Files\ClashGuard\watchdog.ps1`：规则缺失、被禁用或与本机不符时整体重写，另一个任务被删时重建 |
| `ClashGuardRepair` | 开机、每 5 分钟 | 同一个脚本，作为备份 |

`C:\Program Files\ClashGuard\off.flag` 存在时，两个任务什么都不做。

### 5.4 关闭

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"
```

它先写 `off.flag`、结束并删除两个自愈任务，再删除全部过滤规则。脚本无法运行时的办法见 `docs/emergency.md`。

## 6. 验收

跑 `scripts/acceptance.ps1`；9-11 可以用 `scripts/disruptive.ps1` 自动跑（9/10 会短暂断网，脚本每步自动恢复）。判定方法见 `docs/acceptance.md`。

## 7. 最容易踩的坑

1. Clash Verge 的 `config.yaml`、`dns_config.yaml` 和「DNS 覆写」开关会覆盖 profile 里的 IPv6、TUN、DNS 设置。手动部署后务必按第 2 节核对，否则 IPv6 或 DNS 可能绕过代理。
2. 关闭断网保护要用 `off.ps1`（或托盘的开关）：只删计划任务不删规则会一直断网；只删规则不写 `off.flag`、不删任务，一分钟内又会被自愈任务补回来。
3. 含中文的 PowerShell 脚本在 5.1 里必须存成 UTF-8 BOM，否则按 ANSI 读取，`中国`、`跳板` 等会变成乱码，规则匹配全部失效。

## 8. 加跳板 / 换住宅 IP

下面是链式代理模式的写法。只用住宅没有跳板：8.3 不适用；8.4 里新住宅不写 `dialer-proxy`，给 AdsPower 用的那条规则指向 `DIRECT` 而不是 `跳板`。想不连住宅、只走跳板出去（直连：本机 → 跳板 → 网站），最省事的是托盘「管理节点」最上面的「出口方式」：选「直连」再点「保存并生效」即可，选「链式代理」再保存就切回去，不用重新粘贴链接；用哪个跳板还是在「跳板节点」里选。它的写法是把跳板组本身也放进 `Overseas`（海外出口）组，例如 `proxies: [ResidentialSOCKS5, Jump]`，海外出口组必须是 `select`；在 Clash Verge「代理」页把海外出口组选成 `Jump` 也一样。第一次点「直连」时管理节点会先把 `Jump` 加进组里，保存时会校验、备份、重启 Clash Verge 并检查外网。只用住宅部署的配置没有跳板组，粘贴一个跳板链接点「改成链式代理」就改成链式代理。手动改的话：只用住宅 → 链式代理，按 `config/guard.example.yaml` 加跳板节点、`Jump` 组（含 `Dead`），给住宅加 `dialer-proxy`，住宅地址规则从 `DIRECT` 改成 `Jump`；反过来就是删掉这些。

`guard` 是本地 profile，没有远程订阅更新，直接改它不会被冲掉。两种改法：

### 8.1 在 Clash Verge 里改（推荐）

1. 「订阅」页 → 鼠标移到 `guard` 卡片 → 点编辑（铅笔/文件图标），或右键 → 编辑。
2. 按下面改 YAML，保存后点一下 `guard` 卡片应用（或右键 → 使用）。重载会断几秒。

### 8.2 直接改文件

```
%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles\guard.yaml
```

改完同样在「订阅」页点一下卡片重新载入。改前先复制一份备份。

### 8.3 加一个跳板节点

```yaml
proxies:
  - name: "新跳板-1"
    type: hysteria2
    server: "<HOST>"
    port: <PORT>
    password: "<PASSWORD>"
    sni: "<SNI>"
    skip-cert-verify: false
```

加进 `跳板` 组：

```yaml
  - name: "跳板"
    type: select
    proxies:
      - "<JUMP_NODE_1>"
      - "<JUMP_NODE_2>"
      - "<DEAD_NODE>"
      - "新跳板-1"
```

英文模板里组名是 `Jump` / `Overseas`；按你 profile 里的实际名字替换。

住宅的 `dialer-proxy: 跳板` 指向的是这个组，所以你在「代理」页把 `跳板` 切到新节点，住宅出口会自动跟着走。

### 8.4 加第二个住宅 IP

最省事的是托盘「管理节点」：在「住宅出口」粘贴 `host:端口:用户名:密码`，点「添加为新出口」→「保存并生效」，以后选中一个点「用这个」，再点「保存并生效」就切过去。下面是手动改法。

```yaml
  - name: "住宅2"
    type: socks5
    server: "<RESIDENTIAL2_HOST>"
    port: <PORT>
    username: "<USER>"
    password: "<PASS>"
    udp: false
    dialer-proxy: "跳板"
```

- **当主出口**：把 `住宅2` 加进 `海外出口` 组（和 `住宅SOCKS5` 放在一起），并给它的地址加一条走 `跳板` 的规则（见下一条）。组里可以有几个住宅，一次只用一个：在 Clash Verge「代理」页的 `海外出口` 组里选，或用「管理节点」的「用这个」+「保存并生效」（会顺便断开还在走旧住宅的连接）。几条规矩：
  - 组的类型必须是 `select`。不要用 `url-test` / `fallback` / `load-balance`，它们会自己换住宅，IP 跟着变。
  - 组里只放住宅 SOCKS5，不放 `DIRECT`、机场节点或别的组。
  - 每个住宅的 `dialer-proxy` 都一样（链式代理都是 `跳板`；只用住宅都不写）。
  - 验收测试 2 会检查这几条。
- **只给 AdsPower 等直接连住宅的程序用**：不用放进 `海外出口`，但要在 `rules:` 加一条，放在现有住宅 IP 规则后面：

  ```yaml
  - IP-CIDR,<RESIDENTIAL2_IP>/32,跳板,no-resolve
  ```

  如果服务商给的是域名，用 `DOMAIN-SUFFIX,<域名>,跳板`。

### 8.5 验证

```powershell
curl.exe --noproxy '*' -s https://ipinfo.io/ip
```

显示的是你选中的住宅出口就对了；AdsPower 重新打开环境，代理检测应该过。

### 8.6 关于「全局扩展覆写配置 Merge」

`guard` 是本地 profile，直接改它是安全的。Merge 主要给远程订阅用（订阅更新会冲掉 profile 里的改动，用 Merge 保住）；加节点不需要用它。

### 8.7 注意

- 改前备份 `guard.yaml`；带凭据的 profile 不要提交到 git。
- 新住宅服务器地址必须加走 `跳板` 的规则，否则 AdsPower 这类直接连住宅的连接会绕回住宅自己。
- 改完在「订阅」页点卡片重载；会断几秒，等 `Meta` 回来、`curl` 204 即可。
