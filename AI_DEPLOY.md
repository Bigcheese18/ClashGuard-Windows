# AI 部署清单（Runbook）

[English](AI_DEPLOY.en.md) | 中文

> 给 AI 编程助手（Claude Code / Codex / Cursor 等）读的。用户只要发一句话，AI 按本文件从上到下执行。
> 人类读者想了解原理请看 [`docs/architecture.md`](docs/architecture.md)。

用户发给 AI 的话（模板）：

> 请按 https://github.com/Bigcheese18/ClashGuard-Windows 仓库里的 AI_DEPLOY.md，在这台 Windows 11 上部署 ClashGuard。
> 跳板节点：`<分享链接或 host/port/密码>`
> 住宅 SOCKS5：`<host:port:user:pass>`
> 部署完跑 acceptance.ps1（1-8）和 disruptive.ps1（9-11），把 11 项结果用表格给我。

---

## 执行规则（先读）

- **严格按步骤顺序**，每步做完检查“成功判据”，不满足就停下来按“失败时”处理，不要跳步、不要自己发明替代方案。
- 标 **【停：问用户】** 的地方必须等用户回复或操作完成再继续。
- 所有命令都是 **Windows PowerShell 5.1** 语法。外网请求一律用 `curl.exe`（不是 `curl` 别名）。
- 下文 `$repo` 指本仓库在本机的路径，默认 `$env:USERPROFILE\ClashGuard-Windows`。
- **凭据**（节点密码、UUID、REALITY 公钥、住宅账号密码）只允许出现在 `%TEMP%\guard.yaml` 和 Clash Verge 的 profile 目录。不要打印到终端/聊天、不要写进日志、不要提交到 git。向用户确认时用 `***` 遮掩。
- 第 6、7 步会让网络**短暂中断几秒到几十秒**（包括你自己和模型服务的连接）。这是预期行为：命令在本地阻塞执行，等它结束再读日志，不要中途重试或中断。

---

## 第 0 步：拿到仓库

```powershell
$repo = Join-Path $env:USERPROFILE 'ClashGuard-Windows'
if (-not (Test-Path $repo)) {
    if (Get-Command git -ErrorAction SilentlyContinue) {
        git clone https://github.com/Bigcheese18/ClashGuard-Windows.git $repo
    } else {
        $zip = Join-Path $env:TEMP 'clashguard.zip'
        curl.exe -L -o $zip https://github.com/Bigcheese18/ClashGuard-Windows/archive/refs/heads/main.zip
        Expand-Archive $zip -DestinationPath $env:TEMP -Force
        Move-Item (Join-Path $env:TEMP 'ClashGuard-Windows-main') $repo
    }
}
Set-Location $repo
```

- **成功判据**：`$repo\scripts\deploy.ps1` 存在。
- **失败时**：GitHub 连不上（全新电脑在国内常见）→ **【停：问用户】** 请用户临时开手机热点/已有代理，或手动下载 zip 放到 `$repo`。

然后读一遍：`README.md`、本文件、`docs/architecture.md`、`config/guard.example.yaml`。

## 第 1 步：环境体检（只读，不改任何东西）

```powershell
[Environment]::OSVersion.Version                       # 需要 10.0.19045+（Win10 22H2）或 10.0.22000+（Win11）
$PSVersionTable.PSVersion                              # 5.1 即可
([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Get-Process v2rayN, sing-box, clash*, verge*, tailscale* -ErrorAction SilentlyContinue | Select Name, Path
Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object ServerAddresses | Select InterfaceAlias, ServerAddresses
Get-NetAdapter | Select Name, InterfaceDescription, Status
Get-NetFirewallProfile | Select Name, Enabled, DefaultOutboundAction
Get-ScheduledTask -TaskName 'ClashGuard*' -ErrorAction SilentlyContinue
```

向用户报告，**【停：问用户】**确认后继续：

- 当前是否管理员（不是也没关系，第 6、7 步会弹 UAC）。
- 发现的其他代理程序（v2rayN、sing-box、其他 Clash）：部署时会被停掉，`restore.ps1` 能恢复 v2rayN。
- Tailscale 或 DNS 为 `100.100.100.100`：会和 TUN 抢 DNS，建议先退出 Tailscale。
- 如果已有 `ClashGuard*` 计划任务：说明装过，先跳到“重复部署”一节。

## 第 2 步：确认节点信息

用户需要提供：

| 项 | 必需字段 |
|---|---|
| 跳板节点（1~2 个） | Hysteria2：host、port、password、sni；VLESS+REALITY：host、port、uuid、sni、public-key、short-id。也可能是 `hysteria2://`、`vless://` 分享链接，自己解析出字段 |
| 住宅 SOCKS5 | host、port、username、password |

