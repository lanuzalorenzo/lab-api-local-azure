#!/usr/bin/env python3
"""Fusiona los informes Cobertura de la solución y aplica un umbral de líneas.

Los informes de coverlet se generan por proyecto de pruebas y repiten líneas de
los proyectos de producción. El script toma el máximo de hits por
(archivo, línea), excluye código generado, de pruebas y la Function
`functions/OrderProcessor` —adaptador sin proyecto de pruebas propio; su caso de
uso vive en Application/Infrastructure, que sí se miden—, exige que los cinco
proyectos de producción aporten datos, falla si aparecen rutas de producción no
reconocidas y falla si la cobertura total queda por debajo del umbral.
"""

from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

PRODUCTION_ROOTS = (
    "EcommerceApi",
    "EcommerceApi.Application",
    "EcommerceApi.Contracts",
    "EcommerceApi.Domain",
    "EcommerceApi.Infrastructure",
)
GENERATED_OR_TEST_SEGMENTS = {"bin", "obj", "tests"}
# functions/OrderProcessor no tiene proyecto de pruebas propio: es un adaptador
# de transporte y el caso de uso que invoca se mide en Application/Infrastructure.
EXCLUDED_PRODUCTION_ROOTS = {"functions"}


class CoverageError(Exception):
    """Error de entrada o de formato de los informes de cobertura."""


def path_parts(raw: str) -> list[str]:
    normalized = raw.replace("\\", "/")
    return [part for part in normalized.split("/") if part not in {"", "."}]


def is_excluded_filename(raw: str) -> bool:
    parts = path_parts(raw)
    return any(
        part in GENERATED_OR_TEST_SEGMENTS or part in EXCLUDED_PRODUCTION_ROOTS
        for part in parts
    )


def normalize_filename(raw: str) -> str | None:
    """Devuelve la ruta relativa al proyecto de producción, o None si se excluye."""
    parts = path_parts(raw)
    if is_excluded_filename(raw):
        return None
    for index, part in enumerate(parts):
        if part in PRODUCTION_ROOTS:
            return "/".join(parts[index:])
    return None


def load_merged_lines(reports_dir: Path) -> dict[str, dict[int, int]]:
    if not reports_dir.is_dir():
        raise CoverageError(f"no existe el directorio de informes: {reports_dir}")
    reports = sorted(reports_dir.rglob("coverage.cobertura.xml"))
    if not reports:
        raise CoverageError(f"no hay informes coverage.cobertura.xml en {reports_dir}")

    merged: dict[str, dict[int, int]] = defaultdict(dict)
    unknown: set[str] = set()
    for report in reports:
        try:
            root = ET.parse(report).getroot()
        except (ET.ParseError, OSError) as error:
            raise CoverageError(f"informe ilegible {report}: {error}") from error
        if root.tag != "coverage":
            raise CoverageError(f"{report}: la raíz XML no es <coverage>")
        for cls in root.findall(".//class"):
            raw_filename = cls.get("filename", "")
            filename = normalize_filename(raw_filename)
            if filename is None:
                if not is_excluded_filename(raw_filename):
                    unknown.add(raw_filename or "<sin filename>")
                continue
            for line in cls.findall("./lines/line"):
                try:
                    number = int(line.get("number", ""))
                    hits = int(line.get("hits", ""))
                except ValueError as error:
                    raise CoverageError(
                        f"{report}: línea con number/hits no numéricos en {filename}"
                    ) from error
                merged[filename][number] = max(merged[filename].get(number, 0), hits)
    if unknown:
        raise CoverageError(
            "rutas de producción no reconocidas en los informes: "
            + ", ".join(sorted(unknown))
        )
    return dict(merged)


def check_coverage(reports_dir: Path, threshold: float) -> tuple[list[str], dict[str, tuple[int, int]]]:
    if not 0 <= threshold <= 100:
        raise CoverageError("el umbral debe estar entre 0 y 100")
    merged = load_merged_lines(reports_dir)
    failures: list[str] = []

    by_root: dict[str, list[int]] = {root: [0, 0] for root in PRODUCTION_ROOTS}
    for filename, lines in merged.items():
        root = filename.split("/", 1)[0]
        if root not in by_root:
            continue
        covered = sum(1 for hits in lines.values() if hits > 0)
        by_root[root][0] += covered
        by_root[root][1] += len(lines)

    for root in PRODUCTION_ROOTS:
        if by_root[root][1] == 0:
            failures.append(f"sin datos de cobertura para el proyecto {root}")
    total_covered = sum(values[0] for values in by_root.values())
    total_lines = sum(values[1] for values in by_root.values())
    if total_lines == 0:
        failures.append("los informes no contienen líneas de producción")
    elif total_covered * 100 < threshold * total_lines:
        failures.append(
            f"cobertura total {total_covered}/{total_lines} "
            f"({total_covered / total_lines:.2%}) por debajo del umbral {threshold:g}%"
        )

    summary = {root: (values[0], values[1]) for root, values in by_root.items()}
    return failures, summary


def render_summary(summary: dict[str, tuple[int, int]], threshold: float) -> str:
    lines = [
        "## Cobertura de líneas",
        "",
        "| Proyecto | Cubiertas | Total | Cobertura |",
        "| --- | ---: | ---: | ---: |",
    ]
    for root in PRODUCTION_ROOTS:
        covered, total = summary[root]
        rate = f"{covered / total:.2%}" if total else "sin datos"
        lines.append(f"| {root} | {covered} | {total} | {rate} |")
    total_covered = sum(covered for covered, _ in summary.values())
    total_lines = sum(total for _, total in summary.values())
    total_rate = f"{total_covered / total_lines:.2%}" if total_lines else "sin datos"
    lines.append(f"| **Total** | **{total_covered}** | **{total_lines}** | **{total_rate}** |")
    lines.append("")
    lines.append(f"Umbral exigido: {threshold:g}% de líneas totales.")
    return "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reports", required=True, type=Path, help="Directorio con informes Cobertura")
    parser.add_argument("--threshold", type=float, default=80.0, help="Umbral mínimo de líneas totales en porcentaje")
    parser.add_argument("--summary", type=Path, help="Archivo Markdown donde añadir el resumen")
    args = parser.parse_args(argv)

    try:
        failures, summary = check_coverage(args.reports, args.threshold)
    except CoverageError as error:
        print(f"FAIL: {error}")
        return 1

    text = render_summary(summary, args.threshold)
    print(text, end="")
    if args.summary:
        with args.summary.open("a", encoding="utf-8") as handle:
            handle.write(text)

    if failures:
        for failure in failures:
            print(f"FAIL: {failure}")
        return 1
    total_covered = sum(covered for covered, _ in summary.values())
    total_lines = sum(total for _, total in summary.values())
    print(
        f"OK: cobertura de líneas {total_covered}/{total_lines} "
        f"({total_covered / total_lines:.2%}) supera el umbral {args.threshold:g}%"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
