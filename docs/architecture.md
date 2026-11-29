# 架构

```
Chrome/App
   │  (WebRTC policy: disable_non_proxied_udp)
   ▼
Windows 默认路由 → TUN "Meta" (Mihomo, strict-route)
   │
   ├─ 国内域名/IP ──────────────► DIRECT (物理 WLAN)
   │
   └─ 其余 ──► Overseas [ResidentialSOCKS5]
                    │ dialer-proxy
                    ▼
                 Jump [节点1 / 节点2]
                    │
                    ▼
                 住宅 SOCKS5 (TCP only) ──► 目标网站
```

## 组件

- **客户端**：Clash Verge Rev + Mihomo，服务模式，TUN `Meta`，mixed-port 7897。
- **分流**：国内 DIRECT；其余 `Overseas`；`Overseas` 只有住宅 SOCKS5；没有 DIRECT 回退。
- **DNS**：fake-ip；DoH `#Overseas`；国内域名国内 DoH；`proxy-server-nameserver` 国内；IPv6 off。
- **杀开关**：Windows Firewall 默认出站 Block；放行 TUN/core/loopback/LAN/DHCP；备份并禁用已有出站 Allow；停 SharedAccess/SSDP/UPnP；watchdog 自愈。
- **回滚**：`off.ps1` / `restore.ps1` / `firewall-original.json` + `firewall-allow-original.json` + `firewall-services-original.json`。

## 为什么普通 TUN 不够

- TUN 只改路由；TUN/代理挂了，Windows 回落到 WLAN 默认路由，真实 IP 直接漏。
- Windows 防火墙的显式 Allow 优先于默认 Block；已有 Allow 的程序（ToDesk/Claude/svchost DNS/打包应用）即使 TUN 在也能绕过。
- Chrome WebRTC 会把 UDP 绑到 WLAN IP；`strict_route` 不拦 source-bound IPv4。

所以 ClashGuard 在 TUN 之外再加“默认拒绝 + 补漏 + 自愈”。
