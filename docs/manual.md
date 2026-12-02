# 手动操作版

按顺序，别跳步（防火墙顺序错会断网）。

## 0. 备份

```powershell
$b = '<BACKUP_DIR>'
New-Item -ItemType Directory -Path $b -Force | Out-Null
Copy-Item '<V2RAYN_DIR>\guiConfigs' "$b\v2rayN-guiConfigs" -Recurse -Force
Copy-Item '<V2RAYN_DIR>\binConfigs' "$b\v2rayN-binConfigs" -Recurse -Force
Copy-Item "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev" "$b\clash-verge" -Recurse -Force
Get-NetFirewallProfile | Select Name,Enabled,DefaultInboundAction,DefaultOutboundAction | Export-Csv "$b\firewall-profiles.csv" -NoTypeInformation
Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore | Select Name,DisplayName,Enabled,Action | Export-Csv "$b\outbound-allow.csv" -NoTypeInformation
Get-Service SharedAccess,SSDPSRV,upnphost,fdPHost | Select Name,Status,StartType | Export-Csv "$b\services.csv" -NoTypeInformation
```

## 1. 修 WebRTC

```powershell
New-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name WebRtcIPHandling -Value disable_non_proxied_udp
```

重启 Chrome，开 browserleaks 看 WebRTC 的 Public IP 不再是真实 IP。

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

## 5. 杀开关（重点，顺序别错）

### 5.1 先加 allow 规则（还没封，安全）

```powershell
$core = 'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe'
New-NetFirewallRule -DisplayName 'ClashGuard TUN Meta' -Group 'ClashGuard' -Direction Outbound -Action Allow -InterfaceAlias 'Meta' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard Core' -Group 'ClashGuard' -Direction Outbound -Action Allow -Program $core -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard Loopback' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '127.0.0.0/8' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard LAN' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '10.0.0.0/8','172.16.0.0/12','192.168.0.0/16','169.254.0.0/16','100.64.0.0/10' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard DHCP' -Group 'ClashGuard' -Direction Outbound -Action Allow -Program "$env:SystemRoot\System32\svchost.exe" -Protocol UDP -LocalPort 68 -RemotePort 67 -Profile Any
```

### 5.2 记录并禁用已有的出站 Allow

```powershell
$names = Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore |
  Where-Object { $_.Group -notin @('ClashGuard','ClashGuardRepair') } |
  Select-Object -ExpandProperty Name
$names | Set-Content '<BACKUP_DIR>\outbound-allow-names.txt'
$names | ForEach-Object {
  Set-NetFirewallRule -Name $_ -Enabled False
  Set-NetFirewallRule -Name $_ -Enabled False -PolicyStore ActiveStore
}
```

### 5.3 停掉动态规则的服务

```powershell
Get-Service SharedAccess,SSDPSRV,upnphost,fdPHost -ErrorAction SilentlyContinue |
  Where-Object Status -eq 'Running' | Stop-Service -Force
```

### 5.4 默认 Block

```powershell
Set-NetFirewallProfile -Profile Domain,Private,Public -Enabled True -DefaultOutboundAction Block -DefaultInboundAction Block
```

### 5.5 验证

```powershell
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
curl.exe -x http://127.0.0.1:7897 -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

两个都应该是 204。

### 5.6 关闭杀开关（顺序：先恢复 profile，再验网，最后删规则）

```powershell
# 1) 先写 off.flag 并停 watchdog（如果有）
New-Item -ItemType File -Path 'C:\Program Files\ClashGuard\off.flag' -Force | Out-Null
Get-ScheduledTask | Where-Object TaskName -match '^ClashGuard' | ForEach-Object {
  Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
  Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}

# 2) 恢复 profile；NotConfigured 只适用于 GPO，本地 profile 按 Windows 实际生效值写回
#    （Enabled=True、入站 Block、出站 Allow）
$orig = Import-Csv '<BACKUP_DIR>\firewall-profiles.csv'
foreach ($p in $orig) {
  $en  = if ($p.Enabled -eq 'NotConfigured') { 'True' } else { $p.Enabled }
  $in  = if ($p.DefaultInboundAction -eq 'NotConfigured') { 'Block' } else { $p.DefaultInboundAction }
  $out = if ($p.DefaultOutboundAction -eq 'NotConfigured') { 'Allow' } else { $p.DefaultOutboundAction }
  Set-NetFirewallProfile -Profile $p.Name -Enabled $en -DefaultOutboundAction $out -DefaultInboundAction $in
}

# 3) 恢复已有 Allow，并确认能上网
Get-Content '<BACKUP_DIR>\outbound-allow-names.txt' | ForEach-Object {
  Set-NetFirewallRule -Name $_ -Enabled True
  Set-NetFirewallRule -Name $_ -Enabled True -PolicyStore ActiveStore
}
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}`n" https://www.google.com/generate_204

# 4) 只有上一步是 204，才删 ClashGuard 规则
Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
```

### 5.7 watchdog（两个任务，SYSTEM）

```powershell
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\watchdog.ps1"'
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$t1 = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)))
$t2 = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Minutes 5)))
Register-ScheduledTask -TaskName 'ClashGuard' -Action $action -Trigger $t1 -Principal $principal -Settings $settings -Force
Register-ScheduledTask -TaskName 'ClashGuardRepair' -Action $action -Trigger $t2 -Principal $principal -Settings $settings -Force
```

关闭时两个任务都要停/删（`-match '^ClashGuard'`）；只删 `ClashGuard` 会留下 `ClashGuardRepair` 继续每分钟把防火墙封回去。

## 6. 验收

跑 `scripts/acceptance.ps1`；9-11 可以用 `scripts/disruptive.ps1` 自动跑（9/10 会短暂断网，脚本每步自动恢复）。

## 7. 三个最容易踩的坑

1. `Set-NetFirewallProfile -Enabled` 在 PowerShell 5.1 里必须写裸 `True`/`False`；传 `[bool]$x` 会抛 GpoBoolean 转换错误，而且是在删完规则之后抛——直接断网。
2. 关闭时一定**先恢复 profile，再删规则**；反过来会在“默认 Block + 零放行规则”的状态下断网。
3. `NotConfigured`（Enabled=2、Action=0）只适用于 GPO，直接写回本地 profile 可能让整条 `Set-NetFirewallProfile` 失败，防火墙仍停在 Block。要按 Windows 实际生效值写回（Enabled=True、入站 Block、出站 Allow），恢复后校验也按这个等价值比较；否则原来是 NotConfigured 的入站读回来是 Block，会把正常的恢复误判成失败。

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
