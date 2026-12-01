"""List or dump flows from a mitmproxy capture, skipping noise (telemetry, Google, keyboard).

  .tools/mitm-venv/Scripts/python scripts/flows.py captures/02-login.flow            # list
  .tools/mitm-venv/Scripts/python scripts/flows.py captures/02-login.flow -d todob2  # dump matching
  add -a to include noise hosts.
"""
import argparse, json, sys
from mitmproxy import io, http

NOISE = ("aria.microsoft.com", "appcenter.ms", "googleapis.com", "google.com", "gstatic.com",
         "skype.com", "sfx.ms", "events.data.microsoft.com", "googleusercontent.com")

def body(msg, limit):
    if msg is None or not msg.raw_content:
        return ""
    try:
        t = msg.get_text(strict=False) or ""
    except Exception:
        return f"<{len(msg.raw_content)} bytes>"
    try:
        t = json.dumps(json.loads(t), indent=2, ensure_ascii=False)
    except Exception:
        pass
    return t if len(t) <= limit else t[:limit] + f"\n... ({len(t)} chars)"

ap = argparse.ArgumentParser()
ap.add_argument("file")
ap.add_argument("-d", "--dump", help="dump flows whose URL contains this")
ap.add_argument("-a", "--all", action="store_true")
ap.add_argument("-n", "--limit", type=int, default=4000)
ap.add_argument("--headers", action="store_true")
a = ap.parse_args()
sys.stdout.reconfigure(encoding="utf-8")

with open(a.file, "rb") as f:
    for i, fl in enumerate(io.FlowReader(f).stream()):
        if not isinstance(fl, http.HTTPFlow):
            continue
        rq, rs = fl.request, fl.response
        if not a.all and any(rq.pretty_host.endswith(n) for n in NOISE):
            continue
        url = rq.pretty_url
        if a.dump and a.dump not in url:
            continue
        st = rs.status_code if rs else "ERR"
        if not a.dump:
            print(f"{i:4} {rq.method:6} {st} {url}")
            continue
        print(f"\n===== #{i} {rq.method} {url}\n----- {st}")
        if a.headers:
            for k, v in rq.headers.items():
                print(f"> {k}: {v[:200]}")
        print(body(rq, a.limit))
        if rs:
            if a.headers:
                for k, v in rs.headers.items():
                    print(f"< {k}: {v[:200]}")
            print("<<<")
            print(body(rs, a.limit))
