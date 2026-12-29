#!/usr/bin/env bash
# Verify a deployed NZ Job Market Dashboard stack.
#
# Usage:
#   ./scripts/verify-deployment.sh [base-url]     # default http://localhost:5050
#
# Checks the API is up, the source registry was synced, jobs are flowing, and
# the 2/7/15-day freshness windows respond.
set -euo pipefail

BASE_URL="${1:-http://localhost:5050}"
fail=0

# Round 13: /api/admin/health is gated by HEALTH_ACCESS_PASSWORD. Send it as an
# Authorization: Bearer header; when it is unset the endpoint fails closed and
# the health checks below will report FAIL (which is the correct behaviour).
HEALTH_AUTH=()
if [[ -n "${HEALTH_ACCESS_PASSWORD:-}" ]]; then
  HEALTH_AUTH=(-H "Authorization: Bearer ${HEALTH_ACCESS_PASSWORD}")
fi

check() {
  local name="$1" url="$2"
  local body
  if ! body=$(curl -fsS --max-time 20 "$url" 2>/dev/null); then
    printf '%-28s FAIL (no response from %s)\n' "$name" "$url"
    fail=1
    return
  fi
  printf '%-28s OK\n' "$name"
  printf '%s\n' "$body" | head -c 400
  printf '\n'
}

echo "Verifying ${BASE_URL} ..."
echo

if [[ -z "${HEALTH_ACCESS_PASSWORD:-}" ]]; then
  echo "Note: HEALTH_ACCESS_PASSWORD is unset — the health endpoint fails closed,"
  echo "      so the crawler-health checks below will report FAIL by design."
  echo
fi

check "analytics overview" "${BASE_URL}/api/analytics/overview"
check "freshness (2/7/15 days)" "${BASE_URL}/api/analytics/freshness"
check "history (P2 snapshots)" "${BASE_URL}/api/analytics/history?days=7"

printf '%-28s ' "job fields (P1)"
fields_jobs=$(mktemp)
if ! curl -fsS --max-time 30 "${BASE_URL}/api/jobs?status=all&limit=5000" -o "$fields_jobs" 2>/dev/null; then
  echo "FAIL"
  fail=1
elif ! fields_output=$(python3 - "$fields_jobs" <<'PY'
import json
import sys

jobs = json.load(open(sys.argv[1], encoding="utf-8"))
required = ["roleFamily", "advertiserType", "employerDisclosure", "sourceCategory", "salaryPeriod", "duplicateCount", "alsoOnSources", "employerCanonicalName",
            "dataSubRoleKey", "dataSubRole", "dataSubRoleUncertain", "dataSubRoleCandidates",
            "dataSubRoleUncertainReason", "dataSubRoleVersion"]
missing = [key for key in required if any(key not in job for job in jobs)]
if missing:
    print("missing keys: " + ", ".join(missing))
    raise SystemExit(1)
employers = sum(1 for job in jobs if job.get("employerDisclosure") == "Disclosed")
agency = sum(1 for job in jobs if job.get("employerDisclosure") == "AgencyOnly")
duplicates = sum(1 for job in jobs if job.get("duplicateCount", 0) > 0)
families = {job["roleFamily"] for job in jobs}
print(f"OK ({len(jobs)} jobs, {employers} disclosed employers, {agency} agency-only, {duplicates} duplicate-badged, {len(families)} role families)")
PY
); then
  echo "FAIL ($fields_output)"
  fail=1
else
  echo "$fields_output"
fi
rm -f "$fields_jobs"

