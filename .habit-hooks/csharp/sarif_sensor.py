"""The C# sensor: builds the solution and reads each project's obj/habit-hooks.sarif.

Directory.Build.props makes every compile log its diagnostics there, with the
coached rules from habit.globalconfig at suggestion severity (SARIF level
"note"). A sensor that read those logs on trust could report a clean run that
checked nothing, so it refuses to answer unless every project's log is present,
was written by the project's latest compile, and shows every coached rule
switched on. Suppressing a coached rule in source ([SuppressMessage], #pragma)
does not hide it: the snooze index is the only way to exempt a finding, and only
the user changes it.

Tests: python -m unittest discover -s .habit-hooks/csharp -p "test_*.py"
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from dataclasses import dataclass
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
COACHED_LEVEL = "note"
PROJECT_GLOBS = ("src/*/*.csproj", "tests/*/*.csproj")
LOG_NAME = "habit-hooks.sarif"
# The compiler writes the log and the assembly in one compile; allow for the order and file-system timestamps.
STALE_TOLERANCE_SECONDS = 10
BUILD_TIMEOUT_SECONDS = 900
OUTPUT_TAIL = 4000


class SensorError(Exception):
    pass


@dataclass(frozen=True)
class Issue:
    smell: str
    file: str
    line: int
    message: str
    rule: str
    suppressed: bool


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("dotnet")
    parser.add_argument("--no-build", action="store_true", help="read the logs the last build left")
    parser.add_argument("files", nargs="*")
    return parser.parse_args(argv)


def build(dotnet: str, project: Path) -> None:
    try:
        result = subprocess.run(
            [dotnet, "build", "--nologo", "-v", "q"],
            cwd=project, capture_output=True, encoding="utf-8", errors="replace",
            timeout=BUILD_TIMEOUT_SECONDS,
        )
    except subprocess.TimeoutExpired as error:
        raise SensorError(f"dotnet build did not finish within {BUILD_TIMEOUT_SECONDS}s") from error
    except OSError as error:
        raise SensorError(f"could not run dotnet build: {error}") from error
    if result.returncode != 0:
        output = (result.stdout + result.stderr).strip()[-OUTPUT_TAIL:]
        raise SensorError(f"dotnet build failed (exit {result.returncode}); fix the build first:\n{output}")


def projects(root: Path) -> list[Path]:
    found = sorted(csproj for pattern in PROJECT_GLOBS for csproj in root.glob(pattern))
    if not found:
        raise SensorError(f"no projects match {', '.join(PROJECT_GLOBS)} under {root}")
    return found


def log_of(csproj: Path) -> Path:
    return csproj.parent / "obj" / LOG_NAME


def newest_assembly_time(csproj: Path) -> float | None:
    assemblies = [p for p in (csproj.parent / "obj").glob(f"*/*/{csproj.stem}.dll") if p.is_file()]
    return max((p.stat().st_mtime for p in assemblies), default=None)


def check_fresh(csproj: Path, log: Path) -> None:
    if not log.is_file():
        raise SensorError(
            f"{csproj.stem} wrote no {LOG_NAME}: Directory.Build.props must set ErrorLog to obj/{LOG_NAME}"
        )
    assembly = newest_assembly_time(csproj)
    if assembly is not None and assembly - log.stat().st_mtime > STALE_TOLERANCE_SECONDS:
        raise SensorError(
            f"{csproj.stem}'s {LOG_NAME} is older than its last compile, so it describes code that has "
            "changed since: Directory.Build.props must keep ErrorLog pointing at it"
        )


def read_run(log: Path) -> dict:
    try:
        document = json.loads(log.read_text(encoding="utf-8-sig"))
        run = document["runs"][0]
    except (OSError, UnicodeDecodeError, json.JSONDecodeError, KeyError, IndexError, TypeError) as error:
        raise SensorError(f"{log} is not a readable SARIF log ({type(error).__name__}: {error})") from error
    if not isinstance(run, dict):
        raise SensorError(f"{log} is not a readable SARIF log (its run is not an object)")
    return run


def effective_levels(run: dict) -> dict[str, str]:
    levels: dict[str, str] = {}
    for invocation in run.get("invocations") or []:
        for override in (invocation or {}).get("ruleConfigurationOverrides") or []:
            rule = ((override or {}).get("descriptor") or {}).get("id")
            configuration = (override or {}).get("configuration") or {}
            if not rule:
                continue
            if configuration.get("enabled") is False:
                levels[rule] = "off"
            elif "level" in configuration:
                levels[rule] = str(configuration["level"])
    return levels


def check_coached_rules(csproj: Path, run: dict) -> None:
    levels = effective_levels(run)
    wrong = {rule: levels.get(rule, "not configured") for rule in SMELLS if levels.get(rule) != COACHED_LEVEL}
    if wrong:
        listed = ", ".join(f"{rule} is {level}" for rule, level in sorted(wrong.items()))
        raise SensorError(
            f"{csproj.stem} did not compile with the coached rules on ({listed}); they must be "
            f"'suggestion' in .habit-hooks/csharp/habit.globalconfig, loaded by Directory.Build.props"
        )


def local_path(uri: str) -> str:
    parsed = urlparse(uri)
    path = unquote(parsed.path) if parsed.scheme == "file" else unquote(uri)
    return path.lstrip("/") if len(path) > 2 and path[2] == ":" else path


def location(result: dict) -> tuple[str, int] | None:
    for entry in result.get("locations") or []:
        physical = (entry or {}).get("physicalLocation") or {}
        uri = (physical.get("artifactLocation") or {}).get("uri")
        if uri:
            line = (physical.get("region") or {}).get("startLine")
            return local_path(uri), line if isinstance(line, int) and line > 0 else 1
    return None


def project_relative(path: str, root: Path) -> str | None:
    try:
        return Path(path).resolve().relative_to(root).as_posix()
    except (ValueError, OSError):
        return None


def issues_in(run: dict, scoped: set[str], root: Path) -> list[Issue]:
    found = []
    for result in run.get("results") or []:
        if not isinstance(result, dict):
            continue
        rule = result.get("ruleId")
        suppressed = bool(result.get("suppressions"))
        if not rule or (suppressed and rule not in SMELLS):
            continue
        where = location(result)
        relative = project_relative(where[0], root) if where else None
        if relative is None or relative not in scoped:
            continue
        message = str((result.get("message") or {}).get("text") or rule)
        found.append(Issue(SMELLS.get(rule, rule), relative, where[1], message, rule, suppressed))
    return found


def findings(issues: list[Issue]) -> list[dict]:
    by_smell: dict[str, list[dict]] = {}
    seen = set()
    for issue in issues:
        identity = (issue.rule, issue.file, issue.line, issue.message)
        if identity in seen:
            continue
        seen.add(identity)
        message = issue.message + (" (suppressed in source; suppressions don't exempt coached rules)"
                                   if issue.suppressed else "")
        by_smell.setdefault(issue.smell, []).append({
            "key": issue.file,
            "details": {"file": issue.file, "line": issue.line, "message": message,
                        "source": f"roslyn:{issue.rule}"},
        })
    return [{"smell": smell, "details": {}, "issues": items} for smell, items in by_smell.items()]


def scan(root: Path, scoped: set[str]) -> list[dict]:
    issues: list[Issue] = []
    for csproj in projects(root):
        log = log_of(csproj)
        check_fresh(csproj, log)
        run = read_run(log)
        check_coached_rules(csproj, run)
        issues.extend(issues_in(run, scoped, root))
    return findings(issues)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv if argv is not None else sys.argv[1:])
    root = Path.cwd().resolve()
    scoped = {Path(f).as_posix().removeprefix("./") for f in args.files}
    try:
        if not args.no_build:
            build(args.dotnet, root)
        result = scan(root, scoped)
    except SensorError as error:
        sys.stderr.write(f"csharp sensor: {error}\n")
        return 1
    except Exception as error:  # noqa: BLE001 - one line naming the failure beats a traceback in an agent's tail
        sys.stderr.write(f"csharp sensor: unexpected {type(error).__name__}: {error}\n")
        return 1
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
