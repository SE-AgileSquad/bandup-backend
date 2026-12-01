#!/usr/bin/env bash

set -euo pipefail

umask 077

container="${BANDUP_DB_CONTAINER:-bandup-prod-db-1}"
database="${BANDUP_DB_NAME:-bandup}"
user="${BANDUP_DB_USER:-bandup}"
backup_dir="${BANDUP_BACKUP_DIR:-/home/fpna/backups/bandup-postgres}"
retention_days="${BANDUP_BACKUP_RETENTION_DAYS:-7}"
timestamp="$(date -u +%Y%m%dT%H%M%SZ)"
target="$backup_dir/bandup-$timestamp.dump"
partial="$target.partial"

mkdir -p "$backup_dir"
trap 'rm -f "$partial"' EXIT

docker inspect "$container" >/dev/null
docker exec "$container" pg_dump \
  --username "$user" \
  --dbname "$database" \
  --format custom \
  --no-owner \
  --no-privileges >"$partial"

test -s "$partial"
docker exec -i "$container" pg_restore --list <"$partial" >/dev/null
mv "$partial" "$target"
trap - EXIT

find "$backup_dir" -type f -name 'bandup-*.dump' -mtime "+$retention_days" -delete
printf 'Created %s\n' "$target"
