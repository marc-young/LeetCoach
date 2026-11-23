from __future__ import annotations

import argparse
import json
import subprocess
import sys
from pathlib import Path
from urllib.parse import unquote, urlparse

SMELLS = {
    "S138": "oversized-function",
    "S107": "too-many-parameters",
    "S3776": "high-complexity",
    "CA1502": "high-complexity",
    "S134": "deep-nesting",
    "S1481": "unused-variable",
    "IDE0051": "unused-class-member",
    "IDE0052": "unused-class-member",
    "IDE0005": "unused-import",
    "S2486": "swallowed-exception",
    "S108": "swallowed-exception",
    "S1135": "warning-comment",
}


SARIF_LOGS = ("src/*/obj/habit-hooks.sarif", "tests/*/obj/habit-hooks.sarif")


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("dotnet")
    parser.add_argument("files", nargs="*")
    return parser.parse_args(argv)


def build(dotnet: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [dotnet, "build", "--nologo", "-v", "q"],
        capture_output=True, encoding="utf-8", errors="replace",
    )


def local_path(uri: str) -> str:
    parsed = urlparse(uri)
    path = unquote(parsed.path) if parsed.scheme == "file" else unquote(uri)
    return path.lstrip("/") if len(path) > 2 and path[2] == ":" else path


def location(result: dict) -> tuple[str, int] | None:
    for entry in result.get("locations") or []:
        physical = entry.get("physicalLocation") or {}
        uri = (physical.get("artifactLocation") or {}).get("uri")
        if uri:
            return local_path(uri), (physical.get("region") or {}).get("startLine", 1)
    return None


def project_relative(path: str, project: Path) -> str | None:
    try:
        return Path(path).resolve().relative_to(project).as_posix()
    except ValueError:
        return None


def issues(logs: list[Path], scoped: set[str], project: Path) -> dict[str, list[dict]]:
    by_smell: dict[str, list[dict]] = {}
    for log in logs:
        for run in json.loads(log.read_text(encoding="utf-8-sig"))["runs"]:
            for result in run.get("results", []):
                if result.get("suppressions"):
                    continue
                where = location(result)
                relative = where and project_relative(where[0], project)
                if relative not in scoped:
                    continue
                rule = result["ruleId"]
                by_smell.setdefault(SMELLS.get(rule, rule), []).append({
                    "key": relative,
                    "details": {"file": relative, "line": where[1],
                                "message": result["message"]["text"], "source": f"roslyn:{rule}"},
                })
    return by_smell


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv if argv is not None else sys.argv[1:])
    project = Path.cwd().resolve()
    scoped = {Path(f).as_posix().removeprefix("./") for f in args.files}
    result = build(args.dotnet)
    logs = sorted(log for pattern in SARIF_LOGS for log in project.glob(pattern))
    if result.returncode != 0 or not logs:
        sys.stderr.write(result.stdout[-4000:] + result.stderr[-2000:] or "dotnet build wrote no SARIF log\n")
        return 1
    found = issues(logs, scoped, project)
    print(json.dumps([{"smell": smell, "details": {}, "issues": items} for smell, items in found.items()]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
