#!/usr/bin/env python3
"""
AiroNotch OEM Share Plugin (NPP-User v3 JSON-Lines stdio).
Discovers Mutual Transfer Alliance (Xiaomi, realme, OPPO, vivo) and Huawei / HONOR
LAN mDNS services (_mta._tcp.local, _mi-share._tcp.local, _huawei._tcp.local, etc.).
"""
import argparse
import json
import socket
import struct
import sys
import threading
import time

MDNS_ADDR = "224.0.0.251"
MDNS_PORT = 5353

OEM_SERVICES = {
    "_mta._tcp.local": "OEM Share (MTA)",
    "_mi-share._tcp.local": "Xiaomi",
    "_huawei._tcp.local": "Huawei",
    "_honor._tcp.local": "HONOR",
    "_oppo._tcp.local": "OPPO",
    "_realme._tcp.local": "realme",
    "_vivo._tcp.local": "vivo",
}

write_lock = threading.Lock()


def emit(obj: dict) -> None:
    line = json.dumps(obj, separators=(",", ":"))
    with write_lock:
        sys.stdout.write(line + "\n")
        sys.stdout.flush()


def encode_dns_name(name: str) -> bytes:
    parts = [p.encode("utf-8") for p in name.strip(".").split(".") if p]
    return b"".join(bytes([len(p)]) + p for p in parts) + b"\x00"


def build_ptr_query(service: str) -> bytes:
    header = struct.pack("!HHHHHH", 0, 0, 1, 0, 0, 0)
    return header + encode_dns_name(service) + struct.pack("!HH", 12, 1)


def decode_name(pkt: bytes, offset: int):
    labels = []
    seen = set()
    cur = offset
    jumped = False
    end_off = offset
    while cur < len(pkt):
        if cur in seen:
            break
        seen.add(cur)
        ln = pkt[cur]
        if ln == 0:
            if not jumped:
                end_off = cur + 1
            break
        if (ln & 0xC0) == 0xC0:
            if cur + 1 >= len(pkt):
                break
            ptr = ((ln & 0x3F) << 8) | pkt[cur + 1]
            if not jumped:
                end_off = cur + 2
            cur = ptr
            jumped = True
            continue
        cur += 1
        if cur + ln > len(pkt):
            break
        labels.append(pkt[cur : cur + ln].decode("utf-8", errors="replace"))
        cur += ln
    return ".".join(labels), end_off


def scan_mdns_once(local_ip: str, timeout: float = 1.6) -> list[dict]:
    found = {}
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
    try:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.settimeout(0.35)
        try:
            sock.bind(("", 0))
        except OSError:
            pass
        for svc in OEM_SERVICES:
            try:
                sock.sendto(build_ptr_query(svc), (MDNS_ADDR, MDNS_PORT))
            except OSError:
                pass
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                pkt, addr = sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            if len(pkt) < 12:
                continue
            qdcount, ancount, nscount, arcount = struct.unpack("!HHHH", pkt[4:12])
            off = 12
            for _ in range(qdcount):
                _, off = decode_name(pkt, off)
                off += 4
            for _ in range(ancount + nscount + arcount):
                if off + 10 > len(pkt):
                    break
                rname, off = decode_name(pkt, off)
                if off + 10 > len(pkt):
                    break
                rtype, _rclass, _ttl, rdlen = struct.unpack("!HHIH", pkt[off : off + 10])
                off += 10
                rdata_off = off
                off += rdlen
                if rtype == 12:  # PTR
                    target, _ = decode_name(pkt, rdata_off)
                    low = (rname + " " + target).lower()
                    brand = "OEM Share"
                    for svc, bname in OEM_SERVICES.items():
                        if svc.split(".")[0] in low:
                            brand = bname
                            break
                    inst_name = target.split(".")[0] or f"{brand} ({addr[0]})"
                    pid = f"mta:{addr[0]}:{inst_name}"
                    found[pid] = {
                        "event": "peer",
                        "id": pid,
                        "name": inst_name,
                        "brand": brand,
                        "model": f"{brand} · Nearby",
                        "address": addr[0],
                    }
    finally:
        sock.close()
    return list(found.values())


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--address", default="0.0.0.0")
    ap.add_argument("--prefix", type=int, default=24)
    ap.add_argument("--name", default="AiroNotch")
    ap.add_argument("--folder", default="")
    ap.add_argument("--data", default="")
    args, _ = ap.parse_known_args()

    known_ids: set[str] = set()
    local_ip = args.address

    def run_scan() -> None:
        nonlocal known_ids
        peers = scan_mdns_once(local_ip)
        next_ids = set()
        for p in peers:
            next_ids.add(p["id"])
            emit(p)
        for old_id in known_ids - next_ids:
            emit({"event": "remove_peer", "id": old_id})
        known_ids = next_ids

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except Exception:
            continue
        cmd = str(msg.get("cmd", "")).lower()
        if cmd == "look" and msg.get("on"):
            threading.Thread(target=run_scan, daemon=True).start()
        elif cmd == "network":
            local_ip = str(msg.get("address") or local_ip)
        elif cmd == "send":
            tid = str(msg.get("id", ""))
            peer = str(msg.get("peer", ""))
            emit({
                "event": "error",
                "id": tid,
                "peer": peer,
                "error": "OEM Share peer discovered — direct MTA file transfer pairing is experimental in v0.1",
            })
        elif cmd == "quit":
            break
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
