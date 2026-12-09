#!/bin/bash
# ADR-319 §5.9: what a datastore container of a primary-and-standby pair does before PostgreSQL's own entrypoint.
#
#   - On an empty volume of the standby: wait for the peer to be a primary, then clone it (pg_basebackup -R).
#   - On a volume that was a primary, when the peer is now a primary on a newer timeline: this is the old primary coming
#     back after a failover. Rewind it against the new one (pg_rewind -R) so it starts as the new one's standby, as
#     ArcGIS Data Store's former primary becomes the standby. Without this it would start read-write on the old
#     timeline; the server refuses and fences such a host (§5.3, §5.6), but it would still be no use to anybody.
#   - Otherwise: start as the files say.
#
# Run on Docker 2026-12-10 (ADR-319 condition 7, D-494): a clean pair, the primary container killed, the standby
# promoted by the server, the old container started again and rewound into the new primary's standby.
set -euo pipefail

PGDATA="${PGDATA:-/var/lib/postgresql/data}"
PEER="${GIS_STANDBY_PEER:?GIS_STANDBY_PEER names the other datastore container}"
ROLE="${GIS_STANDBY_ROLE:-primary}"
export PGPASSWORD="${POSTGRES_PASSWORD:-}"

ask_peer() {
  psql -h "$PEER" -U "$POSTGRES_USER" -d postgres -tAc "$1" 2>/dev/null || true
}

peer_is_primary() {
  [ "$(ask_peer 'select not pg_is_in_recovery()')" = "t" ]
}

peer_timeline() {
  ask_peer "select ('x' || substr(pg_walfile_name(pg_current_wal_lsn()), 1, 8))::bit(32)::int"
}

own_timeline() {
  gosu postgres pg_controldata "$PGDATA" | awk -F: '/Latest checkpoint.s TimeLineID/ { gsub(/ /, "", $2); print $2 }'
}

# One line of pg_controldata, by its label: `control wal_log_hints` reads "wal_log_hints setting: on".
control() {
  gosu postgres pg_controldata "$PGDATA" | awk -F: -v key="$1" 'index($1, key) == 1 { gsub(/ /, "", $2); print $2 }'
}

# What replication and a later rewind need, in the volume's postgresql.conf (20-replication.sh writes the same block on
# a new volume). Appended once; a later line wins in postgresql.conf, so an operator's own value goes after it.
persist_settings() {
  if ! grep -q '^# graticula standby (ADR-319)' "$PGDATA/postgresql.conf"; then
    printf '\n# graticula standby (ADR-319)\nwal_level = replica\nwal_log_hints = on\nhot_standby = on\nmax_wal_senders = 10\nwal_keep_size = 512MB\n' \
      >> "$PGDATA/postgresql.conf"
  fi
}

if [ ! -s "$PGDATA/PG_VERSION" ]; then
  if [ "$ROLE" = "standby" ]; then
    echo "datastore-ha: empty volume; cloning the primary at $PEER"
    until peer_is_primary; do sleep 2; done
    mkdir -p "$PGDATA" && chown postgres:postgres "$PGDATA" && chmod 700 "$PGDATA"
    gosu postgres pg_basebackup -h "$PEER" -U "$POSTGRES_USER" -D "$PGDATA" -R -X stream -c fast
  fi
else
  # <b>The settings live in the volume's own postgresql.conf, not only on the command line below.</b> pg_rewind reads
  # wal_log_hints from pg_control, and pg_control records what the last server to run on these files ran with. The
  # first run on Docker (2026-12-10) found the command line was not enough: a primary killed with SIGKILL is not shut
  # down cleanly, so pg_rewind first finishes its crash recovery in single-user mode -- reading postgresql.conf and
  # nothing else -- and that run wrote `wal_log_hints = off` into pg_control. pg_rewind then refused with "target
  # server needs to use either data checksums or wal_log_hints = on", and the container restarted into the same
  # refusal for ever.
  persist_settings
  if [ ! -f "$PGDATA/standby.signal" ] && peer_is_primary; then
    theirs="$(peer_timeline)"
    mine="$(own_timeline)"
    if [ -n "$theirs" ] && [ -n "$mine" ] && [ "$theirs" -gt "$mine" ]; then
      echo "datastore-ha: $PEER is the primary on timeline $theirs and this volume is on $mine; rewinding to follow it"
      if [ "$(control wal_log_hints)" != "on" ] && [ "$(control 'Data page checksum version')" = "0" ]; then
        # A volume whose last run was without the setting (one made by the first form of this file): one single-user
        # start and stop with postgresql.conf as it now is records it. It writes nothing a client sees, on a timeline
        # the rewind is about to discard.
        echo "datastore-ha: pg_control says wal_log_hints is off; recording it before the rewind"
        gosu postgres postgres --single -D "$PGDATA" postgres < /dev/null > /dev/null
      fi
      if ! gosu postgres pg_rewind -D "$PGDATA" \
        --source-server="host=$PEER user=$POSTGRES_USER password=$PGPASSWORD dbname=postgres" --write-recovery-conf; then
        # Starting anyway would bring back a primary on the old timeline, which the server refuses and fences (§5.3,
        # §5.6) and which helps nobody. A re-clone is the fallback (§5.8) and it discards this volume, so it is the
        # operator's to choose: stop this container, remove its volume, start it, and it clones the peer.
        echo "datastore-ha: pg_rewind failed; this volume cannot follow $PEER. ADR-319 §5.8: remove this container's" \
          "volume and start it again to clone $PEER instead." >&2
        exit 1
      fi
    fi
  fi
fi

# Replication from the peer, on a volume made before the standby was added (a new one gets it from 20-replication.sh).
if [ -s "$PGDATA/PG_VERSION" ] && ! grep -q '^host[[:space:]]\+replication' "$PGDATA/pg_hba.conf"; then
  echo "host replication all all scram-sha-256" >> "$PGDATA/pg_hba.conf"
fi

exec docker-entrypoint.sh postgres \
  -c wal_level=replica -c wal_log_hints=on -c hot_standby=on -c max_wal_senders=10 -c wal_keep_size=512MB
