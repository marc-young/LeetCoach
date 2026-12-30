#!/usr/bin/env bash
# Prints one factory job's metrics for `factory_ledger.py sync` (software-factory #43):
#
#   bash factory/metrics.sh <job folder>
#
# Habit hooks: how many smells habit-hooks caught and the builder cleared (from
# habit-hooks.jsonl, which .habit-hooks/check.sh appends to), how many smell fixes
# the code reviewer judged genuine (its SMELL FIXES line), and what the checks cost.
# Everything in the job folder was written by agents or scripts: it is read as data,
# and a file that is missing or doesn't parse counts as no data, never as an error.
set -euo pipefail

[[ $# -eq 1 && -d "$1" ]] || { echo "usage: bash factory/metrics.sh <job folder>" >&2; exit 2; }

py=""
for candidate in python3 python; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import sys' >/dev/null 2>&1; then
    py="$candidate"
    break
  fi
done
[[ -n "$py" ]] || { echo "metrics.sh: no working python3 or python on PATH." >&2; exit 2; }

PYTHONUTF8=1 exec "$py" - "$1" <<'EOF'
import json, re, sys
from collections import Counter
from pathlib import Path

job = Path(sys.argv[1])
HOOKS_FAIL = re.compile(r"^habit-hooks: FAIL", re.M)
CONFIG_FAIL = "this branch changes habit-hooks config"


def read(path):
    try:
        return path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""


def runs():
    out = []
    for line in read(job / "habit-hooks.jsonl").splitlines():
        try:
            run = json.loads(line)
        except ValueError:
            continue
        if isinstance(run, dict) and isinstance(run.get("issues"), list):
            out.append(run)
    return out


# One issue is (smell, key, file). Several can share that identity (two long
# methods in one file), so a run is a Counter of identities.
def issues(run):
    return Counter(tuple(str(x) for x in i) for i in run["issues"]
                   if isinstance(i, list) and len(i) == 3)


def rounds():
    found = [p for p in job.glob("round-*") if p.is_dir() and p.name[6:].isdigit()]
    return sorted(found, key=lambda p: int(p.name[6:]))


all_runs = runs()
peak = Counter()
for run in all_runs:
    peak |= issues(run)  # the most of each identity any run saw
last = issues(all_runs[-1]) if all_runs else Counter()
caught = sum(peak.values())
cleared = sum(max(0, n - last[k]) for k, n in peak.items())
by_smell = Counter()
for (smell, _key, _file), n in peak.items():
    by_smell[smell[:40]] += n
seconds = sum(r["seconds"] for r in all_runs
              if isinstance(r.get("seconds"), int) and r["seconds"] >= 0)

# The code reviewer's judgement from the last round that has one.
genuine, suppressions, judged = None, 0, False
for rd in reversed(rounds()):
    review = read(rd / "review-code.md")
    fixes = re.search(r"^SMELL FIXES:\s*(\d+)\s*/\s*(\d+)\s*$", review, re.M)
    supp = re.search(r"^SUPPRESSIONS:\s*(\d+)\s*$", review, re.M)
    if fixes or supp:
        judged = True
        if fixes and 0 < int(fixes[2]) and int(fixes[1]) <= int(fixes[2]):
            genuine = [int(fixes[1]), int(fixes[2])]
        suppressions = int(supp[1]) if supp else 0
        break

gate_fails = config_changes = 0
for rd in rounds():
    log = read(rd / "checks.log")
    if read(rd / "checks.md").startswith("GATE: FAIL") and HOOKS_FAIL.search(log):
        gate_fails += 1
    if CONFIG_FAIL in log:
        config_changes += 1

try:
    stage = json.loads(read(job / "job.json") or "{}").get("stage")
except (ValueError, AttributeError):
    stage = None
final_log = read(rounds()[-1] / "checks.log") if rounds() else ""
escalated = int(stage == "needs-human" and bool(HOOKS_FAIL.search(final_log)))

if not (all_runs or judged or gate_fails or config_changes):
    print(json.dumps({"groups": []}))
    sys.exit(0)

metrics = {"caught": caught, "cleared": cleared}
if genuine:
    metrics["genuine"] = genuine
metrics.update({
    "runs": len(all_runs),
    "check min": round(seconds / 60),
    "gate fails": gate_fails,
    "escalated": escalated,
    "circumventions": config_changes + suppressions,
})
group = {
    "name": "Habit hooks",
    "metrics": metrics,
    "card": [k for k in ("cleared", "genuine") if k in metrics],
    "breakdown": dict(by_smell.most_common(20)),
}
print(json.dumps({"groups": [group]}))
EOF
