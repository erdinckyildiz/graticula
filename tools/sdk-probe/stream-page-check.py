# Studio's stream screens, driven headless against a running server (ADR-324 §5.10). Prints no token or password.
#
#   python stream-page-check.py <root> <user> <password> <private stream id> <out dir>
#
# Checks what the UX review of 2026-12-08 found:
#   1. a private stream opened with only the browsing cookie (a new tab, a bookmark) connects, stays connected and
#      receives — the page trades the cookie for a token before it subscribes — and the connection state does not
#      flicker;
#   2. the same page signed out says the stream is private across the whole page, with a sign-in link back to it;
#   3. on a phone the map comes first;
#   4. a dot on the map names its track, and a row of the track list chooses its track and keeps its focus.
# Needs Python's playwright and Chrome. Exits non-zero on the first check that fails.
import json, ssl, sys, time, urllib.request
from playwright.sync_api import sync_playwright

root, user, password, stream, out = sys.argv[1:6]
ctx = ssl._create_unverified_context()

def token():
    r = urllib.request.urlopen(urllib.request.Request(f"{root}/rest/auth/login",
        data=json.dumps({"name": user, "password": password}).encode(), headers={"Content-Type": "application/json"}), context=ctx)
    return json.load(r)["token"]

def post(features):
    r = urllib.request.urlopen(urllib.request.Request(f"{root}/rest/services/hosted/{stream}/StreamServer/broadcast",
        data=json.dumps(features).encode(), headers={"Content-Type": "application/json", "Authorization": "Bearer " + bearer}), context=ctx)
    assert r.status == 200, r.status

def until(page, expression, timeout=10.0):
    # page.evaluate rather than wait_for_function: the page's policy refuses the eval the latter uses.
    deadline = time.time() + timeout
    while time.time() < deadline:
        if page.evaluate(expression):
            return
        time.sleep(0.2)
    raise AssertionError(f"not true within {timeout} s: {expression}")

def check(name, ok, detail=""):
    print(("ok   " if ok else "FAIL ") + name + (f" — {detail}" if detail else ""))
    if not ok:
        sys.exit(1)

bearer = token()
feats = [{"geometry": {"x": 28.9 + i * 0.03, "y": 41.0 + (i % 3) * 0.02}, "attributes": {"track_id": f"bus-{i:02d}"}} for i in range(15)]

with sync_playwright() as p:
    browser = p.chromium.launch(channel="chrome", headless=True,
                                args=["--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--ignore-certificate-errors"])

    # 1. Only the cookie: signed in through the server's own sign-in, then the tab's token taken away.
    signed = browser.new_context(ignore_https_errors=True, viewport={"width": 1366, "height": 860})
    page = signed.new_page()
    page.goto(f"{root}/studio/")
    status = page.evaluate("""async ([u, p]) => (await fetch('/rest/auth/login', { method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: u, password: p, remember: true }) })).status""",
        [user, password])
    check("signed in with a cookie", status == 200, str(status))
    page.evaluate("sessionStorage.clear()")
    page.goto(f"{root}/studio/stream.html?id={stream}")
    page.evaluate("""() => { window.__states = []; new MutationObserver(() => window.__states.push(document.getElementById('svState').textContent))
        .observe(document.getElementById('svState'), { childList: true, characterData: true, subtree: true }); }""")
    until(page, "document.getElementById('svState').textContent.startsWith('Connected')", 15)
    # One track alone first: the page's first fit centres the map on it, so the map's centre is its dot.
    post([{"geometry": {"x": 30.5, "y": 40.5}, "attributes": {"track_id": "solo"}}])
    until(page, "document.getElementById('svCounts').textContent.startsWith('1 observation')", 10)
    time.sleep(1.0)
    box = page.locator("#svMap").bounding_box()
    page.mouse.click(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
    until(page, "!document.getElementById('svSelected').hidden", 3)
    check("a dot names its track", page.text_content("#svSelected").startswith("solo"), page.text_content("#svSelected"))
    post(feats)
    until(page, "document.getElementById('svCounts').textContent.startsWith('16 observations')", 10)
    time.sleep(10)
    states = page.evaluate("window.__states")
    check("a cookie-only private page connects and receives", True, page.text_content("#svCounts"))
    check("its connection state does not flicker", not any(s.startswith("Disconnected") for s in states), json.dumps(states))
    check("the list says how many more", "+4 more tracks" in page.text_content("#svTracks"), page.text_content("#svTracks .more"))

    # 4. A row chooses its track; a dot does too.
    page.click("#svTracks button[data-track='bus-05']")
    until(page, "document.querySelector(\"#svTracks button[data-track='bus-05']\").getAttribute('aria-pressed') === 'true'", 3)
    check("a row chooses its track", page.text_content("#svSelected").startswith("bus-05"), page.text_content("#svSelected"))
    check("the row keeps focus through the list's redraws", page.evaluate("document.activeElement.dataset.track") == "bus-05")
    time.sleep(2.5)  # the fit animates and the tiles load
    page.screenshot(path=f"{out}/stream-chosen-1366.png")
    signed.close()

    # 2. Signed out: the stream is private, said across the page, with a way back.
    anonymous = browser.new_context(ignore_https_errors=True, viewport={"width": 1366, "height": 860})
    page = anonymous.new_page()
    page.goto(f"{root}/studio/stream.html?id={stream}")
    until(page, "!!document.getElementById('svProblem')", 10)
    text = page.text_content("#svProblem")
    width = page.evaluate("document.getElementById('svProblem').getBoundingClientRect().width")
    href = page.get_attribute("#svProblem a", "href")
    check("signed out it says the stream is private", text.strip() == "This stream is private. Sign in to see it. Sign in", text)
    check("across the page, not the panel's column", width > 600, f"{width:.0f} px")
    check("and signing in comes back to the stream", href == f"/studio/#/item/{stream}", href)
    page.screenshot(path=f"{out}/stream-private-signed-out-1366.png")
    anonymous.close()

    # 3. A phone: the map first.
    phone = browser.new_context(ignore_https_errors=True, viewport={"width": 390, "height": 844}, device_scale_factor=2)
    page = phone.new_page()
    page.goto(f"{root}/studio/")
    page.evaluate("t => sessionStorage.setItem('gis-token', t)", bearer)
    page.goto(f"{root}/studio/stream.html?id={stream}")
    until(page, "document.getElementById('svState').textContent.startsWith('Connected')", 15)
    top = page.evaluate("document.getElementById('svMap').getBoundingClientRect().top")
    check("on a phone the map comes first", top < 120, f"its top at {top:.0f} px")
    check("and nothing is wider than the phone", not page.evaluate("document.documentElement.scrollWidth > innerWidth"))
    page.screenshot(path=f"{out}/stream-phone-390.png", full_page=True)
    phone.close()
    browser.close()
