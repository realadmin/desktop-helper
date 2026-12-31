#!/usr/bin/env python3
"""Example client for desktop-helper v0.2.16.

Talks to the helper running on the Windows laptop over the Tailscale
private network. One JSON request per TCP connection, one JSON reply line.

No token/key is needed in v0.2.16: the helper identifies the caller by the
source tailnet IP of the connection and checks it against its allowlist.
Your device must already be allowlisted on the laptop (setup.ps1 with
your tailnet address), or the helper replies "unauthorized".

From a Muse VM, the tailnet is reached through the runtime proxy:
    tunnel_proxy="${HTTPS_PROXY%:*}:3130"
    python3 client-example.py --host <TAILSCALE_IP> \
        --proxy "$tunnel_proxy" ping

Replace <TAILSCALE_IP> with the laptop's Tailscale address.
"""

import argparse
import base64
import json
import socket
import sys
import urllib.parse


def connect(host, port, proxy, timeout=30):
    if proxy:
        parsed = urllib.parse.urlparse(
            proxy if "://" in proxy else "//" + proxy)
        if not parsed.hostname or not parsed.port:
            raise SystemExit("--proxy must be [user:pass@]host:port")
        sock = socket.create_connection(
            (parsed.hostname, parsed.port), timeout)
        auth = ""
        if parsed.username:
            creds = urllib.parse.unquote(parsed.username)
            if parsed.password:
                creds += ":" + urllib.parse.unquote(parsed.password)
            auth = ("Proxy-Authorization: Basic "
                    + base64.b64encode(creds.encode()).decode() + "\r\n")
        request = (
            f"CONNECT {host}:{port} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            f"{auth}\r\n"
        )
        sock.sendall(request.encode("ascii"))
        response = b""
        while b"\r\n\r\n" not in response:
            chunk = sock.recv(4096)
            if not chunk:
                raise SystemExit("proxy closed connection during CONNECT")
            response += chunk
        status_line = response.split(b"\r\n", 1)[0].decode("latin-1")
        if " 200 " not in status_line and not status_line.endswith(" 200"):
            raise SystemExit(f"proxy CONNECT failed: {status_line}")
        return sock
    return socket.create_connection((host, port), timeout)


def call(args, action, params):
    payload = {
        "action": action,
        "params": params,
    }
    sock = connect(args.host, args.port, args.proxy)
    try:
        sock.sendall((json.dumps(payload) + "\n").encode("utf-8"))
        chunks = []
        while True:
            chunk = sock.recv(65536)
            if not chunk:
                break
            chunks.append(chunk)
            if b"\n" in chunk:
                break
    finally:
        sock.close()
    data = b"".join(chunks).split(b"\n", 1)[0]
    if not data:
        raise SystemExit("empty reply from helper")
    return json.loads(data.decode("utf-8"))


