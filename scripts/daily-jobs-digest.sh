#!/usr/bin/env bash
# Daily Telegram digest of newly discovered NZ IT jobs.
#
# Sends ONE plain-text message for the previous Pacific/Auckland calendar day:
# the overview's discovered count, a per-source breakdown, up to eight highlight
# roles, and a link to the dashboard's discovered-on filter.
#
# Usage:
#   ./scripts/daily-jobs-digest.sh                  # send yesterday's digest
#   ./scripts/daily-jobs-digest.sh --dry-run        # print, send nothing
#   ./scripts/daily-jobs-digest.sh --date YYYY-MM-DD [--dry-run]
#
# Telegram uses the same proven pattern as scripts/health-watcher.sh: read the
# bot token plus home channel from ~/.hermes/.env and POST directly to
# api.telegram.org sendMessage. The token is never printed.
set -euo pipefail

API_BASE="${NZJOBS_API_BASE:-http://localhost:5050}"
DASHBOARD_URL="${NZJOBS_DASHBOARD_URL:-https://marketdashboard.william-dang.com}"
ENVF="${HERMES_ENV_FILE:-$HOME/.hermes/.env}"

DRY_RUN=0
TARGET_DATE=""

usage() {
  sed -n '2,15p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dry-run)
      DRY_RUN=1
      shift
      ;;
    --date)
      if [[ $# -lt 2 ]]; then
        echo "daily-jobs-digest: --date needs YYYY-MM-DD" >&2
        exit 2
      fi
      TARGET_DATE="$2"
      shift 2
      ;;
    --date=*)
      TARGET_DATE="${1#--date=}"
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "daily-jobs-digest: unknown argument: $1" >&2
      exit 2
      ;;
  esac
done

if [[ -z "$TARGET_DATE" ]]; then
  TARGET_DATE=$(python3 - <<'PY'
from datetime import datetime, timedelta
from zoneinfo import ZoneInfo

print((datetime.now(ZoneInfo("Pacific/Auckland")).date() - timedelta(days=1)).isoformat())
PY
)
fi

if ! python3 - "$TARGET_DATE" <<'PY'
import sys
from datetime import date

try:
    parsed = date.fromisoformat(sys.argv[1])
except ValueError:
    raise SystemExit(1)
if parsed.isoformat() != sys.argv[1]:
    raise SystemExit(1)
PY
then
  echo "daily-jobs-digest: --date must be a valid YYYY-MM-DD date, got '$TARGET_DATE'" >&2
  exit 2
fi

TMP_DIR=$(mktemp -d)
trap 'rm -rf "$TMP_DIR"' EXIT

# Fetch both payloads before building anything. A failure or unparsable
# response aborts with a reason on stderr and sends NOTHING: a half digest is
# worse than none, and the cron failure notice covers alerting.
if ! curl -fsS --max-time 30 "$API_BASE/api/analytics/overview" \
  -o "$TMP_DIR/overview.json" 2>/dev/null; then
  echo "daily-jobs-digest: could not fetch $API_BASE/api/analytics/overview" >&2
  exit 1
fi
if ! curl -fsS --max-time 60 "$API_BASE/api/jobs" \
  -o "$TMP_DIR/jobs.json" 2>/dev/null; then
  echo "daily-jobs-digest: could not fetch $API_BASE/api/jobs" >&2
  exit 1
fi

MESSAGE_FILE="$TMP_DIR/message.txt"
RECON_FILE="$TMP_DIR/reconciliation.txt"

if ! python3 - "$TARGET_DATE" "$TMP_DIR/overview.json" "$TMP_DIR/jobs.json" \
  "$DASHBOARD_URL" >"$MESSAGE_FILE" 2>"$RECON_FILE" <<'PY'
import json
import sys
from collections import Counter
from datetime import datetime, timezone
from zoneinfo import ZoneInfo

TARGET, OVERVIEW_PATH, JOBS_PATH, DASHBOARD = sys.argv[1:5]
NZ = ZoneInfo("Pacific/Auckland")


def fail(message: str) -> "None":
    print("daily-jobs-digest: " + message, file=sys.stderr)
    raise SystemExit(1)


def clean(value: object) -> str:
    return " ".join(str(value).split()) if value not in (None, "") else ""


try:
    with open(OVERVIEW_PATH, encoding="utf-8") as handle:
        overview = json.load(handle)
except Exception as exc:  # noqa: BLE001 - report the concrete parse failure
    fail(f"overview JSON unparsable: {exc}")
if not isinstance(overview, dict):
    fail("overview JSON is not an object")

discovery = overview.get("dailyDiscovery")
if not isinstance(discovery, list):
    fail("overview JSON has no dailyDiscovery series")
entry = next(
    (item for item in discovery if isinstance(item, dict) and item.get("date") == TARGET),
    None,
)
if entry is None:
    fail(
        f"date {TARGET} is not in the overview dailyDiscovery series "
        "(only the last 14 NZ days are available)"
    )
overview_count = entry.get("discovered")
if not isinstance(overview_count, int) or overview_count < 0:
    fail(f"overview dailyDiscovery for {TARGET} has no integer discovered count")

try:
    with open(JOBS_PATH, encoding="utf-8") as handle:
        jobs = json.load(handle)
except Exception as exc:  # noqa: BLE001
    fail(f"jobs JSON unparsable: {exc}")
if not isinstance(jobs, list):
    fail("jobs JSON is not an array")


def nz_date(value: object) -> str | None:
    if not isinstance(value, str) or not value:
        return None
    try:
        parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=timezone.utc)
    return parsed.astimezone(NZ).date().isoformat()