- 缺字段 → **【停：问用户】**，一次问完。
- 只有 1 个跳板：删掉模板里 `<JUMP_NODE_2>` 的 proxy 条目和 `Jump` 组里对它的引用。
- 跳板是其他协议（trojan、vmess、ss…）：按 Mihomo 文档写同名 proxy 条目，名字放进 `Jump` 组，放在 `Dead` 前面。

## 第 3 步：安装 Clash Verge Rev（已装则跳过）

```powershell
$cv = @("$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$cv
```

没装时，二选一：

```powershell
# A. 有 winget
winget install --id ClashVergeRev.ClashVergeRev -e --accept-package-agreements --accept-source-agreements

# B. 没有 winget：从 GitHub Releases 下最新 x64 安装包
$rel = Invoke-RestMethod https://api.github.com/repos/clash-verge-rev/clash-verge-rev/releases/latest
$asset = $rel.assets | Where-Object { $_.name -match 'x64-setup\.exe$' } | Select-Object -First 1
$setup = Join-Path $env:TEMP $asset.name
curl.exe -L -o $setup $asset.browser_download_url
Start-Process $setup -Wait
```

**【停：问用户】**请用户点完安装向导和 UAC。装好后，启动一次让它生成数据目录，然后完全退出：

```powershell
Start-Process (Get-Item "$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
Start-Sleep 15
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force
Test-Path "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev"
```

- **成功判据**：最后一行是 `True`。
- 发布页（人工下载用）：https://github.com/clash-verge-rev/clash-verge-rev/releases

## 第 4 步：生成并安装 profile

1. 复制 `config\guard.example.yaml` 到 `$env:TEMP\guard.yaml`，用第 2 步的信息替换**所有** `<...>`：
   - `<JUMP_NODE_1>`/`<JUMP_NODE_2>`：节点显示名（自己起，例如 `HY2-Tokyo`），proxies 和 `Jump` 组里要一致。
   - `<RESIDENTIAL_IP>`：住宅服务器的 IP。如果住宅 host 是域名，把整行 `IP-CIDR,<RESIDENTIAL_IP>/32,Jump,no-resolve` 换成 `DOMAIN,<住宅域名>,Jump`。
   - 不要删 `Dead` 节点（验收 9 要用），不要改组名 `Jump`/`Overseas`，不要改规则顺序。
2. 自检（只输出数量，不输出内容）：

   ```powershell
   (Select-String -Path "$env:TEMP\guard.yaml" -Pattern '<[A-Z0-9_]+>|<\.\.\.>').Count   # 必须是 0
   ```

3. 确认 Clash Verge 已完全退出，然后安装：

   ```powershell
   Get-Process clash-verge -ErrorAction SilentlyContinue | Stop-Process -Force
   powershell -NoProfile -ExecutionPolicy Bypass -File "$repo\scripts\install_profile.ps1" -ProfilePath "$env:TEMP\guard.yaml"
   ```

   它会：备份 `profiles.yaml` → 把 profile 装成 `guard` 并设为当前 → `verge.yaml` 打开 TUN 和开机自启、关闭 DNS 覆写 → 写开机自启注册表。

- **成功判据**：输出含 `profiles.yaml updated; current=guard`。
- **失败时**：提示占位符没替换完 → 回到 1；提示 Clash Verge 正在运行 → 退出后重跑。

## 第 5 步：用户开服务模式和 TUN

```powershell
Start-Process (Get-Item "$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
```

**【停：问用户】**请用户在 Clash Verge 里：**设置 → 虚拟网卡模式 → 安装服务（点 UAC）→ 打开虚拟网卡模式**。可以把这两张图发给用户：

![TUN 模式需要系统服务：点“安装服务”](docs/images/clash-verge-install-service.png)

![设置 → 虚拟网卡模式（已开启）](docs/images/clash-verge-tun-switch.png)

用户说好了之后验证（规则集首次下载可能要等几十秒，最多重试 6 次、每次间隔 10 秒）：

```powershell
(Get-Service clash_verge_service).Status                                    # Running
(Get-NetAdapter -Name Meta -ErrorAction SilentlyContinue).Status            # Up
[bool](Get-NetTCPConnection -LocalPort 7897 -State Listen -ErrorAction SilentlyContinue)   # True
Get-ChildItem "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev\ruleset" -ErrorAction SilentlyContinue | Select Name, Length   # 两个 loyalsoldier-*.yaml，各 >100 字节
curl.exe --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204   # 204
```

- **成功判据**：五项全部满足。
- **失败时**：
  - 服务不是 Running / 没有 Meta → 用户没装服务或没开 TUN，请用户再操作一次。
  - 不是 204 → 节点信息错了。看 Clash Verge「代理」页里 `Jump` 组节点延迟；改 `%TEMP%\guard.yaml` 后回第 4 步。
  - ruleset 没有 → 规则集下载失败（`cdn.jsdelivr.net` 不通），在 Clash Verge「规则」页手动更新 rule providers。