printf '%-28s ' "source registry"
sources=$(curl -fsS --max-time 20 "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/sources" 2>/dev/null || true)
if [[ -z "$sources" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$sources" | python3 -c '
import json, sys
data = json.load(sys.stdin)
enabled = [s for s in data if s["enabled"]]
parsers = {}
for source in enabled:
    parsers[source["parser"]] = parsers.get(source["parser"], 0) + 1
print(f"OK ({len(enabled)}/{len(data)} enabled)")
print("  parsers:", ", ".join(f"{k}={v}" for k, v in sorted(parsers.items())))
for name in ("SEEK NZ", "Trade Me Jobs"):
    match = next((s for s in data if s["name"] == name), None)
    if match:
        print(f"  {name}: enabled={match.get("enabled")} frequency={match.get("crawlFrequencyMinutes")}m (crawled last)")
'
fi

printf '%-28s ' "adzuna removed"
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
adzuna = [s for s in data if s["name"] == "Adzuna NZ"]
if any(s["enabled"] for s in adzuna):
    print("FAIL (Adzuna NZ is still enabled)")
    raise SystemExit(1)
print("OK (Adzuna NZ present but disabled)" if adzuna else "OK (Adzuna NZ absent)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "Round 12 removals retired"
# Eight sources were deleted from the registry; they must disappear from the
# current-registry list (they are retired, not deleted, so historical jobs keep
# a source label, but retirement is tracked separately from "disabled").
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
removed = ["Presto Resourcing", "WorkHere", "Trade Me", "Vista Group",
           "Summer of Tech", "H2R Technology", "Health NZ Careers", "Jora NZ"]
present = [s["name"] for s in data if s["name"] in removed]
if present:
    print("FAIL (still in the current registry: " + ", ".join(present) + ")")
    raise SystemExit(1)
print("OK (all 8 absent from the current registry)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "Round 12 revivals enabled"
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
by_name = {s["name"]: s for s in data}
problems = [name for name in ("PlaceMe IT", "Talent International NZ")
            if not by_name.get(name, {}).get("enabled")]
if problems:
    print("FAIL (not enabled: " + ", ".join(problems) + ")")
    raise SystemExit(1)
print("OK (PlaceMe IT and Talent International NZ enabled)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "Round 17 SJS board"
# Round 17: SJS moved to student.sjs.co.nz/jobs. The old ?class= ICT filter is
# gone; the source renders the plain board plus technology ?q= slices and gates
# titles client-side. The registry must never keep the retired query.
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
sjs = next((s for s in data if s["name"] == "Student Job Search"), None)
problems = []
if sjs is None:
    problems.append("missing from the registry")
else:
    if not sjs.get("enabled"):
        problems.append("not enabled")
    if sjs.get("baseUrl") != "https://student.sjs.co.nz/jobs":
        problems.append("baseUrl is not https://student.sjs.co.nz/jobs")
    if sjs.get("parser") != "sjs":
        problems.append("parser is not sjs")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (Student Job Search on student.sjs.co.nz with the sjs parser)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "Round 17 URL refresh"
# Round 17: verify the operator-supplied sources are on robots-allowed URLs and
# that Employment Hero is present. The Robert Walters ?industry=it facet query
# is robots-disallowed and must never become a base URL.
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
by_name = {s["name"]: s for s in data}
problems = []
xero = by_name.get("Xero")
if not xero or xero.get("baseUrl") != "https://careers.xero.com/jobs/":
    problems.append("Xero is not on careers.xero.com")
randstad = by_name.get("Randstad NZ")
if not randstad or randstad.get("baseUrl") != "https://www.randstad.co.nz/jobs/s-it-ict/":
    problems.append("Randstad is not on the IT path")
consult = by_name.get("Consult Recruitment")
if not consult or "consultrecruitment.co.nz" not in (consult.get("baseUrl") or ""):
    problems.append("Consult is not on the new domain")
robert = by_name.get("Robert Walters NZ")
if not robert or "industry=" in (robert.get("baseUrl") or ""):
    problems.append("Robert Walters base URL carries the disallowed facet")
if not robert or robert.get("baseUrl") != "https://www.robertwalters.co.nz/expertise/technology/technology-jobs.html":
    problems.append("Robert Walters is not on the path-only technology board")
hero = by_name.get("Employment Hero")
if not hero or not hero.get("enabled"):
    problems.append("Employment Hero missing or disabled")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (Xero/Randstad/Consult/Robert Walters/Employment Hero)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "Round 18 LinkedIn guest"
# Round 18: the operator (2026-10-23) exempted LinkedIn GUEST crawling only.
# The scheduled source must use the dedicated parser and guest endpoint; the
# truthful robotsAllows=false stays in sites.json, so this API check verifies
# scheduling wiring, not a robots grant. A live crawl failure is acceptable
# (block handling), but the source must be scheduled.
if echo "${sources:-[]}" | python3 -c '
import json, sys
data = json.load(sys.stdin)
linkedin = next((s for s in data if s["name"] == "LinkedIn Jobs"), None)
problems = []
if linkedin is None:
    problems.append("missing from the registry")
else:
    if not linkedin.get("enabled"):
        problems.append("not enabled")
    if linkedin.get("parser") != "linkedin-guest":
        problems.append("parser is not linkedin-guest")
    if linkedin.get("baseUrl") != "https://www.linkedin.com/jobs-guest/jobs/api/seeMoreJobPostings/search":
        problems.append("baseUrl is not the guest search endpoint")
    if linkedin.get("crawlFrequencyMinutes") != 1440:
        problems.append("frequency is not daily")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (LinkedIn Jobs scheduled daily via linkedin-guest under the scoped exemption)")
'; then
  :
else
  fail=1
fi

printf '%-28s ' "employer identity"
employers=$(curl -fsS --max-time 20 "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/employers" 2>/dev/null || true)
if [[ -z "$employers" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$employers" | python3 -c '
import json, sys
data = json.load(sys.stdin)
print("OK (%d canonicals: %d agency, %d direct; %d listings mapped, %d unmatched)" % (
    data["canonicalCount"], data["agencyCount"], data["directEmployerCount"],
    data["listingsWithCanonical"], data["listingsUnmatched"]))
for item in data["unmatchedNames"][:5]:
    print("  unmatched: %s (%d)" % (item["name"], item["jobCount"]))
'
fi

printf '%-28s ' "deduplication"
duplicates=$(curl -fsS --max-time 20 "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/duplicates" 2>/dev/null || true)
if [[ -z "$duplicates" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$duplicates" | python3 -c '
import json, sys
data = json.load(sys.stdin)
unique = data["uniqueVacancies"]
print("OK (%d groups, %d listings merged, unique vacancies %s of %d listings, %d review candidates, active=%s)" % (
    data["groupCount"], data["listingsMerged"], unique if unique is not None else "not yet validated",
    data["activeListings"], len(data["reviewCandidates"]), data["deduplicated"]))
'
fi

printf '%-28s ' "field coverage"
coverage=$(curl -fsS --max-time 20 "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/coverage" 2>/dev/null || true)
if [[ -z "$coverage" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$coverage" | python3 -c '
import json, sys
data = json.load(sys.stdin)
fields = {field["field"]: field for field in data["fields"]}
required = ["salary", "workMode", "seniority", "employmentType", "skills", "postedDate", "employerCanonical"]
missing = [name for name in required if name not in fields]
if missing:
    print("FAIL (missing fields: " + ", ".join(missing) + ")")
    raise SystemExit(1)
print("OK (%d active listings)" % data["activeJobs"])
for name in required:
    field = fields[name]
    print("  %-18s %5.1f%% (%d/%d)" % (name, field["percentage"], field["known"], field["total"]))
salary = data["salary"]
print("  hourly/daily converted: %d, open-ended: %d, questionable: %d" % (
    salary["converted"], salary["openEnded"], salary["questionable"]))
'
fi

printf '%-28s ' "jobs feed"
jobs=$(curl -fsS --max-time 30 "${BASE_URL}/api/jobs?status=all&limit=5000" 2>/dev/null || true)
if [[ -z "$jobs" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$jobs" | python3 -c '
import json, sys
from collections import Counter
data = json.load(sys.stdin)
print(f"OK ({len(data)} jobs)")
for source, count in Counter(j["source"] for j in data).most_common(10):
    print(f"  {source}: {count}")
'
fi

printf '%-28s ' "SEEK SSR fields"
# Round 16: the SSR-JSON parser must populate company and ISO posted dates, and
# every newly parsed row must link to the canonical www.seek.co.nz/job/<id> URL.
if [[ -z "${jobs:-}" ]]; then
  echo "FAIL (jobs feed unavailable)"
  fail=1
else
  echo "$jobs" | python3 -c '
import json, re, sys
data = json.load(sys.stdin)
seek = [job for job in data if job.get("source") == "SEEK NZ"]
company = sum(1 for job in seek if job.get("company"))
posted = sum(1 for job in seek if job.get("postedDate"))
problems = []
if not seek:
    problems.append("no SEEK NZ rows")
if company == 0:
    problems.append("no SEEK NZ row has a company")
if posted == 0:
    problems.append("no SEEK NZ row has a posted date")
canonical = [job for job in seek if job.get("company") and job.get("postedDate")]
bad_urls = [job.get("url") for job in canonical
            if not re.match(r"^https://www\.seek\.co\.nz/job/\d+$", job.get("url") or "")]
if bad_urls:
    problems.append("non-canonical SEEK URL(s): " + ", ".join(bad_urls[:3]))
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (%d SEEK rows: %d company, %d posted, %d canonical URL)" % (
    len(seek), company, posted, len(canonical)))
'
fi

printf '%-28s ' "salary parse audit"
salary_audit=$(curl -fsS --max-time 90 -X POST "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/salaries/audit" 2>/dev/null || true)
if [[ -z "$salary_audit" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$salary_audit" | python3 -c '
import json, sys
data = json.load(sys.stdin)
print("OK (scanned=%d, non-pay ignored=%d, low senior/lead flagged=%d, below-floor cleared=%d)" % (
    data["jobsScanned"], data["nonPaySalaryIgnored"], data["seniorLowPayFlagged"], data["outOfRangeCleared"]))
'
fi

printf '%-28s ' "non-pay salary tokens"
# Round 11: no stored salary may come from a bare-k page token (contact string,
# file size, quantity or decimal rate). Salary text is retained as provenance,
# so the check is on rows that still publish numeric bounds. Round 16: a bare-k
# token is legitimate when the posting text itself shows a currency prefix
# (SEEK teaser "$150K + 2% equity" stores salaryText "150K").
if [[ -z "${jobs:-}" ]]; then
  jobs=$(curl -fsS --max-time 30 "${BASE_URL}/api/jobs?status=all&limit=5000" 2>/dev/null || true)
fi
if [[ -z "$jobs" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$jobs" | python3 -c '
import json, sys, re
jobs = json.load(sys.stdin)
bare_k = re.compile(r"^\d{2,3}\s?[kK]$")
def has_currency_context(job):
    token = (job.get("salaryText") or "").strip()
    if not token:
        return False
    text = (job.get("descriptionSummary") or "") + " " + (job.get("descriptionText") or "")
    return re.search(r"(?:\$|NZD)\s*" + re.escape(token), text, re.I) is not None
targets = [j for j in jobs if j.get("source") == "Potentia" and j.get("title") == "Senior Software Engineer - iOS"]
offenders = [
    j for j in jobs
    if (j.get("salaryMin") is not None or j.get("salaryMax") is not None)
    and bare_k.match((j.get("salaryText") or "").strip())
    and not has_currency_context(j)
]
problems = []
if offenders:
    problems.append("%d stored salary bound(s) are a bare-k token: %s" % (
        len(offenders), ", ".join(j["title"] for j in offenders[:5])))
if targets and targets[0].get("salaryMin") is not None:
    problems.append("Potentia Senior Software Engineer - iOS still reports salaryMin=%s" % targets[0]["salaryMin"])
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (no bare-k non-pay salary bounds; Potentia iOS misparse is cleared)")
'
fi

printf '%-28s ' "crawler health"
health=$(curl -fsS --max-time 20 "${HEALTH_AUTH[@]}" "${BASE_URL}/api/admin/health" 2>/dev/null || true)
if [[ -z "$health" ]]; then
  echo "FAIL"
  fail=1
else
  echo "$health" | python3 -c '
import json, sys
data = json.load(sys.stdin)
order = ["healthy", "degraded", "stale", "empty", "disabled", "never-run"]
counts = {state: sum(1 for source in data["sources"] if source["state"] == state) for state in order}
print("OK (" + ", ".join(state + "=" + str(counts[state]) for state in order)
      + ", retired=" + str(data["summary"].get("retired", 0)) + ")")
for state in ("degraded", "stale"):
    names = [source["source"] for source in data["sources"] if source["state"] == state]
    if names:
        print("  " + state + ": " + ", ".join(names))
print("  current-registry sources: " + str(data["summary"]["totalSources"]))
'
fi

printf '%-28s ' "health reconciliation"
if command -v python3 >/dev/null 2>&1 && [[ -f "$(dirname "$0")/verify-crawler-health.py" ]]; then
  if python3 "$(dirname "$0")/verify-crawler-health.py" "$BASE_URL" >/tmp/verify-crawler-health.out 2>&1; then
    echo "OK"
    sed 's/^/  /' /tmp/verify-crawler-health.out
  else
    echo "FAIL"
    sed 's/^/  /' /tmp/verify-crawler-health.out
    fail=1
  fi
else
  echo "SKIP (verify-crawler-health.py not found)"
fi

printf '%-28s ' "skill extraction"
skills_jobs=$(mktemp)
top_skills=$(mktemp)
curl -fsS --max-time 30 "${BASE_URL}/api/jobs?status=all&limit=5000" -o "$skills_jobs" 2>/dev/null || true
curl -fsS --max-time 20 "${BASE_URL}/api/analytics/top-skills" -o "$top_skills" 2>/dev/null || true
if [[ ! -s "$skills_jobs" || ! -s "$top_skills" ]]; then
  echo "FAIL"
  fail=1
else
  python3 - "$skills_jobs" "$top_skills" <<'PY'
import json
import sys

jobs = json.load(open(sys.argv[1], encoding="utf-8"))
top = json.load(open(sys.argv[2], encoding="utf-8"))
with_skills = sum(1 for job in jobs if job.get("skills"))
print("OK (" + str(with_skills) + "/" + str(len(jobs)) + " jobs have skills)")
print("  top skills: " + ", ".join(item["skillName"] + "=" + str(item["jobCount"]) for item in top[:15]))
PY
fi
rm -f "$skills_jobs" "$top_skills"

printf '%-28s ' "skill demand by type"
skill_demand=$(mktemp)
if ! curl -fsS --max-time 20 \
  "${BASE_URL}/api/analytics/skill-demand?types=ProgrammingLanguage,Framework&limit=10" \
  -o "$skill_demand" 2>/dev/null; then
  echo "FAIL (no response)"
  fail=1
elif python3 - "$skill_demand" <<'PY'
import json
import sys

data = json.load(open(sys.argv[1], encoding="utf-8"))
problems = []
if not data.get("taxonomyVersion"):
    problems.append("missing taxonomyVersion")
if not data.get("generatedAtUtc"):
    problems.append("missing generatedAtUtc")
active = data.get("activeListings")
with_skills = data.get("listingsWithExtractedSkills")
if not isinstance(active, int) or not isinstance(with_skills, int):
    problems.append("missing active/skill denominators")
elif with_skills > active:
    problems.append("listingsWithExtractedSkills exceeds activeListings")
types = data.get("types", [])
if [entry.get("type") for entry in types] != ["ProgrammingLanguage", "Framework"]:
    problems.append("types are not ProgrammingLanguage,Framework")
for entry in types:
    if entry.get("listingDenominator") != active:
        problems.append(entry.get("type") + " listingDenominator does not match activeListings")
    if not entry.get("skills"):
        problems.append(entry.get("type") + " has no ranked skills")
    for skill in entry.get("skills", []):
        if not 0 <= skill.get("jobCount", -1) <= active:
            problems.append(entry.get("type") + " has an out-of-range jobCount")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (taxonomy=" + data["taxonomyVersion"] + ", active=" + str(active)
      + ", with skills=" + str(with_skills) + ")")
for entry in types:
    print("  " + entry["type"] + ": " + ", ".join(
        skill["skillName"] + "=" + str(skill["jobCount"]) for skill in entry["skills"]))
PY
then
  :
else
  fail=1
fi
rm -f "$skill_demand"

printf '%-28s ' "Round 22 data role explorer"
roles_tmp=$(mktemp)
if ! curl -fsS --max-time 30 "${BASE_URL}/api/analytics/data-roles" -o "$roles_tmp" 2>/dev/null; then
  echo "FAIL (no response)"
  fail=1
elif python3 - "$roles_tmp" <<'PY'
import json
import sys

data = json.load(open(sys.argv[1], encoding="utf-8"))
roles = data.get("roles", [])
problems = []
if data.get("taxonomyVersion") != "data-subrole-v1":
    problems.append("taxonomyVersion is not data-subrole-v1")
if not data.get("taxonomyEffectiveDate"):
    problems.append("taxonomyEffectiveDate is missing")
if data.get("cohortCount") != sum(role.get("listingCount", 0) for role in roles):
    problems.append("cohortCount != sum of sub-role listing counts")
if data.get("classifiedCount") + data.get("uncertainCount") != data.get("cohortCount"):
    problems.append("classified + uncertain != cohortCount")
for role in roles:
    salary = role.get("salary", {})
    if salary.get("eligibleCount", 0) >= 5 and salary.get("suppressed"):
        problems.append(role.get("key") + " suppresses a sample of five or more")
    if salary.get("eligibleCount", 0) < 5 and not salary.get("suppressed"):
        problems.append(role.get("key") + " publishes a sample below five")
    if 5 <= salary.get("eligibleCount", 0) <= 9 and not salary.get("smallSample"):
        problems.append(role.get("key") + " fails to flag a 5-9 sample")
    if salary.get("eligibleCount") is not None and role.get("listingCount") is not None:
        expected = 0 if role["listingCount"] == 0 else round(salary["eligibleCount"] / role["listingCount"] * 100, 1)
        if abs(salary.get("coveragePercent", 0) - expected) > 0.05:
            problems.append(role.get("key") + " salary coverage arithmetic differs")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (taxonomy=%s, cohort=%d, classified=%d, uncertain=%d, roles=%d)" % (
    data["taxonomyVersion"], data["cohortCount"], data["classifiedCount"],
    data["uncertainCount"], len(roles)))
for role in roles:
    print("  %-28s %3d listings, salary sample %d/%d" % (
        role["label"], role["listingCount"], role["salary"]["eligibleCount"],
        role["salary"]["cohortCount"]))
PY
then
  :
else
  fail=1
fi
rm -f "$roles_tmp"

printf '%-28s ' "Round 22 cohort comparison"
compare_tmp=$(mktemp)
compare_url="${BASE_URL}/api/analytics/compare?days=7&aRoleFamily=Data%20%26%20Analytics&aDataSubRole=data-analyst&bRoleFamily=Data%20%26%20Analytics&bDataSubRole=data-engineer"
if ! curl -fsS --max-time 30 "$compare_url" -o "$compare_tmp" 2>/dev/null; then
  echo "FAIL (no response)"
  fail=1
elif python3 - "$compare_tmp" <<'PY'
import json
import sys

data = json.load(open(sys.argv[1], encoding="utf-8"))
problems = []
if data.get("days") != 7:
    problems.append("days is not 7")
if data.get("taxonomyVersion") != "data-subrole-v1":
    problems.append("taxonomyVersion is not data-subrole-v1")
if data["a"].get("key") != "A" or data["b"].get("key") != "B":
    problems.append("cohort keys are not A/B")
if data["a"]["definition"].get("dataSubRole") != "data-analyst":
    problems.append("cohort A sub-role is not data-analyst")
if data["b"]["definition"].get("dataSubRole") != "data-engineer":
    problems.append("cohort B sub-role is not data-engineer")
for key in ("a", "b"):
    cohort = data[key]
    salary = cohort["salary"]
    if salary.get("eligibleCount", 0) >= 5 and salary.get("suppressed"):
        problems.append(key + " suppresses a sample of five or more")
    if salary.get("eligibleCount", 0) < 5 and not salary.get("suppressed"):
        problems.append(key + " publishes a sample below five")
    if 5 <= salary.get("eligibleCount", 0) <= 9 and not salary.get("smallSample"):
        problems.append(key + " fails to flag a 5-9 sample")
    if salary.get("eligibleCount", 0) > cohort.get("activeListings", 0):
        problems.append(key + " salary eligible exceeds active listings")
    if cohort["newListings"].get("available"):
        if cohort["newListings"].get("currentNewListings") is None:
            problems.append(key + " says period is available but current count is null")
for skill in data.get("skillDifferences", []):
    expected = round(skill["bSharePercent"] - skill["aSharePercent"], 1)
    if abs(skill["differencePercentagePoints"] - expected) > 0.11:
        problems.append(skill["skillName"] + " difference is not B minus A in percentage points")
    if skill["aSharePercent"] and skill["aListingDenominator"] == 0:
        problems.append(skill["skillName"] + " has a share with a zero denominator")
if data["activeCountDifference"]["relativeDifferencePercent"] is None and data["activeCountDifference"]["baselineAvailable"]:
    problems.append("relative count difference is null while the baseline is available")
if not data.get("dateRule") or "identical date rules" not in data["dateRule"]:
    problems.append("dateRule does not state identical rules")
skill_history = data.get("skillHistory", {})
if skill_history.get("available") is False and not skill_history.get("reason"):
    problems.append("unavailable skill history has no specific reason")
if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (A=%d, B=%d, abs diff=%+d, skills=%d, skill history available=%s)" % (
    data["a"]["activeListings"], data["b"]["activeListings"],
    data["activeCountDifference"]["absoluteDifference"], len(data.get("skillDifferences", [])),
    skill_history.get("available")))
if skill_history.get("reason"):
    print("  skill history: " + skill_history["reason"][:180])
PY
then
  :
else
  fail=1
fi
rm -f "$compare_tmp"

printf '%-28s ' "Round 14 metric consistency"
# Round 14: the dashboard reads these payloads from different endpoints, so the
# figures that describe the same thing must agree (active cohort, posted-date
# coverage, salary coverage arithmetic, the 2/7/15 windows, unique vacancies).
metric_tmp=$(mktemp -d)
for metric in overview freshness top-skills jobs-by-region; do
  curl -fsS --max-time 20 "${BASE_URL}/api/analytics/${metric}" -o "${metric_tmp}/${metric}.json" 2>/dev/null || true
done
if python3 - "$metric_tmp" <<'PY'
import json
import os
import sys
from datetime import datetime
from zoneinfo import ZoneInfo

base = sys.argv[1]
for name in ("overview", "freshness", "top-skills", "jobs-by-region"):
    path = os.path.join(base, name + ".json")
    if not os.path.exists(path) or os.path.getsize(path) == 0:
        print("FAIL (no response from /api/analytics/" + name + ")")
        raise SystemExit(1)

overview = json.load(open(os.path.join(base, "overview.json"), encoding="utf-8"))
freshness = json.load(open(os.path.join(base, "freshness.json"), encoding="utf-8"))
skills = json.load(open(os.path.join(base, "top-skills.json"), encoding="utf-8"))
regions = json.load(open(os.path.join(base, "jobs-by-region.json"), encoding="utf-8"))

problems = []
active = overview["activeListings"]
if freshness["totalActiveJobs"] != active:
    problems.append("freshness totalActiveJobs %s != overview activeListings %s" % (freshness["totalActiveJobs"], active))
if overview["postedDateKnown"] + overview["postedDateMissing"] != active:
    problems.append("postedDateKnown + postedDateMissing != activeListings")
salary = overview["salary"]
expected_coverage = 0 if salary["cohortCount"] == 0 else round(salary["eligibleCount"] / salary["cohortCount"] * 100, 1)
if abs(salary["coveragePercent"] - expected_coverage) > 0.05:
    problems.append("salary coverage %s != %s" % (salary["coveragePercent"], expected_coverage))
if [window["days"] for window in freshness["windows"]] != [2, 7, 15]:
    problems.append("freshness windows are not 2/7/15")
for window in freshness["windows"]:
    if (window["postedDateKnown"], window["postedDateMissing"]) != (overview["postedDateKnown"], overview["postedDateMissing"]):
        problems.append("%sd window posted-date coverage != overview" % window["days"])
if overview["uniqueVacancies"] != freshness["uniqueVacancies"]:
    problems.append("uniqueVacancies differs between overview and freshness")
if skills and max(skill["jobCount"] for skill in skills) > active:
    problems.append("a skill count exceeds activeListings")
if regions and sum(region["jobCount"] for region in regions) > active:
    problems.append("region counts exceed activeListings")

# Round 26: the overview must publish the 14-day daily discovery series, with
# today's Pacific/Auckland entry marked partial. An absent series would blank
# the "New jobs per day" card, so treat it as a deployment failure.
daily = overview.get("dailyDiscovery")
if not isinstance(daily, list) or len(daily) != 14:
    problems.append("dailyDiscovery is missing or does not have 14 entries")
else:
    dates = [day.get("date") for day in daily]
    nz_today = datetime.now(ZoneInfo("Pacific/Auckland")).date().isoformat()
    if dates != sorted(dates):
        problems.append("dailyDiscovery dates are not ascending")
    if dates[-1] != nz_today:
        problems.append("dailyDiscovery ends %s, not current NZ date %s" % (dates[-1], nz_today))
    if daily[-1].get("isPartial") is not True:
        problems.append("today's dailyDiscovery entry is not marked partial")
    if any(day.get("isPartial") for day in daily[:-1]):
        problems.append("a completed dailyDiscovery day is marked partial")
    for day in daily:
        if not isinstance(day.get("discovered"), int) or not isinstance(day.get("posted"), int):
            problems.append("dailyDiscovery counts are not integers")
            break

if problems:
    print("FAIL (" + "; ".join(problems) + ")")
    raise SystemExit(1)
print("OK (active=%d, salary coverage=%s%%, windows=2/7/15, top skills=%d, regions=%d, unique vacancies=%s, daily %s..%s partial=%s)" % (
    active, salary["coveragePercent"], len(skills), len(regions), overview["uniqueVacancies"],
    daily[0]["date"], daily[-1]["date"], daily[-1]["isPartial"]))
PY
then
  :
else
  fail=1
fi
rm -rf "$metric_tmp"

printf '%-28s ' "raw page storage"
# Round 25 (P1): raw pages must be gzip-compressed and the table must stay
# below the 600 MB bound. Skip only when this host cannot reach the compose
# postgres service (the HTTP checks above still run against $BASE_URL).
raw_stats=$(docker compose exec -T postgres psql -U postgres -d nz_job_market -tAc \
  "SELECT pg_total_relation_size('raw_job_pages')::bigint || '|' ||
          count(*) FILTER (WHERE (raw_html IS NOT NULL AND substring(raw_html FROM 1 FOR 2) <> '\\x1f8b'::bytea)
                              OR (markdown IS NOT NULL AND substring(markdown FROM 1 FOR 2) <> '\\x1f8b'::bytea))
   FROM raw_job_pages;" 2>/dev/null || true)
if [[ -z "$raw_stats" ]]; then
  echo "SKIP (compose postgres not reachable from this host)"
else
  raw_bytes=${raw_stats%%|*}
  legacy_rows=${raw_stats##*|}
  raw_mb=$((raw_bytes / 1024 / 1024))
  if (( raw_bytes < 600 * 1024 * 1024 && legacy_rows == 0 )); then
    echo "OK (${raw_mb} MB, 0 legacy uncompressed rows; bound 600 MB)"
  else
    echo "FAIL (${raw_mb} MB, ${legacy_rows} legacy uncompressed rows; bound 600 MB / 0)"
    fail=1
  fi
fi

printf '%-28s ' "Round 27 daily digest"
# Round 27: the digest must exist and its dry run must reconcile the overview
# headline count with the /api/jobs firstSeenAt count for the same NZ day. A
# legitimate difference (expired-inside-retention rows) is accepted only when
# both numbers and a stderr reconciliation note are present.
digest_script="$(dirname "$0")/daily-jobs-digest.sh"
if [[ ! -x "$digest_script" ]]; then
  echo "FAIL (missing or not executable: $digest_script)"
  fail=1
else
  digest_tmp=$(mktemp -d)
  digest_date=$(python3 - <<'PY'
from datetime import datetime, timedelta
from zoneinfo import ZoneInfo

print((datetime.now(ZoneInfo("Pacific/Auckland")).date() - timedelta(days=1)).isoformat())
PY
)
  if ! "$digest_script" --dry-run --date "$digest_date" \
    >"$digest_tmp/out" 2>"$digest_tmp/err"; then
    echo "FAIL (dry run exited non-zero)"
    sed 's/^/  /' "$digest_tmp/err"
    fail=1
  elif ! curl -fsS --max-time 30 "${BASE_URL}/api/analytics/overview" \
    -o "$digest_tmp/overview.json" 2>/dev/null; then
    echo "FAIL (overview unavailable for reconciliation)"
    fail=1
  elif ! digest_output=$(python3 - "$digest_tmp/out" "$digest_tmp/err" \
    "$digest_tmp/overview.json" "$digest_date" <<'PY'
import json
import re
import sys

stdout = open(sys.argv[1], encoding="utf-8").read()
stderr = open(sys.argv[2], encoding="utf-8").read()
overview = json.load(open(sys.argv[3], encoding="utf-8"))
target = sys.argv[4]
combined = stdout + "\n" + stderr
problems = []

if target not in combined:
    problems.append("dry-run output does not contain the target date " + target)

entry = next((day for day in overview.get("dailyDiscovery", [])
              if day.get("date") == target), None)
if entry is None:
    problems.append("overview has no dailyDiscovery entry for " + target)
    overview_count = None
else:
    overview_count = entry.get("discovered")

count_match = re.search(r"New IT jobs discovered yesterday \(NZ\): (\d+)", stdout)
if count_match:
    headline_count = int(count_match.group(1))
elif "No new IT jobs discovered yesterday (NZ)." in stdout:
    headline_count = 0
else:
    problems.append("no headline count line in dry-run output")
    headline_count = None

if overview_count is not None and headline_count is not None and headline_count != overview_count:
    problems.append("headline count %s != overview dailyDiscovery %s" % (
        headline_count, overview_count))

overview_match = re.search(r"overview_discovered=(\d+)", combined)
filtered_match = re.search(r"firstSeenAt_filtered=(\d+)", combined)
if not overview_match or not filtered_match:
    problems.append("dry-run output is missing one of the reconciling counts")
else:
    reported_overview = int(overview_match.group(1))
    filtered = int(filtered_match.group(1))
    if overview_count is not None and reported_overview != overview_count:
        problems.append("script overview count %s != API overview count %s" % (
            reported_overview, overview_count))
    if reported_overview != filtered and "Reconciliation note:" not in stderr:
        problems.append("overview/firstSeenAt counts differ without a stderr note")

highlights = sum(1 for line in stdout.splitlines() if line.startswith("• "))
if highlights > 8:
    problems.append("more than 8 highlight lines")

# Round 29: the digest must always render the degraded crawl-links section
# (even on a zero-job day) and report the health fetch + degraded count in the
# reconciliation line. The section marker also appears in the honest
# unreachable fallback, so a down health endpoint still satisfies this shape.
if "Degraded crawl links" not in stdout:
    problems.append("dry-run output is missing the Degraded crawl links section marker")
degraded_match = re.search(r"degraded_count=(\d+|unknown)", combined)
if not degraded_match:
    problems.append("dry-run output is missing degraded_count=")
health_fetch_match = re.search(r"health_fetch=(ok|unreachable)", combined)
if not health_fetch_match:
    problems.append("dry-run output is missing health_fetch=")

if problems:
    print("; ".join(problems))
    raise SystemExit(1)

print("OK (date=%s, overview=%s, firstSeenAt=%s, highlights=%d, degraded=%s, health_fetch=%s, quiet=%s)" % (
    target, overview_count, filtered_match.group(1), highlights,
    degraded_match.group(1), health_fetch_match.group(1),
    "yes" if headline_count == 0 else "no"))
PY
); then
    echo "FAIL ($digest_output)"
    fail=1
  else
    echo "$digest_output"
  fi
  rm -rf "$digest_tmp"
fi

echo
if [[ "$fail" -ne 0 ]]; then
  echo "Some checks failed. If sources are missing, the worker may still be on its first pass."
  exit 1
fi

echo "All checks passed."
