"""ADR-324 conditions 1 and 3: the Maps SDK's StreamLayer draws what is POSTed to a Graticula stream service.

Serve this folder over HTTP on another origin than the server (python -m http.server 8763), then

    python stream-drive.py <server> <stream id> <token or -> <shot.png> [where] [extent] [post-to]

It opens stream.html headless, waits until the layer view is connected, POSTs observations of twelve tracks to the
stream's broadcast door (at <post-to>, another node of a site, when given), waits until the layer view holds them,
takes a screenshot, POSTs every track moved and checks the layer view moved them. It prints what the SDK sent over the
WebSocket (the subscribe address, filter messages) and the first message it received, so the wire shape is observed
rather than assumed. BROWSER names the executable (Chrome or Brave; Edge is not used). The token is only sent in the
POST's Authorization header and to the page; it is never printed.
"""
import base64
import json
import os
import re
import ssl
import subprocess
import sys
import tempfile
import time
import urllib.parse
import urllib.request

import websocket

server, stream, token, shot = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
where = sys.argv[5] if len(sys.argv) > 5 and sys.argv[5] != "-" else None
extent = sys.argv[6] if len(sys.argv) > 6 and sys.argv[6] != "-" else None
post_to = sys.argv[7] if len(sys.argv) > 7 else server
token = None if token == "-" else token
page_url = "http://127.0.0.1:8763/stream.html?server=" + server + "&id=" + stream
# ANONYMOUS_PAGE=1: the page subscribes without a token (a public stream); the POSTs still carry it.
if token and os.environ.get("ANONYMOUS_PAGE") != "1":
    page_url += "&token=" + token
if where:
    page_url += "&where=" + urllib.parse.quote(where)
if extent:
    page_url += "&extent=" + extent

unverified = ssl._create_unverified_context()


def post(features):
    request = urllib.request.Request(
        f"{post_to}/rest/services/hosted/{stream}/StreamServer/broadcast", data=json.dumps(features).encode(),
        headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + token} if token else {})})
    return json.loads(urllib.request.urlopen(request, context=unverified).read())


def observations(step):
    # Twelve tracks on a ring around 29E 41N; even tracks fast, odd ones slow. Step 2 moves every track east.
    return [{"geometry": {"x": 29.0 + 0.3 * ((i % 4) - 1.5) + 0.05 * step, "y": 41.0 + 0.3 * ((i // 4) - 1)},
             "attributes": {"track_id": f"bus-{i:02d}", "speed": 60.0 if i % 2 == 0 else 8.0, "heading": 90}}
            for i in range(12)]


port = 9361
profile = tempfile.mkdtemp(prefix="stream-probe-")
browser = subprocess.Popen([
    os.environ.get("BROWSER", r"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    "--headless=new", "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--disable-extensions",
    "--no-first-run", "--ignore-certificate-errors", "--window-size=1100,800",
    f"--remote-debugging-port={port}", f"--user-data-dir={profile}", "about:blank"])
try:
    for _ in range(50):
        try:
            pages = json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/json"))
            page = next(p for p in pages if p.get("type") == "page")
            break
        except Exception:
            time.sleep(0.3)
    cdp = websocket.create_connection(page["webSocketDebuggerUrl"], suppress_origin=True)
    ids = iter(range(1, 10**6))
    events = []

    def call(method, **params):
        i = next(ids)
        cdp.send(json.dumps({"id": i, "method": method, "params": params}))
        while True:
            m = json.loads(cdp.recv())
            if m.get("id") == i:
                return m.get("result", {})
            if m.get("method", "").startswith("Network.webSocket"):
                events.append(m)

    def state():
        r = call("Runtime.evaluate", expression="JSON.stringify(window.__state || null)", returnByValue=True)
        return json.loads(r.get("result", {}).get("value") or "null")

    def until(test, seconds):
        start = time.time()
        while time.time() - start < seconds:
            s = state()
            if s and test(s):
                return s, time.time() - start
            time.sleep(0.1)
        return state(), None

    call("Page.enable")
    call("Network.enable")
    call("Page.navigate", url=page_url)
    s, waited = until(lambda s: s["ready"] and s["status"] == "connected", 60)
    print("connected:", waited is not None, "status", s and s.get("status"), "error", s and s.get("error"))
    if waited is None:
        sys.exit(1)

    time.sleep(0.5)
    expected = 12 if not where and not extent else None
    print("post 1:", post(observations(0)))
    s, took = until(lambda s: s["count"] >= (expected or 1) and (expected is None or s["count"] == expected), 15)
    time.sleep(1.0)
    s = state()
    print(f"after post 1: {s['count']} features drawn, within {took and round(took, 2)} s of the POST")
    print("tracks:", s["tracks"])
    png = call("Page.captureScreenshot", format="png")
    with open(shot, "wb") as f:
        f.write(base64.b64decode(png["data"]))

    first = {t[0]: t for t in s["tracks"]}
    print("post 2 (every track moved 0.05 east):", post(observations(1)))
    s, took = until(lambda s: s["tracks"] and all(t[2] != first.get(t[0], [None, None, t[2]])[2] for t in s["tracks"]), 15)
    print(f"after post 2: {s['count']} features, moved: {took is not None} ({took and round(took, 2)} s)")
    png = call("Page.captureScreenshot", format="png")
    with open(shot.replace(".png", "-moved.png"), "wb") as f:
        f.write(base64.b64decode(png["data"]))

    for e in events:
        p = e["params"]
        if e["method"] == "Network.webSocketCreated":
            print("socket:", re.sub(r"token=[^&]+", "token=***", p["url"]))
        elif e["method"] == "Network.webSocketFrameSent":
            print("sent:", p["response"]["payloadData"][:300])
    received = [e for e in events if e["method"] == "Network.webSocketFrameReceived"]
    print("frames received:", len(received))
    if received:
        print("first received:", received[0]["params"]["response"]["payloadData"][:300])
finally:
    browser.kill()
