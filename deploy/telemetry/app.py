"""
graticula.com's receiver for installation reports — ADR-352.

A Graticula server POSTs {"id", "version", "event"} to /telemetry/v1/ping once, ten minutes after it first starts, and
then weekly. This keeps, per id: the version, the first and last time seen, the country, city and coordinates its
address is in, the network the address belongs to with its last part cut off (a /24 for IPv4, a /48 for IPv6) and the
name of the provider that holds that network — both looked up in databases on this machine. **The whole address is not
stored and not logged.** An install not seen for a year is deleted. /telemetry/map shows the installs to the owner,
behind basic authentication. The network and provider are owner decision 2026-12-14 (ADR-352 §5.7).

Standard library only, apart from `maxminddb` to read the database. Configuration, from the environment:
  TELEMETRY_DB        the SQLite file (default /data/installs.sqlite)
  TELEMETRY_GEO       the city database, MaxMind format (default /data/dbip-city-lite.mmdb)
  TELEMETRY_ASN       the provider database, MaxMind format (default /data/dbip-asn-lite.mmdb)
  TELEMETRY_USER      the map page's user name
  TELEMETRY_PASSWORD  the map page's password; with none set, the page is not served
  TELEMETRY_BACKUPS   where the daily copies go (default backups/ beside the SQLite file)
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
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

try:
    import maxminddb
except ImportError:  # the page still answers; places are unknown
    maxminddb = None

DB = os.environ.get("TELEMETRY_DB", "/data/installs.sqlite")
GEO = os.environ.get("TELEMETRY_GEO", "/data/dbip-city-lite.mmdb")
ASN = os.environ.get("TELEMETRY_ASN", "/data/dbip-asn-lite.mmdb")
USER = os.environ.get("TELEMETRY_USER", "")
PASSWORD = os.environ.get("TELEMETRY_PASSWORD", "")
# A ceiling, so a flood of made-up ids cannot fill the disk.
MOST = 100_000
# How long an install that has stopped reporting is kept: its network is personal data in some readings of the GDPR,
# and a year is long enough to see a server that is only started now and then.
KEPT_DAYS = 365
# A copy of the installs a day, beside them, and how many days' copies are kept: few, because a copy also keeps an
# install that has been deleted since (ADR-352 condition 2).
BACKUPS = os.environ.get("TELEMETRY_BACKUPS", os.path.join(os.path.dirname(DB) or ".", "backups"))
KEPT_BACKUPS = 14
ID = re.compile(r"^[0-9a-f]{32}$")
VERSION = re.compile(r"^[0-9A-Za-z.\-]{1,40}$")
EVENTS = {"install", "running"}

lock = threading.Lock()
geo = maxminddb.open_database(GEO) if maxminddb and os.path.exists(GEO) else None
asn = maxminddb.open_database(ASN) if maxminddb and os.path.exists(ASN) else None


def connect():
    db = sqlite3.connect(DB)
    db.execute("""create table if not exists installs (
        id text primary key, version text not null, first_seen text not null, last_seen text not null,
        reports integer not null default 1, country text, city text, lat real, lon real)""")
    have = {row[1] for row in db.execute("pragma table_info(installs)")}
    for column, kind in (("network", "text"), ("provider", "text"), ("asn", "integer")):
        if column not in have:
            db.execute(f"alter table installs add column {column} {kind}")
    return db


def copy_of_today():
    return os.path.join(BACKUPS, f"installs-{datetime.now(timezone.utc):%Y-%m-%d}.sqlite")


def back_up():
    """Copies the database as today's, and removes the copies over fourteen."""
    target = copy_of_today()
    os.makedirs(BACKUPS, exist_ok=True)
    part = target + ".part"
    source, copy = sqlite3.connect(DB), sqlite3.connect(part)
    try:
        source.backup(copy)
    finally:
        copy.close()
        source.close()
    os.replace(part, target)
    kept = sorted(name for name in os.listdir(BACKUPS) if re.fullmatch(r"installs-\d{4}-\d\d-\d\d\.sqlite", name))
    for name in kept[:-KEPT_BACKUPS]:
        os.remove(os.path.join(BACKUPS, name))


