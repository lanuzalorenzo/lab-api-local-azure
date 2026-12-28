#!/usr/bin/env python3
"""Pruebas unitarias de tests/coverage/check_coverage.py con informes sintéticos."""

from __future__ import annotations

import contextlib
import io
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_coverage  # noqa: E402


def write_report(path: Path, classes: list[tuple[str, list[tuple[int, int]]]]) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    body = []
    for filename, lines in classes:
        rendered = "".join(
            f'          <line number="{number}" hits="{hits}" />\n' for number, hits in lines
        )
        body.append(
            "      <class name=\"Synthetic\" filename=\""
            + filename
            + '">\n        <lines>\n'
            + rendered
            + "        </lines>\n      </class>\n"
        )
    path.write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<coverage line-rate="0" version="1.9">\n  <packages>\n    <package name="Synthetic">\n'
        "      <classes>\n"
        + "".join(body)
        + "      </classes>\n    </package>\n  </packages>\n</coverage>\n",
        encoding="utf-8",
    )
    return path


def full_classes(covered: int, total: int) -> list[tuple[str, list[tuple[int, int]]]]:
    """Reparte líneas cubiertas y descubiertas entre los cinco proyectos exigidos."""
    roots = list(check_coverage.PRODUCTION_ROOTS)
    remaining_covered = covered
    remaining_total = total
    classes: list[tuple[str, list[tuple[int, int]]]] = []
    for index, root in enumerate(roots):
        projects_left = len(roots) - index
        lines_for_root = max(1, remaining_total // projects_left)
        lines_for_root = min(lines_for_root, remaining_total)
        covered_here = min(remaining_covered, lines_for_root)
        lines = [(number + 1, 1 if number < covered_here else 0) for number in range(lines_for_root)]
        classes.append((f"{root}/Synthetic.cs", lines))
        remaining_covered -= covered_here
        remaining_total -= lines_for_root
    return classes


class CheckCoverageTests(unittest.TestCase):
    def run_main(self, reports: Path, threshold: float = 80.0, summary: Path | None = None) -> tuple[int, str]:
        argv = ["--reports", str(reports), "--threshold", str(threshold)]
        if summary is not None:
            argv += ["--summary", str(summary)]
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = check_coverage.main(argv)
        return code, output.getvalue()

    def test_merges_hits_and_excludes_non_production_paths(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_report(
                root / "a" / "coverage.cobertura.xml",
                [
                    ("EcommerceApi/Program.cs", [(1, 0), (2, 1)]),
                    ("EcommerceApi/obj/Debug/Generated.cs", [(1, 1)]),
                    ("tests/EcommerceApi.Tests/Test.cs", [(1, 1)]),
                    ("functions/OrderProcessor/Function.cs", [(1, 1)]),
                ],
            )
            write_report(
                root / "b" / "coverage.cobertura.xml",
                [
                    ("EcommerceApi/Program.cs", [(1, 3), (2, 0)]),
                    (r"EcommerceApi.Application\Handler.cs", [(10, 1)]),
                ],
            )
            merged = check_coverage.load_merged_lines(root)
        self.assertEqual(set(merged), {"EcommerceApi/Program.cs", "EcommerceApi.Application/Handler.cs"})
        self.assertEqual(merged["EcommerceApi/Program.cs"], {1: 3, 2: 1})
        self.assertEqual(merged["EcommerceApi.Application/Handler.cs"], {10: 1})

    def test_normalizes_absolute_paths(self) -> None:
        self.assertEqual(
            check_coverage.normalize_filename("/workspace/repo/EcommerceApi.Domain/Product.cs"),
            "EcommerceApi.Domain/Product.cs",
        )
        self.assertIsNone(check_coverage.normalize_filename("/tmp/other/Library.cs"))

    def test_passes_at_threshold_and_writes_summary(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            reports = root / "reports"
            summary = root / "summary.md"
            write_report(reports / "r" / "coverage.cobertura.xml", full_classes(80, 100))
            code, output = self.run_main(reports, 80.0, summary)
            summary_text = summary.read_text(encoding="utf-8")
        self.assertEqual(code, 0, output)
        self.assertIn("OK: cobertura de líneas 80/100", output)
        self.assertIn("| **Total** | **80** | **100** | **80.00%** |", summary_text)

    def test_fails_below_threshold(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            reports = Path(tmp) / "reports"
            write_report(reports / "r" / "coverage.cobertura.xml", full_classes(79, 100))
            code, output = self.run_main(reports, 80.0)
        self.assertEqual(code, 1)
        self.assertIn("FAIL: cobertura total 79/100", output)

    def test_fails_when_a_production_root_has_no_data(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            reports = Path(tmp) / "reports"
            classes = [
                (f"{root}/Synthetic.cs", [(1, 1)])
                for root in check_coverage.PRODUCTION_ROOTS
                if root != "EcommerceApi.Contracts"
            ]
            write_report(reports / "r" / "coverage.cobertura.xml", classes)
            code, output = self.run_main(reports, 50.0)
        self.assertEqual(code, 1)
        self.assertIn("FAIL: sin datos de cobertura para el proyecto EcommerceApi.Contracts", output)

    def test_fails_without_reports(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            code, output = self.run_main(Path(tmp), 80.0)
        self.assertEqual(code, 1)
        self.assertIn("FAIL: no hay informes coverage.cobertura.xml", output)

    def test_fails_on_unrecognized_production_paths(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            reports = Path(tmp) / "reports"
            classes = full_classes(100, 100) + [("EcommerceApi.New/Widget.cs", [(1, 1)])]
            write_report(reports / "r" / "coverage.cobertura.xml", classes)
            code, output = self.run_main(reports, 80.0)
        self.assertEqual(code, 1)
        self.assertIn(
            "FAIL: rutas de producción no reconocidas en los informes: EcommerceApi.New/Widget.cs",
            output,
        )

    def test_fails_on_malformed_report(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            reports = Path(tmp) / "reports"
            write_report(reports / "r" / "coverage.cobertura.xml", full_classes(100, 100))
            broken = reports / "bad" / "coverage.cobertura.xml"
            broken.parent.mkdir(parents=True)
            broken.write_text("<coverage>", encoding="utf-8")
            code, output = self.run_main(reports, 80.0)
        self.assertEqual(code, 1)
        self.assertIn("FAIL: informe ilegible", output)


if __name__ == "__main__":
    unittest.main()
