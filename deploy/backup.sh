#!/usr/bin/env bash
# Makes one complete, consistent backup of the store while it keeps running:
# a SQLite-safe copy of the database plus every uploaded file and the login keys.
#
#   bash deploy/backup.sh                    # writes to /var/backups/beatstore
#   BACKUP_DIR=/somewhere bash deploy/backup.sh
#
# Nightly at 4:15 am (run `sudo crontab -e` and add):
#   15 4 * * * cd /opt/beatstore && bash deploy/backup.sh >> /var/log/beatstore-backup.log 2>&1
#
# A backup on the same server does not survive losing the server. Copy the newest
# archive somewhere else regularly (see DEPLOYMENT.md, "Backups").
set -euo pipefail
BACKUP_DIR=${BACKUP_DIR:-/var/backups/beatstore}
KEEP_DAYS=${KEEP_DAYS:-14}
VOLUME=${VOLUME:-beatstore_store-data}
stamp=$(date -u +%Y%m%d-%H%M%S)

mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"
docker volume inspect "$VOLUME" >/dev/null

docker run --rm \
  -v "$VOLUME":/data \
  -v "$BACKUP_DIR":/backup \
  -e STAMP="$stamp" \
  alpine:3 sh -euc '
    apk add --no-cache sqlite >/dev/null
    work=$(mktemp -d)
    # Online backup API: consistent even while the store is taking orders.
    sqlite3 /data/store.db ".backup $work/store.db"
    [ "$(sqlite3 "$work/store.db" "PRAGMA integrity_check;")" = ok ]
    tar -C /data --exclude=./store.db --exclude=./store.db-wal --exclude=./store.db-shm -cf "$work/files.tar" .
    tar -C "$work" -czf "/backup/beatstore-$STAMP.tar.gz" store.db files.tar
    chmod 600 "/backup/beatstore-$STAMP.tar.gz"
    rm -rf "$work"
  '

find "$BACKUP_DIR" -name 'beatstore-*.tar.gz' -mtime +"$KEEP_DAYS" -delete
echo "$(date -u +%FT%TZ) backup ok: $BACKUP_DIR/beatstore-$stamp.tar.gz ($(du -h "$BACKUP_DIR/beatstore-$stamp.tar.gz" | cut -f1))"
