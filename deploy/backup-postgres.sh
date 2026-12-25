#!/bin/sh
# Daily PostgreSQL backup script for Kutuva (Store + Payments databases).
# Environment variables:
#   PGHOST (default: db), PGUSER (default: store), PGPASSWORD (required)
#   BACKUP_DIR (default: /backups), RETENTION_DAYS (default: 14)

set -eu

PGHOST="${PGHOST:-db}"
PGUSER="${PGUSER:-store}"
BACKUP_DIR="${BACKUP_DIR:-/backups}"
RETENTION_DAYS="${RETENTION_DAYS:-14}"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"

mkdir -p "$BACKUP_DIR"

for DB in kutuva kutuva_payments; do
  OUT="${BACKUP_DIR}/${DB}_${STAMP}.sql.gz"
  echo "[backup] Dumping ${DB} -> ${OUT}"
  pg_dump -h "$PGHOST" -U "$PGUSER" --no-owner --no-privileges "$DB" | gzip -9 > "${OUT}.tmp"
  mv "${OUT}.tmp" "$OUT"
done

echo "[backup] Pruning backups older than ${RETENTION_DAYS} days"
find "$BACKUP_DIR" -type f -name '*.sql.gz' -mtime "+${RETENTION_DAYS}" -delete
echo "[backup] Completed ${STAMP}"
