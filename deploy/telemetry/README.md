# Installation reports — the receiving side

What a Graticula server sends, and what graticula.com keeps of it. The decision and its reasons are
[ADR-352](../../docs/adr/ADR-352-a-server-tells-graticula-com-it-is-running.md).

## What a server sends

Ten minutes after it first starts, and then once a week, one request:

```http
POST https://graticula.com/telemetry/v1/ping
Content-Type: application/json

{"id": "<32 random hex characters, made once and kept in the platform store>", "version": "2.0.12", "event": "install"}
```

`event` is `install` the first time and `running` after that. Nothing else is sent: no host name, no organization, no
counts, no configuration. **`GRATICULA_TELEMETRY=off`** turns it off, and it is off wherever `CI` is set. The server's
log says at every start which it is.

## What is kept

For each id: the version, when it was first and last seen, how many reports, the **country, city and coordinates**
the request's address is in, the **network** it is in with its last part cut off (`85.105.12.0/24`; a /48 for IPv6),
and the **provider** that holds that network with its AS number. The place comes from
[DB-IP's free city database](https://db-ip.com/db/download/ip-to-city-lite) and the provider from
[its free ASN database](https://db-ip.com/db/download/ip-to-asn-lite), both on the same machine. **The whole address is
not stored and not written to the log.** An install not seen for a year is deleted. The owner sees every install at
`/telemetry/map`, behind a password: a map, tallies by version, provider and country, and one row per install.

## Running it

`app.py` and `map.html` are the whole service. On the project's VPS it runs beside the site's nginx (`/opt/graticula-site`):

```yaml
  telemetry:
    build: ./telemetry          # this directory, copied
    restart: unless-stopped
    read_only: true
    env_file: ./telemetry.env   # TELEMETRY_USER, TELEMETRY_PASSWORD; chmod 600, not in any repository
    volumes:
      - ./telemetry-data:/data  # installs.sqlite, dbip-city-lite.mmdb and dbip-asn-lite.mmdb
```

and the site's nginx passes `/telemetry/` on to it (`nginx-telemetry.conf`). Both databases are replaced monthly, from
`https://download.db-ip.com/free/dbip-city-lite-YYYY-MM.mmdb.gz` and `.../dbip-asn-lite-YYYY-MM.mmdb.gz`; they are
licensed CC BY 4.0, which is why the page names DB-IP. The receiver reads them at start, so restart it after a swap.

## Its copies

At the first report of each day the receiver writes `backups/installs-YYYY-MM-DD.sqlite` beside its database, by SQLite's
own online copy, and keeps the last fourteen. To go back to one: stop the container, copy it over `installs.sqlite`, start
it. They are on the same disk, so losing the machine loses them; every server still running reports again within a week,
and what is lost then is the first-seen dates and the installs that had stopped.
