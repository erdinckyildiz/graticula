#!/bin/bash
# ADR-319 §5.9: a datastore volume made with the standby override allows replication from its peer. Run by the image's
# entrypoint once, when it initialises an empty volume; datastore-ha.sh does the same for a volume made before.
set -e
echo "host replication all all scram-sha-256" >> "$PGDATA/pg_hba.conf"
# And the settings, in postgresql.conf rather than only on the command line: pg_rewind reads wal_log_hints from
# pg_control, which records what the last server on these files ran with -- including the single-user recovery pg_rewind
# runs itself, which reads this file and no command line (found on Docker 2026-12-10; datastore-ha.sh says more).
printf '\n# graticula standby (ADR-319)\nwal_level = replica\nwal_log_hints = on\nhot_standby = on\nmax_wal_senders = 10\nwal_keep_size = 512MB\n' \
  >> "$PGDATA/postgresql.conf"
