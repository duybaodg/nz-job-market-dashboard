#!/usr/bin/env bash
# Round 25 (P2): weekly logical backup of the tables that cannot be rebuilt
# from a crawl.
#
# Jobs, crawl runs and raw pages are deliberately excluded: they can be
# re-crawled. These tables are the accumulated history, review decisions and
# provenance that would be lost forever.
#
# Usage:
#   ./scripts/backup-essential-tables.sh
#
# The script is safe to run manually and repeatedly. Each run writes an atomic
# dated dump, verifies the gzip stream, and keeps the eight newest weekly files.
# The host crontab entry is installed separately (Sunday 05:00 Pacific/Auckland).
set -euo pipefail
umask 077

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BACKUP_DIR="${NZJOBS_BACKUP_DIR:-/home/baoduy9106/backups/nzjobs}"
DB_USER="${POSTGRES_USER:-postgres}"
DB_NAME="${POSTGRES_DB:-nz_job_market}"
STAMP="$(date +%Y%m%d)"
TARGET="${BACKUP_DIR}/nzjobs-essential-${STAMP}.sql.gz"
KEEP=8

TABLES=(
  listing_snapshots
  listing_snapshot_runs
  registry_events
  classification_reviews
  employers
  employer_aliases
  employer_alias_reviews
  employer_audit_events
  job_sources
  duplicate_groups
  duplicate_review_candidates
)

log() {
  printf '[%s] %s\n' "$(date '+%Y-%m-%d %H:%M:%S %Z')" "$*"
}

install -d -m 700 "$BACKUP_DIR"

# Serialise manual and cron runs. If another copy is already running, this
# invocation is a successful no-op rather than a competing pg_dump.
if command -v flock >/dev/null 2>&1; then
  exec 9>"${BACKUP_DIR}/.nzjobs-backup.lock"
  if ! flock -n 9; then
    log "another backup is already running; nothing to do"
    exit 0
  fi
fi

cd "$REPO_ROOT"

table_args=()
for table in "${TABLES[@]}"; do
  table_args+=(-t "$table")
done

tmp="$(mktemp "${BACKUP_DIR}/.nzjobs-essential-XXXXXX.sql.gz")"
cleanup() {
  rm -f -- "$tmp"
}
trap cleanup EXIT

log "dumping essential tables from ${DB_NAME} to ${TARGET}"
if ! docker compose exec -T postgres pg_dump \
      -U "$DB_USER" -d "$DB_NAME" \
      --no-owner --no-privileges \
      "${table_args[@]}" \
      | gzip -9 > "$tmp"; then
  log "pg_dump failed; previous dumps were left untouched"
  exit 1
fi

if [[ ! -s "$tmp" ]] || ! gzip -t "$tmp"; then
  log "dump is empty or not a valid gzip stream; refusing to publish it"
  exit 1
fi

mv -f -- "$tmp" "$TARGET"
trap - EXIT
chmod 600 "$TARGET"

log "backup complete: $(du -h "$TARGET" | cut -f1) ${TARGET}"

# Keep the newest KEEP dumps by modification time. A same-day rerun overwrites
# the dated file, so repeated manual runs do not create duplicates.
shopt -s nullglob
backups=( "${BACKUP_DIR}"/nzjobs-essential-*.sql.gz )
shopt -u nullglob
if (( ${#backups[@]} > KEEP )); then
  mapfile -t newest < <(ls -1t "${backups[@]}")
  for old in "${newest[@]:KEEP}"; do
    rm -f -- "$old"
    log "pruned old backup: ${old}"
  done
fi

log "retained $(find "$BACKUP_DIR" -maxdepth 1 -name 'nzjobs-essential-*.sql.gz' | wc -l) weekly backups"
