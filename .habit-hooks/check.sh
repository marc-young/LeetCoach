#!/usr/bin/env bash
# Runs habit-hooks on this branch: the full coaching, then a short summary last,
# where the factory's gate shows the tail of the output to the builder.
#
#   bash .habit-hooks/check.sh                  # what this branch changed since it left origin/<base>
#   bash .habit-hooks/check.sh --all            # any habit-hooks scope flags instead
#
# Exit 0 clean, 1 an enforced smell to fix, 2 the check could not run. It never
# reports clean for a check it did not run: a missing tool or a broken sensor is exit 2.
set -uo pipefail
started=$SECONDS

TIMEOUT_SECONDS=1200
SUMMARY_SMELLS=12
SUMMARY_PLACES=3

fail() {
  printf 'habit-hooks: %s\n' "$1" >&2
  exit 2
}

python_cmd=""
for candidate in python3 python; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import sys' >/dev/null 2>&1; then
    python_cmd="$candidate"
    break
  fi
done
[[ -n "$python_cmd" ]] || fail "no working python3 or python on PATH; install Python 3.11+."

# pip --user installs habit-hooks' commands into a scripts directory that is often not on PATH.
add_python_scripts_to_path() {
  local dir
  while IFS= read -r dir; do
    dir="${dir%$'\r'}"
    [[ -n "$dir" ]] || continue
    if command -v cygpath >/dev/null 2>&1; then
      dir="$(cygpath -u "$dir")"
    fi
    [[ -d "$dir" ]] && PATH="$dir:$PATH"
  done < <("$python_cmd" -c 'import os, sysconfig
for scheme in (f"{os.name}_user", None):
    try:
        print(sysconfig.get_path("scripts", scheme) if scheme else sysconfig.get_path("scripts"))
    except KeyError:
        pass' 2>/dev/null)
}

if ! command -v habit-sensors >/dev/null 2>&1 || ! command -v habit-mapper >/dev/null 2>&1; then
  add_python_scripts_to_path
fi
for tool in habit-sensors habit-mapper; do
  command -v "$tool" >/dev/null 2>&1 \
    || fail "$tool isn't installed. Install habit-hooks (see the 'Habit Hooks' section of CLAUDE.md)."
done

# A relative cd keeps the caller's spelling of the path. git's --show-toplevel can
# differ in case (C:/Repos/LeetCoach for a cd'd C:/Repos/leetcoach), and a build run
# under another spelling misses .editorconfig sections such as the migrations'
# generated_code, so the generated migrations fail CA1861.
cdup="$(git rev-parse --show-cdup 2>/dev/null)" || fail "not inside a git checkout."
cdup="${cdup%$'\r'}"
if [[ -n "$cdup" ]]; then
  cd "$cdup" || fail "can't enter the checkout's top directory ($cdup)."
fi

scope=("$@")
if [[ ${#scope[@]} -eq 0 ]]; then
  base_branch="$("$python_cmd" -c 'import json, sys
try:
    print(json.load(open("factory/config.json", encoding="utf-8")).get("base_branch") or "main")
except Exception:
    print("main")' 2>/dev/null)"
  base_branch="${base_branch%$'\r'}"
  base="origin/${base_branch:-main}"
  if git rev-parse --verify --quiet "$base^{commit}" >/dev/null && git merge-base "$base" HEAD >/dev/null 2>&1; then
    scope=(--branch "$base")
  else
    printf 'habit-hooks: %s is not an ancestor this checkout can find; checking every file instead.\n' "$base" >&2
    scope=(--all)
  fi
fi

work="$(mktemp -d)" || fail "can't create a temporary directory."
trap 'rm -rf "$work"' EXIT

with_timeout() {
  if command -v timeout >/dev/null 2>&1; then
    timeout "$TIMEOUT_SECONDS" "$@"
  else
    "$@"
  fi
}

with_timeout habit-sensors "${scope[@]}" >"$work/findings.json" 2>"$work/sensors.err"
sensors_code=$?
cat "$work/sensors.err" >&2
if [[ $sensors_code -eq 124 ]]; then
  fail "habit-sensors did not finish within ${TIMEOUT_SECONDS}s."
fi

habit-mapper <"$work/findings.json"
mapper_code=$?

# The mapper coaches a broken sensor as the enforced smell 'incomplete-run' and
# exits 1 for it, the same as for a real smell. A check that didn't run is exit 2.
code=$mapper_code
if [[ $sensors_code -ne 0 || $mapper_code -eq 2 ]] || grep -q '"incomplete-run"' "$work/findings.json"; then
  code=2
fi

cat >"$work/summary.py" <<'EOF'
import json, sys

for stream in (sys.stdout, sys.stderr):
    stream.reconfigure(encoding="utf-8", errors="replace")

code, max_smells, max_places, scope = int(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3]), sys.argv[4]
try:
    findings = json.load(sys.stdin)
    if not isinstance(findings, list):
        findings = []
except ValueError:
    findings = []

def place(issue):
    details = issue.get("details") if isinstance(issue, dict) else None
    details = details if isinstance(details, dict) else {}
    file = details.get("file") or issue.get("key") if isinstance(issue, dict) else None
    line = details.get("line") or details.get("startLine")
    text = str(file or details.get("message") or "")
    if "\n" in text or len(text) > 120:
        return " / ".join(part.strip() for part in text.splitlines() if part.strip())[:240]
    return f"{text}:{line}" if text and line else text

verdict = {0: "PASS", 1: "FAIL: an enforced smell to fix"}.get(code, "FAIL: the check could not run")
print()
print(f"── habit-hooks summary ({scope}) ──")
print(f"habit-hooks: {verdict} (exit {code}).")
shown = 0
for finding in findings:
    if not isinstance(finding, dict) or shown >= max_smells:
        continue
    issues = finding.get("issues") if isinstance(finding.get("issues"), list) else []
    places = [p for p in (place(i) for i in issues) if p]
    more = f" (+{len(places) - max_places} more)" if len(places) > max_places else ""
    print(f"  {finding.get('smell', '?')}: {', '.join(places[:max_places]) or 'see above'}{more}")
    shown += 1
if len(findings) > shown:
    print(f"  … and {len(findings) - shown} more smells above")
if code == 1:
    print("Fix every enforced smell in its own commit, following its guide above.")
    print("Never snooze, suppress or reconfigure a rule: only the user does that.")
elif code == 2:
    print("Read the 'incomplete-run' coaching above: a tool is missing or a sensor broke.")
EOF

native_path() {
  if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi
}
PYTHONUTF8=1 "$python_cmd" "$(native_path "$work/summary.py")" "$code" "$SUMMARY_SMELLS" "$SUMMARY_PLACES" "${scope[*]}" \
  <"$work/findings.json" || printf 'habit-hooks: exit %s (the summary could not be written).\n' "$code"

# A factory job's run is appended to factory/jobs/<job-id>/habit-hooks.jsonl in the
# main checkout, for factory/metrics.sh. Outside a factory worktree it does nothing,
# and logging never changes what this script prints or exits with.
log_run() {
  local branch job_id common job_dir top head dirty=0
  branch="$(git symbolic-ref --quiet --short HEAD 2>/dev/null)" || return 0
  branch="${branch%$'\r'}"
  job_id="${branch#factory/}"
  [[ "$branch" == factory/* && "$job_id" =~ ^[0-9]{3}-[a-z0-9-]+$ ]] || return 0
  common="$(git rev-parse --path-format=absolute --git-common-dir 2>/dev/null)" || return 0
  job_dir="$(dirname "${common%$'\r'}")/factory/jobs/$job_id"
  [[ -d "$job_dir" ]] || return 0
  top="$(git rev-parse --show-toplevel 2>/dev/null)"; top="${top%$'\r'}"
  head="$(git rev-parse HEAD 2>/dev/null)"; head="${head%$'\r'}"
  [[ -z "$(git status --porcelain 2>/dev/null)" ]] || dirty=1

  cat >"$work/log.py" <<'PY'
import datetime, json, sys

code, seconds, scope, source, head, dirty, top, path = sys.argv[1:9]
top = top.replace("\\", "/").rstrip("/").lower()

# One identity per issue, the same whichever spelling of the worktree path a sensor used.
def where(value):
    p = str(value or "").replace("\\", "/").lower()
    return p[len(top) + 1:] if top and p.startswith(top + "/") else p

try:
    findings = json.load(sys.stdin)
except ValueError:
    findings = []
issues = []
for finding in findings if isinstance(findings, list) else []:
    if not isinstance(finding, dict) or finding.get("smell") == "incomplete-run":
        continue
    for issue in finding.get("issues") if isinstance(finding.get("issues"), list) else []:
        if isinstance(issue, dict):
            details = issue.get("details") if isinstance(issue.get("details"), dict) else {}
            issues.append([str(finding.get("smell")), where(issue.get("key")), where(details.get("file"))])
record = {
    "time": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
    "source": source, "scope": scope, "head": head, "dirty": dirty == "1",
    "exit": int(code), "seconds": int(seconds), "issues": issues,
}
with open(path, "a", encoding="utf-8") as out:
    out.write(json.dumps(record) + "\n")
PY
  PYTHONUTF8=1 "$python_cmd" "$(native_path "$work/log.py")" "$code" "$((SECONDS - started))" \
    "${scope[*]}" "${HABIT_HOOKS_SOURCE:-direct}" "$head" "$dirty" "$top" "$job_dir/habit-hooks.jsonl" \
    <"$work/findings.json" 2>/dev/null
}
log_run || true

exit "$code"