def public(address):
    """The address as an ip_address when it is a public one, else None."""
    try:
        ip = ipaddress.ip_address(address)
    except ValueError:
        return None
    return None if ip.is_private or ip.is_loopback or ip.is_link_local else ip


def network(address):
    """The network an address is in with its last part cut off: 85.105.12.0/24, 2a01:4f8:1::/48. Never the address."""
    ip = public(address)
    if ip is None:
        return None
    return str(ipaddress.ip_network(f"{ip}/{24 if ip.version == 4 else 48}", strict=False))


def provider(address):
    """The name and number of the autonomous system an address is in, or Nones."""
    ip = public(address)
    if asn is None or ip is None:
        return None, None
    found = asn.get(str(ip)) or {}
    return found.get("autonomous_system_organization"), found.get("autonomous_system_number")


def place(address):
    """Country code, city and coordinates for an address, or Nones; the address goes no further than this function."""
    ip = public(address)
    if geo is None or ip is None:
        return None, None, None, None
    found = geo.get(str(ip)) or {}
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
    net = network(address)
    held_by, number = provider(address)
    now = datetime.now(timezone.utc).isoformat(timespec="seconds")
    with lock:
        db = connect()
        try:
            known = db.execute("select 1 from installs where id = ?", (id_,)).fetchone()
            if known:
                db.execute("""update installs set version = ?, last_seen = ?, reports = reports + 1,
                    country = coalesce(?, country), city = coalesce(?, city), lat = coalesce(?, lat), lon = coalesce(?, lon),
                    network = coalesce(?, network), provider = coalesce(?, provider), asn = coalesce(?, asn)
                    where id = ?""", (version, now, country, city, lat, lon, net, held_by, number, id_))
            else:
                if db.execute("select count(*) from installs").fetchone()[0] >= MOST:
                    return 503
                db.execute("""insert into installs (id, version, first_seen, last_seen, reports, country, city, lat, lon,
                    network, provider, asn) values (?, ?, ?, ?, 1, ?, ?, ?, ?, ?, ?, ?)""",
                    (id_, version, now, now, country, city, lat, lon, net, held_by, number))
            db.commit()
            # Once a day: installs a year silent go, whether or not anybody opens the map, and what is left is copied.
            try:
                if not os.path.exists(copy_of_today()):
                    forget(db)
                    back_up()
            except (OSError, sqlite3.Error) as error:
                print(f"The day's copy was not made: {error}", flush=True)
        finally:
            db.close()
    return 204


def forget(db):
    """Deletes the installs not seen for a year."""
    cutoff = (datetime.now(timezone.utc) - timedelta(days=KEPT_DAYS)).isoformat(timespec="seconds")
    db.execute("delete from installs where last_seen < ?", (cutoff,))
    db.commit()


def summary():
    with lock:
        db = connect()
        try:
            forget(db)
            rows = db.execute("""select id, version, first_seen, last_seen, reports, country, city, lat, lon, network,
                provider, asn from installs order by last_seen desc""").fetchall()
        finally:
            db.close()
    now = datetime.now(timezone.utc)
    points, versions, running = [], {}, 0
    providers, countries = {}, {}
    for id_, version, first, last, reports, country, city, lat, lon, net, held_by, number in rows:
        recent = (now - datetime.fromisoformat(last)).days < 14
        running += recent
        versions[version] = versions.get(version, 0) + 1
        if held_by:
            providers[held_by] = providers.get(held_by, 0) + 1
        if country:
            countries[country] = countries.get(country, 0) + 1
        # The id's first eight characters tell two installs apart on the page; the whole of it is nobody's business there.
        points.append({"id": id_[:8], "version": version, "first": first, "last": last, "reports": reports,
                       "country": country, "city": city, "lat": lat, "lon": lon, "network": net,
                       "provider": held_by, "asn": number, "running": recent})
    return {"installs": len(rows), "running": running, "versions": versions, "providers": providers,
            "countries": countries, "points": points}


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
    print(f"listening on {port}; places {'from ' + os.path.basename(GEO) if geo else 'unknown (no database)'}; "
          f"providers {'from ' + os.path.basename(ASN) if asn else 'unknown (no database)'}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()