## 第 6 步：一键部署（需要管理员）

做的事（详见 `scripts/deploy.ps1`）：cutover（停 v2rayN/sing-box、清系统代理、修 Clash Verge 的 `config.yaml` 并重启）→ preflight → 备份 → Chrome WebRTC 策略 → 杀开关 → 验收 1-8。

如果当前已是管理员，直接运行；否则用 UAC 提权，并**等它结束**：

```powershell
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$repo\scripts\deploy.ps1`"")
$p.ExitCode
$log = Get-ChildItem "$env:USERPROFILE\clash-guard-backup\deploy-*\deploy.log" | Sort-Object LastWriteTime | Select-Object -Last 1
Get-Content $log.FullName
Get-Content "$repo\scripts\acceptance.log" -Tail 15
```

告诉用户“会弹出 UAC，请点是，窗口会自己关”。

- **成功判据**：`ExitCode` 是 0；`deploy.log` 结尾是 `ClashGuard deploy done`；`acceptance.log` 里 TEST 1-8 都是 PASS（9-11 显示 SKIP 正常）。
- **失败时**：
  - `deploy.log` 里的 `FAIL:` 行就是原因。杀开关装到一半失败会**自动回滚**，网络保持可用。
  - 详细日志：`C:\Program Files\ClashGuard\killswitch-install.log`、`cutover.log`。
  - `ExitCode` 是 1 但只有个别验收 FAIL：把那几行发给用户，对照 `docs/acceptance.md` 排查，**不要**自己关杀开关。

## 第 7 步：破坏性验收 9-11（需要管理员，约 2-5 分钟）

依次测试 11（退 GUI）、9（跳板切到 `Dead`）、10（停 `clash_verge_service` 让 TUN 消失）。9/10 期间断网，每项结束都会自动恢复。

```powershell
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$repo\scripts\disruptive.ps1`"")
$p.ExitCode
Get-Content "$repo\scripts\disruptive.log" | Select-String 'TEST(9|10|11) (PASS|FAIL|SKIP)|restored=|RESULT'
```

- **成功判据**：`ExitCode` 是 0；`RESULT 9/10/11` 都是 PASS；每个 `restored=True`。
- 测试 11 的 PASS 含义是“服务模式下退 GUI 后内核/TUN 仍在、流量仍走代理”，**这不是泄露**。
- **失败时**：`restored=False` → 立刻跑下面的“紧急恢复”；其他 FAIL 把日志行发给用户。

## 第 8 步：向用户报告

用这个格式（不要包含任何凭据或真实 IP 全文，IP 可以只写归属地）：

```
ClashGuard 部署完成

| # | 项目 | 结果 | 关键信息 |
|---|---|---|---|
| 1 | 规则模式/TUN/自启/IPv6 off/strict-route | PASS | |
| ... 共 11 行 ... |

- 海外出口：<国家/ISP>   国内直连：中国
- 关杀开关：管理员运行  C:\Program Files\ClashGuard\off.ps1
- 回到部署前：管理员运行  C:\Program Files\ClashGuard\restore.ps1
- 备份目录：%USERPROFILE%\clash-guard-backup\deploy-<时间>
- 请把 docs/emergency.md 拍照存手机，断网时照着做
- 浏览器需要重启一次 Chrome，WebRTC 策略才生效
```

---

## 紧急恢复（任何一步把网弄断时）

```powershell
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','"C:\Program Files\ClashGuard\off.ps1"'
```

还不通 → 再跑同目录的 `restore.ps1`；脚本都跑不了 → 让用户按 `docs/emergency.md` 手动操作。

## 重复部署 / 已装过

- 杀开关已在运行时再跑 `deploy.ps1` 是安全的：会跳过 cutover，保留原始防火墙快照（`firewall-original.json`）和首次备份指针（`backup-path.txt`），只刷新规则。
- 要彻底重来：先 `off.ps1`，再 `restore.ps1`，然后从第 4 步开始。

## 禁止

- 不要把 `guard.yaml`、`profiles/`、`clash-verge.yaml`、任何 `.log`、备份目录提交到 git 或上传到任何地方。
- 不要在终端、日志、聊天里打印节点密码、UUID、REALITY 公钥、住宅账号密码、真实 IP 全文。
- 不要在用户确认节点信息之前写 profile；不要在 TUN 起来之前跑 `deploy.ps1` 或 `killswitch_install.ps1`。
- 不要跳过 preflight，不要自己用 `Set-NetFirewallProfile` 设默认 Block，也不要手动删 `ClashGuard` 防火墙规则（顺序错会断网，用 `off.ps1`）。
- 不要修改 `scripts/` 里的脚本来“绕过”某个失败；把失败原因报告给用户。
