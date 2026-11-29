"""Generate Clash Verge/Mihomo draft profile from the local v2rayN DB.

Read-only against the v2rayN DB. Writes drafts only; does not touch the
live Clash Verge config or the network.
"""

import json
import os
import sqlite3
import sys
import time

sys.stdout.reconfigure(encoding="utf-8")

DB = "file:D:/Software/v2rayN/v2rayN-windows-64/guiConfigs/guiNDB.db?mode=ro"
OUT = r"$PSScriptRoot\drafts"
import os

VERGE_DIR = os.path.join(os.environ['APPDATA'], 'io.github.clash-verge-rev.clash-verge-rev')

os.makedirs(OUT, exist_ok=True)

con = sqlite3.connect(DB, uri=True)
con.row_factory = sqlite3.Row
cur = con.cursor()


def get_profile(remarks):
    row = cur.execute(
        "SELECT * FROM ProfileItem WHERE Remarks = ?", (remarks,)
    ).fetchone()
    if row is None:
        raise SystemExit("profile not found: " + remarks)
    return dict(row)


def q(value):
    return json.dumps("" if value is None else str(value), ensure_ascii=False)


def parse_extra(raw):
    if not raw:
        return {}
    try:
        obj = json.loads(raw)
        return obj if isinstance(obj, dict) else {}
    except Exception:
        return {}


def hysteria2_proxy(p):
    extra = parse_extra(p.get("ProtoExtra"))
    lines = [
        '    - name: %s' % q(p["Remarks"]),
        "      type: hysteria2",
        "      server: %s" % q(p["Address"]),
        "      port: %d" % int(p["Port"]),
        "      password: %s" % q(p["Password"]),
        "      sni: %s" % q(p["Sni"]),
        "      skip-cert-verify: false",
        '      up: "100 Mbps"',
        '      down: "100 Mbps"',
    ]
    salamander = extra.get("SalamanderPass") or ""
    if salamander:
        lines.append("      obfs: salamander")
        lines.append("      obfs-password: %s" % q(salamander))
    return "\n".join(lines)


def vless_reality_proxy(p):
    extra = parse_extra(p.get("ProtoExtra"))
    flow = extra.get("Flow") or p.get("Flow") or ""
    lines = [
        '    - name: %s' % q(p["Remarks"]),
        "      type: vless",
        "      server: %s" % q(p["Address"]),
        "      port: %d" % int(p["Port"]),
        "      uuid: %s" % q(p["Password"]),
        "      network: tcp",
        "      tls: true",
        "      servername: %s" % q(p["Sni"]),
        "      client-fingerprint: %s" % q(p.get("Fingerprint") or "chrome"),
        "      skip-cert-verify: false",
        "      reality-opts:",
        "        public-key: %s" % q(p["PublicKey"]),
        "        short-id: %s" % q(p["ShortId"]),
    ]
    if flow:
        lines.append("      flow: %s" % q(flow))
    return "\n".join(lines)


profiles = [
    get_profile("金"),
    get_profile("陈-Hysteria2"),
    get_profile("陈-REALITY"),
]

proxies_yaml = "\n".join(
    [
        hysteria2_proxy(profiles[0]),
        hysteria2_proxy(profiles[1]),
        vless_reality_proxy(profiles[2]),
    ]
)

ruleset_dir = VERGE_DIR.replace("\\", "/") + "/ruleset"

