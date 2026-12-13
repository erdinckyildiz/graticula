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

For each id: the version, when it was first and last seen, how many reports, and the **country, city and coordinates**
the request's address is in, looked up in [DB-IP's free city database](https://db-ip.com/db/download/ip-to-city-lite)
on the same machine. **The address is not stored and not written to the log.** The owner sees the installs on a map at
`/telemetry/map`, behind a password.

## Running it

`app.py` and `map.html` are the whole service. On the project's VPS it runs beside the site's nginx (`/opt/graticula-site`):

```yaml
  telemetry:
    build: ./telemetry          # this directory, copied
    restart: unless-stopped
    read_only: true
    env_file: ./telemetry.env   # TELEMETRY_USER, TELEMETRY_PASSWORD; chmod 600, not in any repository
    volumes:
      - ./telemetry-data:/data  # installs.sqlite and dbip-city-lite.mmdb
```

and the site's nginx passes `/telemetry/` on to it (`nginx-telemetry.conf`). The city database is replaced monthly
from `https://download.db-ip.com/free/dbip-city-lite-YYYY-MM.mmdb.gz`; it is licensed CC BY 4.0, which is why the map
names DB-IP.
