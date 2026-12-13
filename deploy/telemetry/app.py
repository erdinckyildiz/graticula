"""
graticula.com's receiver for installation reports — ADR-352.

A Graticula server POSTs {"id", "version", "event"} to /telemetry/v1/ping once, ten minutes after it first starts, and
then weekly. This keeps, per id: the version, the first and last time seen, and the country, city and coordinates its
address is in, looked up in a geolocation database on this machine. **The address itself is not stored and not
logged.** /telemetry/map shows the installs to the owner, behind basic authentication.

Standard library only, apart from `maxminddb` to read the database. Configuration, from the environment:
  TELEMETRY_DB        the SQLite file (default /data/installs.sqlite)
  TELEMETRY_GEO       the city database, MaxMind format (default /data/dbip-city-lite.mmdb)
  TELEMETRY_USER      the map page's user name
  TELEMETRY_PASSWORD  the map page's password; with none set, the page is not served
  TELEMETRY_PORT      the port to listen on (default 8080)
"""
import base64
import hmac
import ipaddress
import json
import os
import re
import sqlite3
import threading
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

try:
    import maxminddb
except ImportError:  # the page still answers; places are unknown
    maxminddb = None

DB = os.environ.get("TELEMETRY_DB", "/data/installs.sqlite")
GEO = os.environ.get("TELEMETRY_GEO", "/data/dbip-city-lite.mmdb")
USER = os.environ.get("TELEMETRY_USER", "")
PASSWORD = os.environ.get("TELEMETRY_PASSWORD", "")
# A ceiling, so a flood of made-up ids cannot fill the disk.
MOST = 100_000
ID = re.compile(r"^[0-9a-f]{32}$")
VERSION = re.compile(r"^[0-9A-Za-z.\-]{1,40}$")
EVENTS = {"install", "running"}

lock = threading.Lock()
geo = maxminddb.open_database(GEO) if maxminddb and os.path.exists(GEO) else None


def connect():
    db = sqlite3.connect(DB)
    db.execute("""create table if not exists installs (
        id text primary key, version text not null, first_seen text not null, last_seen text not null,
        reports integer not null default 1, country text, city text, lat real, lon real)""")
    return db


def place(address):
    """Country code, city and coordinates for an address, or Nones; the address goes no further than this function."""
    if geo is None or not address:
        return None, None, None, None
    try:
        ip = ipaddress.ip_address(address)
        if ip.is_private or ip.is_loopback:
            return None, None, None, None
        found = geo.get(str(ip)) or {}
    except ValueError:
        return None, None, None, None
    country = (found.get("country") or {}).get("iso_code")
    city = ((found.get("city") or {}).get("names") or {}).get("en")
    where = found.get("location") or {}
    # Two decimals: about a kilometre, which is what a city-level database means anyway.
    lat = round(where["latitude"], 2) if "latitude" in where else None
    lon = round(where["longitude"], 2) if "longitude" in where else None
    return country, city, lat, lon


def record(body, address):
    if not isinstance(body, dict):
        return 400
    id_, version, event = body.get("id"), body.get("version"), body.get("event")
    if not (isinstance(id_, str) and ID.match(id_) and isinstance(version, str) and VERSION.match(version) and event in EVENTS):
        return 400
    country, city, lat, lon = place(address)
    now = datetime.now(timezone.utc).isoformat(timespec="seconds")
    with lock:
        db = connect()
        try:
            known = db.execute("select 1 from installs where id = ?", (id_,)).fetchone()
            if known:
                db.execute("""update installs set version = ?, last_seen = ?, reports = reports + 1,
                    country = coalesce(?, country), city = coalesce(?, city), lat = coalesce(?, lat), lon = coalesce(?, lon)
                    where id = ?""", (version, now, country, city, lat, lon, id_))
            else:
                if db.execute("select count(*) from installs").fetchone()[0] >= MOST:
                    return 503
                db.execute("insert into installs values (?, ?, ?, ?, 1, ?, ?, ?, ?)", (id_, version, now, now, country, city, lat, lon))
            db.commit()
        finally:
            db.close()
    return 204


def summary():
    with lock:
        db = connect()
        try:
            rows = db.execute("select version, first_seen, last_seen, country, city, lat, lon from installs").fetchall()
        finally:
            db.close()
    now = datetime.now(timezone.utc)
    points, versions, running = [], {}, 0
    for version, first, last, country, city, lat, lon in rows:
        recent = (now - datetime.fromisoformat(last)).days < 14
        running += recent
        versions[version] = versions.get(version, 0) + 1
        points.append({"version": version, "first": first, "last": last, "country": country, "city": city,
                       "lat": lat, "lon": lon, "running": recent})
    return {"installs": len(rows), "running": running, "versions": versions, "points": points}


PAGE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "map.html")


class Handler(BaseHTTPRequestHandler):
    server_version = "graticula-telemetry"

    def log_message(self, format, *args):
        # The default log line starts with the client's address; this one does not.
        print(f"{self.command} {self.path.split('?')[0]} {args[1] if len(args) > 1 else ''}", flush=True)

    def address(self):
        # Behind graticula.com's own nginx, which passes on what Caddy set: the client's address, not one the client chose.
        return (self.headers.get("X-Real-IP") or self.client_address[0]).strip()

    def send(self, status, body=b"", kind="application/json"):
        self.send_response(status)
        if body:
            self.send_header("Content-Type", kind)
            self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if body:
            self.wfile.write(body)

    def owner(self):
        if not PASSWORD:
            return False
        given = self.headers.get("Authorization", "")
        want = "Basic " + base64.b64encode(f"{USER}:{PASSWORD}".encode()).decode()
        return hmac.compare_digest(given.encode(), want.encode())

    def do_POST(self):
        if self.path != "/telemetry/v1/ping":
            return self.send(404)
        length = int(self.headers.get("Content-Length") or 0)
        if length <= 0 or length > 1024:
            return self.send(400)
        try:
            body = json.loads(self.rfile.read(length))
        except (ValueError, UnicodeDecodeError):
            return self.send(400)
        self.send(record(body, self.address()))

    def do_GET(self):
        path = self.path.split("?")[0]
        if path in ("/telemetry/map", "/telemetry/map.json"):
            if not self.owner():
                self.send_response(401)
                self.send_header("WWW-Authenticate", 'Basic realm="Graticula installs"')
                self.end_headers()
                return
            if path.endswith(".json"):
                return self.send(200, json.dumps(summary()).encode())
            with open(PAGE, "rb") as f:
                return self.send(200, f.read(), "text/html; charset=utf-8")
        if path == "/telemetry/health":
            return self.send(200, b'{"ok":true}')
        self.send(404)


if __name__ == "__main__":
    connect().close()
    port = int(os.environ.get("TELEMETRY_PORT", "8080"))
    print(f"listening on {port}; places {'from ' + os.path.basename(GEO) if geo else 'unknown (no database)'}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()