config = """mixed-port: 7897
allow-lan: false
mode: rule
log-level: info
ipv6: false
unified-delay: true

proxies:
%s

proxy-groups:
  - name: "跳板"
    type: select
    proxies:
      - %s
      - %s
      - %s
  - name: "海外出口"
    type: select
    proxies:
      - %s

rule-providers:
  loyalsoldier-direct:
    type: http
    behavior: domain
    url: "https://raw.githubusercontent.com/Loyalsoldier/clash-rules/release/direct.txt"
    path: "%s/loyalsoldier-direct.yaml"
    interval: 86400
  loyalsoldier-cncidr:
    type: http
    behavior: ipcidr
    url: "https://raw.githubusercontent.com/Loyalsoldier/clash-rules/release/cncidr.txt"
    path: "%s/loyalsoldier-cncidr.yaml"
    interval: 86400

rules:
  - DOMAIN-SUFFIX,claude.ai,海外出口
  - DOMAIN-SUFFIX,claude.com,海外出口
  - DOMAIN-SUFFIX,anthropic.com,海外出口
  - DOMAIN-SUFFIX,claudeusercontent.com,海外出口
  - DOMAIN-SUFFIX,claudemcpclient.com,海外出口
  - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
  - IP-CIDR,172.16.0.0/12,DIRECT,no-resolve
  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve
  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
  - IP-CIDR,169.254.0.0/16,DIRECT,no-resolve
  - IP-CIDR,100.64.0.0/10,DIRECT,no-resolve
  - DOMAIN-SUFFIX,bilibili.com,DIRECT
  - DOMAIN-SUFFIX,bilivideo.com,DIRECT
  - DOMAIN-SUFFIX,hdslb.com,DIRECT
  - DOMAIN-KEYWORD,mirrorakam,DIRECT
  - DOMAIN-SUFFIX,weixin.qq.com,DIRECT
  - DOMAIN-SUFFIX,wechat.com,DIRECT
  - DOMAIN-SUFFIX,weixin.com,DIRECT
  - DOMAIN-SUFFIX,wx.qq.com,DIRECT
  - GEOSITE,geolocation-!cn,海外出口
  - RULE-SET,loyalsoldier-direct,DIRECT
  - RULE-SET,loyalsoldier-cncidr,DIRECT,no-resolve
  - GEOSITE,cn,DIRECT
  - GEOIP,CN,DIRECT,no-resolve
  - MATCH,海外出口

dns:
  enable: true
  ipv6: false
  enhanced-mode: fake-ip
  fake-ip-range: 198.18.0.1/16
  fake-ip-filter:
    - "*.lan"
    - "*.local"
    - "*.arpa"
    - "time.*.com"
    - "ntp.*.com"
    - "+.market.xiaomi.com"
    - "localhost.ptlogin2.qq.com"
    - "*.msftncsi.com"
    - "www.msftconnecttest.com"
    - "geosite:private"
    - "geosite:cn"
  default-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  nameserver:
    - "https://1.1.1.1/dns-query#海外出口"
    - "https://8.8.8.8/dns-query#海外出口"
  nameserver-policy:
    "geosite:cn":
      - "https://dns.alidns.com/dns-query"
      - "https://doh.pub/dns-query"
  proxy-server-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  direct-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  respect-rules: false

tun:
  enable: true
  stack: mixed
  auto-route: true
  strict-route: true
  auto-detect-interface: true
  dns-hijack:
    - "any:53"
""" % (
    proxies_yaml,
    q(profiles[0]["Remarks"]),
    q(profiles[1]["Remarks"]),
    q(profiles[2]["Remarks"]),
    q(profiles[0]["Remarks"]),
    ruleset_dir,
    ruleset_dir,
)

with open(os.path.join(OUT, "guard.yaml"), "w", encoding="utf-8") as f:
    f.write(config)

profiles_yaml = """current: guard
items:
  - uid: guard
    type: local
    name: ClashGuard
    desc: ClashGuard local profile
    file: guard.yaml
    url: ""
    selected: []
    updated: %d
""" % int(time.time() * 1000)

with open(os.path.join(OUT, "profiles.yaml"), "w", encoding="utf-8") as f:
    f.write(profiles_yaml)

verge_patch = """enable_tun_mode: true
enable_system_proxy: false
enable_auto_launch: true
enable_dns_settings: false
enable_bypass_check: true
"""
with open(os.path.join(OUT, "verge.patch.yaml"), "w", encoding="utf-8") as f:
    f.write(verge_patch)

# Masked mapping for reviewers; the real draft has the secrets.
def mask_addr(addr):
    parts = str(addr).split(".")
    if len(parts) == 4:
        return "%s.%s.x.x" % (parts[0], parts[1])
    return "<masked>"


mapping = []
for p in profiles:
    extra = parse_extra(p.get("ProtoExtra"))
    mapping.append(
        {
            "name": p["Remarks"],
            "configType": p["ConfigType"],
            "server": mask_addr(p["Address"]),
            "port": p["Port"],
            "network": p["Network"],
            "security": p["StreamSecurity"],
            "sni": p["Sni"],
            "fingerprint": p["Fingerprint"],
            "flow": extra.get("Flow") or p.get("Flow"),
            "password_len": len(str(p.get("Password") or "")),
            "public_key_len": len(str(p.get("PublicKey") or "")),
            "short_id_len": len(str(p.get("ShortId") or "")),
            "salamander_len": len(str(extra.get("SalamanderPass") or "")),
            "gecko_min": extra.get("GeckoMinPacketSize"),
            "gecko_max": extra.get("GeckoMaxPacketSize"),
            "ports": extra.get("Ports"),
        }
    )

with open(os.path.join(OUT, "mapping.md"), "w", encoding="utf-8") as f:
    f.write("# Node mapping (masked)\n\n")
    f.write(json.dumps(mapping, ensure_ascii=False, indent=2))
    f.write("\n")

print("DRAFT=" + os.path.join(OUT, "guard.yaml"))
print("PROFILES=" + os.path.join(OUT, "profiles.yaml"))
print("VERGE_PATCH=" + os.path.join(OUT, "verge.patch.yaml"))
print("MAPPING=" + os.path.join(OUT, "mapping.md"))
print(json.dumps(mapping, ensure_ascii=False, indent=2))
