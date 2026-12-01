"""mitmproxy addon for To Do captures.

Server-sent event streams (todob2 /realtime, text/event-stream) must be streamed through,
otherwise mitmproxy buffers the endless response and the app never gets events (sync hangs).
Streamed bodies aren't stored in the .flow file, so each chunk is appended to
captures/realtime-events.log instead.

  mitmweb -s scripts/mitm_addon.py ...
"""
import datetime, os
from mitmproxy import http

LOG = os.path.join(os.path.dirname(__file__), "..", "captures", "realtime-events.log")


def responseheaders(flow: http.HTTPFlow):
    if "text/event-stream" not in flow.response.headers.get("content-type", ""):
        return
    url = flow.request.pretty_url

    def tee(chunk: bytes) -> bytes:
        with open(LOG, "a", encoding="utf-8") as f:
            ts = datetime.datetime.now().isoformat(timespec="seconds")
            text = chunk.decode("utf-8", "replace") if chunk else "<end of stream>"
            f.write(f"--- {ts} {url}\n{text}\n")
        return chunk

    flow.response.stream = tee