def main():
    parser = argparse.ArgumentParser(description="desktop-helper example client")
    parser.add_argument("--host", required=True, help="laptop Tailscale IPv4 address")
    parser.add_argument("--port", type=int, default=47821)
    parser.add_argument("--proxy", default="", help="optional HTTP CONNECT proxy host:port")
    sub = parser.add_subparsers(dest="command", required=True)

    sub.add_parser("ping")

    p = sub.add_parser("screenshot")
    p.add_argument("--out", default="screenshot.png")
    p.add_argument("--max-width", type=int, default=0)
    p.add_argument("--monitor", type=int, default=None,
                   help="capture only this monitor index (see ping monitors)")

    p = sub.add_parser("move")
    p.add_argument("x", type=int)
    p.add_argument("y", type=int)

    p = sub.add_parser("click")
    p.add_argument("--button", choices=["left", "right", "middle"], default="left")
    p.add_argument("--double", action="store_true")
    p.add_argument("--x", type=int, default=None)
    p.add_argument("--y", type=int, default=None)

    sub.add_parser("type", help="read text to type from stdin")

    p = sub.add_parser("hotkey")
    p.add_argument("keys", help='e.g. "ctrl+c"')

    p = sub.add_parser("drag")
    p.add_argument("x1", type=int)
    p.add_argument("y1", type=int)
    p.add_argument("x2", type=int)
    p.add_argument("y2", type=int)
    p.add_argument("--button", choices=["left", "right", "middle"], default="left")
    p.add_argument("--duration", type=int, default=500, help="milliseconds")

    p = sub.add_parser("scroll", help="positive notches scroll up, negative down")
    p.add_argument("notches", type=int)
    p.add_argument("--horizontal", action="store_true")
    p.add_argument("--x", type=int, default=None)
    p.add_argument("--y", type=int, default=None)

    p = sub.add_parser("mouse-down")
    p.add_argument("--button", choices=["left", "right", "middle"], default="left")
    p.add_argument("--x", type=int, default=None)
    p.add_argument("--y", type=int, default=None)

    p = sub.add_parser("mouse-up")
    p.add_argument("--button", choices=["left", "right", "middle"], default="left")

    p = sub.add_parser("key-down")
    p.add_argument("key", help='e.g. "ctrl" or "shift"')

    p = sub.add_parser("key-up")
    p.add_argument("key")

    sub.add_parser("list-clients", help="list authorized devices")

    sub.add_parser("list-windows")

    args = parser.parse_args()

    if args.command == "ping":
        reply = call(args, "ping", {})
    elif args.command == "screenshot":
        params = {}
        if args.max_width:
            params["max_width"] = args.max_width
        if args.monitor is not None:
            params["monitor"] = args.monitor
        reply = call(args, "screenshot", params)
        if reply.get("ok"):
            result = reply["result"]
            with open(args.out, "wb") as fh:
                fh.write(base64.b64decode(result["data_base64"]))
            reply = {
                "ok": True,
                "saved": args.out,
                "screen": result["screen"],
                "virtual_screen": result.get("virtual_screen"),
                "monitors": result.get("monitors"),
                "monitor": result.get("monitor"),
                "image_width": result["image_width"],
                "image_height": result["image_height"],
            }
    elif args.command == "move":
        reply = call(args, "mouse_move", {"x": args.x, "y": args.y})
    elif args.command == "click":
        params = {"button": args.button, "double": args.double}
        if args.x is not None and args.y is not None:
            params["x"] = args.x
            params["y"] = args.y
        reply = call(args, "mouse_click", params)
    elif args.command == "type":
        text = sys.stdin.read()
        reply = call(args, "type_text", {"text": text})
    elif args.command == "hotkey":
        reply = call(args, "hotkey", {"keys": args.keys})
    elif args.command == "drag":
        reply = call(args, "mouse_drag", {
            "x1": args.x1, "y1": args.y1, "x2": args.x2, "y2": args.y2,
            "button": args.button, "duration_ms": args.duration})
    elif args.command == "scroll":
        params = {"notches": args.notches, "horizontal": args.horizontal}
        if args.x is not None and args.y is not None:
            params["x"] = args.x
            params["y"] = args.y
        reply = call(args, "mouse_scroll", params)
    elif args.command == "mouse-down":
        params = {"button": args.button}
        if args.x is not None and args.y is not None:
            params["x"] = args.x
            params["y"] = args.y
        reply = call(args, "mouse_down", params)
    elif args.command == "mouse-up":
        reply = call(args, "mouse_up", {"button": args.button})
    elif args.command == "key-down":
        reply = call(args, "key_down", {"key": args.key})
    elif args.command == "key-up":
        reply = call(args, "key_up", {"key": args.key})
    elif args.command == "list-clients":
        reply = call(args, "list_clients", {})
    elif args.command == "list-windows":
        reply = call(args, "list_windows", {})
    else:  # pragma: no cover
        raise SystemExit(f"unknown command {args.command}")

    print(json.dumps(reply, ensure_ascii=False, indent=2))
    return 0 if reply.get("ok") else 1


if __name__ == "__main__":
    sys.exit(main())
