#!/usr/bin/env python3
"""Standalone LAN discovery probe — diagnose whether the Quest client would find this network's VLM server.

Run it from ANY machine on the SAME WiFi as the server PC (a laptop, a phone with Termux, or the server PC
itself). It sends the EXACT same authenticated UDP broadcast the shipped APK sends and prints the server's
signed reply — so you can confirm the network layer works BEFORE building / flashing the APK. If this finds
the server but the Quest doesn't, the problem is the Quest's WiFi (AP client-isolation / broadcast blocking),
not the code.

Wire protocol v1 — MUST match unity/.../ServerDiscovery.cs and server/server.py (magic, service tag, shared
secret, HMAC layout). Keep these three in sync.

Usage:  python discovery_probe.py [discovery_port]      (default 8001)
"""
import hashlib
import hmac
import json
import socket
import sys
import time
import uuid

MAGIC   = "LEGO_DISCOVER_V1"
SERVICE = "lego-vlm-server"
SECRET  = b"LEGO_AR_DISCO_2026_v1_9f2ac41b"   # MUST byte-match server.py _DISCOVERY_SECRET / ServerDiscovery.SharedSecret


def _sign(nonce: str, ip: str, http_port) -> str:
    return hmac.new(SECRET, f"{nonce}|{ip}|{http_port}".encode("utf-8"), hashlib.sha256).hexdigest()


def probe(port: int, attempts: int = 6, timeout: float = 0.8) -> int:
    for attempt in range(1, attempts + 1):
        nonce = uuid.uuid4().hex
        payload = f"{MAGIC}|{nonce}".encode("utf-8")
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        s.settimeout(timeout)
        try:
            s.sendto(payload, ("255.255.255.255", port))
            deadline = time.monotonic() + timeout
            while time.monotonic() < deadline:
                try:
                    data, addr = s.recvfrom(2048)
                except socket.timeout:
                    break
                try:
                    msg = data.decode("utf-8", "ignore")
                    if SERVICE not in msg:
                        continue
                    r = json.loads(msg)
                except Exception:
                    continue
                if r.get("service") != SERVICE or r.get("nonce") != nonce:
                    continue
                adv = (r.get("ip") or "").strip()
                if _sign(nonce, adv, r.get("http_port")) != r.get("auth"):
                    print(f"  [attempt {attempt}] reply from {addr[0]} FAILED HMAC - the server's shared secret "
                          f"does not match this probe's. Sync the SECRET in all three files.")
                    continue
                host = adv if adv else addr[0]
                print(f"OK - server found at {host}:{r.get('http_port')} (reply from {addr[0]}, attempt {attempt})")
                return 0
            print(f"  [attempt {attempt}] no valid reply within {timeout:.1f}s")
        finally:
            s.close()
    print(f"FAIL - no server answered on UDP :{port}. Check: (1) server running and it logged "
          f"'[discovery] listening on UDP 0.0.0.0:{port}'; (2) this machine is on the SAME WiFi/subnet; "
          f"(3) firewall allows inbound UDP {port} on the server; (4) the AP isn't isolating clients / "
          f"blocking broadcast.")
    return 1


if __name__ == "__main__":
    p = int(sys.argv[1]) if len(sys.argv) > 1 else 8001
    print(f"Probing UDP broadcast :{p} for a Lego VLM server ...")
    sys.exit(probe(p))