discovered = [
    job
    for job in jobs
    if isinstance(job, dict) and nz_date(job.get("firstSeenAt")) == TARGET
]
local_count = len(discovered)

sources = Counter(clean(job.get("source")) or "Unknown" for job in discovered)
source_lines = [f"  {source}: {count}" for source, count in sources.most_common(5)]


def highlight(job: dict) -> str:
    parts = [clean(job.get("title")) or "Untitled job"]
    employer = clean(job.get("hiringEmployer")) or clean(job.get("company"))
    if employer:
        parts.append(employer)
    location = clean(job.get("location")) or clean(job.get("region"))
    if location:
        parts.append(location)
    salary = clean(job.get("salaryText"))
    if salary:
        parts.append(salary)
    line = "• " + " — ".join(parts)
    return line[:300]


discovered.sort(key=lambda job: str(job.get("firstSeenAt") or ""), reverse=True)
highlight_lines = [highlight(job) for job in discovered[:8]]
link = f"{DASHBOARD.rstrip('/')}/jobs?discoveredOn={TARGET}"


def compose(shown: int) -> str:
    if overview_count == 0:
        return "No new IT jobs discovered yesterday (NZ)."
    lines = [f"New IT jobs discovered yesterday (NZ): {overview_count}"]
    lines.extend(source_lines)
    lines.append("")
    lines.extend(highlight_lines[:shown])
    remaining = max(0, local_count - shown)
    if remaining > 0:
        lines.append(f"+{remaining} more — full list:")
    lines.append(link)
    return "\n".join(lines)


# Telegram caps a message at 4096 characters. Drop highlight lines only; the
# headline count, per-source lines and link always survive.
shown = len(highlight_lines)
while shown > 0 and len(compose(shown)) > 4096:
    shown -= 1
message = compose(shown)
if len(message) > 4096:
    # The non-highlight skeleton is far below the limit; this is a defensive
    # guard against a future registry with absurdly long source names.
    fail(f"message skeleton is {len(message)} characters, over Telegram's 4096 limit")

print(
    f"Reconciliation: date={TARGET} overview_discovered={overview_count} "
    f"firstSeenAt_filtered={local_count} highlights_shown={shown}",
    file=sys.stderr,
)
if overview_count != local_count:
    print(
        "Reconciliation note: the overview counts rows discovered on the NZ day "
        "(including rows later expired inside retention); the live /api/jobs "
        f"firstSeenAt filter counted {local_count}. Difference="
        f"{overview_count - local_count}; the headline uses the overview value.",
        file=sys.stderr,
    )
print(message)
PY
then
  cat "$RECON_FILE" >&2
  exit 1
fi

RECONCILIATION=$(cat "$RECON_FILE")
printf '%s\n' "$RECONCILIATION" >&2

if [[ "$DRY_RUN" -eq 1 ]]; then
  cat "$MESSAGE_FILE"
  # Keep both reconciling counts visible on stdout too, so a dry run alone is
  # enough to check the headline against the firstSeenAt filter.
  while IFS= read -r line; do
    [[ -n "$line" ]] && printf '# %s\n' "$line"
  done < "$RECON_FILE"
  exit 0
fi

# Telegram credentials from the Hermes env file, same grep pattern as
# scripts/health-watcher.sh. The token is never echoed.
TG_TOKEN=$(grep -m1 '^TELEGRAM_BOT_TOKEN=' "$ENVF" 2>/dev/null | cut -d= -f2- || true)
TG_CHAT=$(grep -m1 '^TELEGRAM_HOME_CHANNEL=' "$ENVF" 2>/dev/null | cut -d= -f2- || true)
if [[ -z "$TG_TOKEN" || -z "$TG_CHAT" ]]; then
  echo "daily-jobs-digest: TELEGRAM_BOT_TOKEN or TELEGRAM_HOME_CHANNEL is missing from $ENVF; message not sent" >&2
  exit 1
fi

if ! response=$(curl -fsS --max-time 20 \
  "https://api.telegram.org/bot${TG_TOKEN}/sendMessage" \
  --data-urlencode "chat_id=${TG_CHAT}" \
  --data-urlencode "text@${MESSAGE_FILE}" 2>/dev/null); then
  echo "daily-jobs-digest: Telegram sendMessage request failed; message not delivered" >&2
  exit 1
fi

if ! python3 - "$response" <<'PY'
import json
import sys

try:
    payload = json.loads(sys.argv[1])
except Exception:
    raise SystemExit(1)
raise SystemExit(0 if payload.get("ok") is True else 1)
PY
then
  # The response can contain the chat/message ids but never the token.
  echo "daily-jobs-digest: Telegram rejected the message: $response" >&2
  exit 1
fi

echo "Telegram API response: $response"
