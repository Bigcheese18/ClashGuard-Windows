"""Probe whether UDP can bypass the v2rayN/sing-box TUN interface.

Sends STUN binding requests from different local bindings / interface
selections and prints the mapped (public) address each STUN server sees.
Only uses the Python standard library.
"""

import json
import os
import socket
import struct
import sys

STUN_MAGIC = 0x2112A442

# Override with env vars if auto-detection picks the wrong interface.
def _default_wlan_ip():
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            s.connect(("223.5.5.5", 53))
            return s.getsockname()[0]
        finally:
            s.close()
    except OSError:
        return ""


WLAN_IP = os.environ.get("WLAN_IP") or _default_wlan_ip()
WLAN_IFINDEX = int(os.environ.get("WLAN_IFINDEX") or 0) or None
TUN_IP = os.environ.get("TUN_IP", "172.18.0.1")

SERVERS = [
    ("stun.l.google.com", 19302),
    ("stun.cloudflare.com", 3478),
    ("stun.miwifi.com", 3478),
    ("stun.qq.com", 3478),
]

MODES = [
    ("default", None, None),
    ("wlan-bind", WLAN_IP, None),
    ("wlan-if", WLAN_IP, WLAN_IFINDEX),
    ("tun-bind", TUN_IP, None),
]


def make_request(txn):
    return struct.pack("!HHI", 0x0001, 0, STUN_MAGIC) + txn


def parse_response(data, txn):
    if len(data) < 20:
        return None
    _msg_type, msg_len, magic = struct.unpack("!HHI", data[:8])
    if magic != STUN_MAGIC:
        return None
    i = 20
    end = min(len(data), 20 + msg_len)
    while i + 4 <= end:
        attr_type, attr_len = struct.unpack("!HH", data[i:i + 4])
        value = data[i + 4:i + 4 + attr_len]
        if attr_type in (0x0020, 0x0001) and len(value) >= 8:
            family = value[1]
            if attr_type == 0x0020:
                port = struct.unpack("!H", value[2:4])[0] ^ (STUN_MAGIC >> 16)
            else:
                port = struct.unpack("!H", value[2:4])[0]
            if family == 0x01:
                raw = value[4:8]
                if attr_type == 0x0020:
                    raw = struct.pack(
                        "!I", struct.unpack("!I", raw)[0] ^ STUN_MAGIC
                    )
                return "%s:%d" % (socket.inet_ntoa(raw), port)
            if family == 0x02 and len(value) >= 20:
                raw = value[4:20]
                if attr_type == 0x0020:
                    mask = struct.pack("!I", STUN_MAGIC) + txn
                    raw = bytes(a ^ b for a, b in zip(raw, mask))
                return "[%s]:%d" % (socket.inet_ntop(socket.AF_INET6, raw), port)
        i += 4 + ((attr_len + 3) & ~3)
    return None


def resolve(host, port):
    infos = socket.getaddrinfo(host, port, socket.AF_INET, socket.SOCK_DGRAM)
    return infos[0][4]


def probe(host, port, bind_ip, ifindex, timeout=3.0):
    addr = resolve(host, port)
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(timeout)
    detail = []
    if ifindex is not None:
        try:
            sock.setsockopt(socket.IPPROTO_IP, 31, struct.pack("!I", ifindex))
            detail.append("IP_UNICAST_IF=%d" % ifindex)
        except OSError as exc:
            detail.append("IP_UNICAST_IF-error=%s" % exc)
    if bind_ip:
        try:
            sock.bind((bind_ip, 0))
            detail.append("bind=%s" % bind_ip)
        except OSError as exc:
            sock.close()
            return "bind-error: %s" % exc, ", ".join(detail)
    txn = os.urandom(12)
    try:
        sock.sendto(make_request(txn), addr)
        data, _ = sock.recvfrom(2048)
        mapped = parse_response(data, txn)
        result = mapped or "response-unparsed"
    except socket.timeout:
        result = "timeout"
    except OSError as exc:
        result = "error: %s" % exc
    finally:
        sock.close()
    return result, ", ".join(detail) or "no-socket-option"


def main():
    for host, port in SERVERS:
        try:
            resolve(host, port)
        except OSError as exc:
            print(json.dumps({
                "server": "%s:%d" % (host, port),
                "mode": "-",
                "result": "resolve-error: %s" % exc,
            }, ensure_ascii=False), flush=True)
            continue
        for name, bind_ip, ifindex in MODES:
            try:
                result, detail = probe(host, port, bind_ip, ifindex)
            except OSError as exc:
                result, detail = "error: %s" % exc, ""
            print(json.dumps({
                "server": "%s:%d" % (host, port),
                "mode": name,
                "detail": detail,
                "result": result,
            }, ensure_ascii=False), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
