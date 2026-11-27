"""
study_cli.py — operator CLI for the user-study session endpoints (stdlib only).

  python study_cli.py start <participant> <condition> [--sequence S] [--segment SEG]
                            [--task T] [--no-audio] [--minutes 20] [--force]
  python study_cli.py end [--reason R]
  python study_cli.py status

Base URL defaults to http://localhost:8000; override with --url (accepted both
before and after the subcommand). Prints the server's JSON response.
"""

import argparse
import json
import sys
import urllib.error
import urllib.request

DEFAULT_URL = "http://localhost:8000"


def _request(base: str, method: str, path: str, body=None) -> int:
    url = base.rstrip("/") + path
    data = json.dumps(body).encode("utf-8") if body is not None else None
    req = urllib.request.Request(url, data=data, method=method,
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=15) as resp:
            payload, code = resp.read().decode("utf-8", errors="replace"), resp.status
    except urllib.error.HTTPError as e:
        payload, code = e.read().decode("utf-8", errors="replace"), e.code
    except urllib.error.URLError as e:
        print(f"error: cannot reach server at {base} ({e.reason})", file=sys.stderr)
        return 2
    try:
        print(json.dumps(json.loads(payload), indent=2, ensure_ascii=False))
    except ValueError:
        print(payload)
    return 0 if code < 400 else 1


def main() -> int:
    ap = argparse.ArgumentParser(description="Operator CLI for study sessions")
    ap.add_argument("--url", default=DEFAULT_URL, help=f"server base URL (default {DEFAULT_URL})")
    sub = ap.add_subparsers(dest="cmd", required=True)

    p = sub.add_parser("start", help="start a session")
    p.add_argument("participant")
    p.add_argument("condition", help='e.g. "paper" | "vr_baseline" | "vr_treatment" | "vr_practice" '
                                     '(vr_practice = 60399 training run; device self-forces Set B)')
    p.add_argument("--sequence")
    p.add_argument("--segment")
    p.add_argument("--task")
    p.add_argument("--no-audio", action="store_true", help="do not archive voice clips")
    p.add_argument("--minutes", type=float, default=20.0, help="timer duration (default 20)")
    p.add_argument("--force", action="store_true", help="end any active session first")
    # SUPPRESS keeps a main-parser --url intact when the subcommand omits its own
    p.add_argument("--url", default=argparse.SUPPRESS)

    p = sub.add_parser("end", help="end the active session")
    p.add_argument("--reason")
    p.add_argument("--url", default=argparse.SUPPRESS)

    p = sub.add_parser("status", help="show the active session")
    p.add_argument("--url", default=argparse.SUPPRESS)

    args = ap.parse_args()
    if args.cmd == "start":
        body = {"participant_id": args.participant, "condition": args.condition,
                "record_audio": not args.no_audio, "duration_min": args.minutes,
                "force": args.force}
        if args.sequence is not None:
            body["sequence"] = args.sequence
        if args.segment is not None:
            body["segment"] = args.segment
        if args.task is not None:
            body["task"] = args.task
        return _request(args.url, "POST", "/session/start", body)
    if args.cmd == "end":
        return _request(args.url, "POST", "/session/end",
                        {"reason": args.reason} if args.reason else {})
    return _request(args.url, "GET", "/session/current")


if __name__ == "__main__":
    sys.exit(main())
