#!/usr/bin/env bash
# Restores a backup made by backup.sh into a Docker volume.
#
# Practice restore (safe; does not touch the live store):
#   bash deploy/restore.sh /var/backups/beatstore/beatstore-YYYYMMDD-HHMMSS.tar.gz beatstore_restore-test
#   docker run --rm -p 127.0.0.1:8081:8080 -v beatstore_restore-test:/data \
#     -e Storage__Root=/data -e AllowedHosts=localhost beatstore:latest
#   (then, from your computer: ssh -L 8081:localhost:8081 you@server and open http://localhost:8081)
#
# Real recovery into the live volume: stop the app first, and pass --replace-live.
#   docker compose -f deploy/docker-compose.yml --env-file deploy/.env stop app
#   bash deploy/restore.sh <archive> beatstore_store-data --replace-live
#   docker compose -f deploy/docker-compose.yml --env-file deploy/.env start app
set -euo pipefail
archive=${1:?Usage: restore.sh <backup.tar.gz> <target-volume> [--replace-live]}
target=${2:?Give a target volume name}
[[ -f "$archive" ]] || { echo "No such backup: $archive" >&2; exit 1; }

if [[ "$target" == beatstore_store-data && "${3:-}" != --replace-live ]]; then
  echo "Refusing to overwrite the live store volume without --replace-live." >&2
  exit 1
fi
if [[ "$target" == beatstore_store-data ]] && docker ps --format '{{.Names}}' | grep -q '^beatstore-app'; then
  echo "Stop the app before restoring into the live volume." >&2
  exit 1
fi

docker volume create "$target" >/dev/null
dir=$(cd "$(dirname "$archive")" && pwd); file=$(basename "$archive")
docker run --rm -v "$target":/data -v "$dir":/backup:ro -e FILE="$file" alpine:3 sh -euc '
  work=$(mktemp -d)
  tar -C "$work" -xzf "/backup/$FILE"
  find /data -mindepth 1 -delete
  tar -C /data -xf "$work/files.tar"
  cp "$work/store.db" /data/store.db
  # The store runs as the image user "app" (uid 1654).
  chown -R 1654:1654 /data
  chmod 700 /data
  rm -rf "$work"
'
echo "Restored $file into volume $target."
