from __future__ import annotations

import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))

import sarif_sensor as sensor  # noqa: E402


def coached_overrides(**changed: dict) -> list[dict]:
    return [{"descriptor": {"id": rule}, "configuration": changed.get(rule, {"level": "note"})}
            for rule in sensor.SMELLS]


def result(rule: str, file: Path, line: int = 3, suppressed: bool = False) -> dict:
    entry = {"ruleId": rule, "level": "note", "message": {"text": f"{rule} message"},
             "locations": [{"physicalLocation": {"artifactLocation": {"uri": file.resolve().as_uri()},
                                                 "region": {"startLine": line}}}]}
    if suppressed:
        entry["suppressions"] = [{"kind": "inSource"}]
    return entry


class Project:
    def __init__(self, root: Path, name: str = "Demo") -> None:
        self.root = root
        self.dir = root / "src" / name
        self.dir.mkdir(parents=True)
        self.csproj = self.dir / f"{name}.csproj"
        self.csproj.write_text("<Project />", encoding="utf-8")
        self.source = self.dir / "Code.cs"
        self.source.write_text("class C {}", encoding="utf-8")
        self.log = self.dir / "obj" / sensor.LOG_NAME
        self.log.parent.mkdir()

    def write_log(self, results: list[dict], overrides: list[dict] | None = None) -> None:
        run = {"results": results,
               "invocations": [{"ruleConfigurationOverrides": coached_overrides() if overrides is None else overrides}]}
        self.log.write_text(json.dumps({"runs": [run]}), encoding="utf-8")

    def write_assembly(self, age_seconds: float = 0) -> None:
        assembly = self.dir / "obj" / "Debug" / "net10.0" / f"{self.csproj.stem}.dll"
        assembly.parent.mkdir(parents=True, exist_ok=True)
        assembly.write_bytes(b"MZ")
        stamp = time.time() - age_seconds
        os.utime(assembly, (stamp, stamp))

    @property
    def relative_source(self) -> str:
        return self.source.relative_to(self.root).as_posix()


class SensorTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name).resolve()
        self.project = Project(self.root)

    def tearDown(self) -> None:
        self.tmp.cleanup()

    def scan(self) -> list[dict]:
        return sensor.scan(self.root, {self.project.relative_source})

    def test_a_coached_rule_becomes_its_smell(self) -> None:
        self.project.write_log([result("S3776", self.project.source, line=7)])
        [finding] = self.scan()
        self.assertEqual(finding["smell"], "high-complexity")
        self.assertEqual(finding["issues"][0]["details"]["line"], 7)
        self.assertEqual(finding["issues"][0]["key"], self.project.relative_source)

    def test_an_unmapped_rule_passes_through_under_its_own_name(self) -> None:
        self.project.write_log([result("xUnit1044", self.project.source)])
        self.assertEqual([f["smell"] for f in self.scan()], ["xUnit1044"])

    def test_a_suppressed_coached_rule_is_still_reported(self) -> None:
        self.project.write_log([result("S138", self.project.source, suppressed=True)])
        [finding] = self.scan()
        self.assertIn("suppressed in source", finding["issues"][0]["details"]["message"])

    def test_a_suppressed_unmapped_rule_is_dropped(self) -> None:
        self.project.write_log([result("CA1000", self.project.source, suppressed=True)])
        self.assertEqual(self.scan(), [])

    def test_a_file_outside_the_scope_is_dropped(self) -> None:
        other = self.project.dir / "Other.cs"
        other.write_text("class D {}", encoding="utf-8")
        self.project.write_log([result("S3776", other)])
        self.assertEqual(self.scan(), [])

    def test_the_same_diagnostic_from_two_logs_is_reported_once(self) -> None:
        twin = Project(self.root, "Twin")
        twin.write_log([result("S3776", self.project.source)])
        self.project.write_log([result("S3776", self.project.source)])
        [finding] = self.scan()
        self.assertEqual(len(finding["issues"]), 1)

    def test_a_result_without_a_location_is_ignored(self) -> None:
        self.project.write_log([{"ruleId": "S3776", "message": {"text": "no location"}}, "junk", {}])
        self.assertEqual(self.scan(), [])

    def test_a_missing_log_fails(self) -> None:
        with self.assertRaisesRegex(sensor.SensorError, "wrote no habit-hooks.sarif"):
            self.scan()

    def test_a_corrupt_log_fails_by_name(self) -> None:
        self.project.log.write_text("{ not json", encoding="utf-8")
        with self.assertRaisesRegex(sensor.SensorError, "not a readable SARIF log"):
            self.scan()

    def test_a_log_without_runs_fails_by_name(self) -> None:
        self.project.log.write_text(json.dumps({"runs": []}), encoding="utf-8")
        with self.assertRaisesRegex(sensor.SensorError, "not a readable SARIF log"):
            self.scan()

    def test_a_coached_rule_switched_off_fails(self) -> None:
        self.project.write_log([], coached_overrides(S3776={"enabled": False}))
        with self.assertRaisesRegex(sensor.SensorError, "S3776 is off"):
            self.scan()

    def test_a_coached_rule_at_another_level_fails(self) -> None:
        self.project.write_log([], coached_overrides(S138={"level": "warning"}))
        with self.assertRaisesRegex(sensor.SensorError, "S138 is warning"):
            self.scan()

    def test_a_log_with_no_rule_configuration_fails(self) -> None:
        self.project.write_log([], overrides=[])
        with self.assertRaisesRegex(sensor.SensorError, "not configured"):
            self.scan()

    def test_a_log_older_than_the_last_compile_fails(self) -> None:
        self.project.write_log([])
        stamp = time.time() - 3600
        os.utime(self.project.log, (stamp, stamp))
        self.project.write_assembly()
        with self.assertRaisesRegex(sensor.SensorError, "older than its last compile"):
            self.scan()

    def test_a_log_written_with_its_compile_is_fresh(self) -> None:
        self.project.write_assembly(age_seconds=2)
        self.project.write_log([])
        self.assertEqual(self.scan(), [])

    def test_no_projects_fails(self) -> None:
        with tempfile.TemporaryDirectory() as empty:
            with self.assertRaisesRegex(sensor.SensorError, "no projects match"):
                sensor.scan(Path(empty), set())

    def test_main_reports_a_failure_in_one_line_and_exits_1(self) -> None:
        cwd = Path.cwd()
        os.chdir(self.root)
        try:
            from contextlib import redirect_stderr
            from io import StringIO
            stderr = StringIO()
            with redirect_stderr(stderr):
                code = sensor.main(["dotnet", "--no-build", "--", self.project.relative_source])
        finally:
            os.chdir(cwd)
        self.assertEqual(code, 1)
        self.assertTrue(stderr.getvalue().startswith("csharp sensor: "))
        self.assertNotIn("Traceback", stderr.getvalue())

    def test_a_dotnet_that_cannot_start_fails_by_name(self) -> None:
        with self.assertRaisesRegex(sensor.SensorError, "could not run dotnet build"):
            sensor.build(str(self.root / "no-such-dotnet.exe"), self.root)


if __name__ == "__main__":
    unittest.main()
