"""mitmproxy addon: send the patched app's traffic for a made-up host to a local TodoServer.

For testing server changes with the real app on the emulator without deploying:
  server:  set Todo__RedirectUri=https://todo.test/auth/oauth20_desktop.srf
           and Todo__PublicBaseUrl=https://todo.test, run with --urls http://127.0.0.1:5080
  proxy:   mitmweb -s scripts/mitm_addon.py -s scripts/mitm_local_server.py -p 8080
           --set connection_strategy=lazy ...   (the name doesn't resolve)
  app:     sign in with server "todo.test".
Users must exist in the local database (TodoServer user add ...).

TODO_LOCAL_HOST picks another host name to redirect (default todo.test), e.g. "todo2.test" for a second
local server (server per account): then set Todo__RedirectUri/PublicBaseUrl to that host instead.
"""
import os

from mitmproxy import http

HOST = os.environ.get("TODO_LOCAL_HOST", "todo.test")
TARGET = os.environ.get("TODO_LOCAL_SERVER", "127.0.0.1:5080")


def request(flow: http.HTTPFlow) -> None:
    if flow.request.pretty_host == HOST:
        host, port = TARGET.rsplit(":", 1)
        flow.request.scheme = "http"
        flow.request.host = host
        flow.request.port = int(port)
        flow.request.headers["Host"] = HOST
