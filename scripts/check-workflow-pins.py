#!/usr/bin/env python3
"""Comprueba que las acciones de terceros de los workflows estén fijadas a un SHA.

Una etiqueta o rama de GitHub Actions es mutable: quien controle el repositorio
de la acción puede moverla y ejecutar código distinto en el siguiente run. Este
check exige un SHA completo de 40 hexadecimales para toda acción remota de
terceros. Las acciones propias `lanuzalorenzo/core/*` se admiten con etiqueta de
versión (`vX`, `vX.Y`, `vX.Y.Z`) porque su publicación sigue la convención de
`core`; las rutas locales `./` no salen del repositorio.

Antes de auditar ejecuta autopruebas internas para que una regresión que acepte
todo no pase en un workflow limpio.

Uso:
    python3 scripts/check-workflow-pins.py [rutas...] [--report ARCHIVO]

Sin rutas, revisa `.github/workflows`. `--report` añade al archivo indicado un
informe en Markdown, pensado para `$GITHUB_STEP_SUMMARY`.

Código de salida:
    0 = todas las referencias remotas de terceros usan SHA completo
    1 = hay referencias mutables, imágenes sin digest o sintaxis no soportada
    2 = no se pudo leer la ruta, no hay workflows o falló una autoprueba
"""

from __future__ import annotations

import argparse
import re
import sys
from dataclasses import dataclass
from pathlib import Path

KEY = r"""(?:[A-Za-z_][A-Za-z0-9_-]*|"[^"]*"|'[^']*')"""
USES = re.compile(
    r"""^(?P<indent>[ \t]*)(?:-\s+)?(?P<key>uses|"uses"|'uses')\s*:\s*(?P<value>.*?)\s*$"""
)
BLOCK_SCALAR = re.compile(
    rf"^(?P<indent>[ \t]*)(?:-\s+)?(?P<key>{KEY})\s*:\s*"
    r"(?P<style>[|>](?:[-+]?[1-9]?|[1-9][-+]?))\s*$"
)
FLOW_USES = re.compile(
    r"""(?P<prefix>[{,])\s*(?:uses|"uses"|'uses')\s*:\s*(?P<value>'(?:[^']|'')*'|"(?:[^"\\]|\\.)*"|[^,}\n]+)"""
)
RUN_LINE = re.compile(r"""^[ \t]*(?:-\s+)?(?:"run"|'run'|run)\s*:""")
SHA = re.compile(r"^[0-9a-fA-F]{40}$")
DIGEST = re.compile(r"@sha256:[0-9a-fA-F]{64}$")
OWN_TAG = re.compile(r"^v\d+(?:\.\d+){0,2}$")
OWN_ACTION = re.compile(
    r"^lanuzalorenzo/core/[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*$"
)


@dataclass(frozen=True)
class Reference:
    path: Path
    line: int
    value: str
    kind: str
    detail: str

    @property
    def ok(self) -> bool:
        return self.kind != "hallazgo"

    def as_row(self) -> str:
        return f"| `{self.path.as_posix()}` | {self.line} | `{self.value}` | {self.detail} |"


def strip_comment(line: str) -> str:
    """Quita un comentario YAML fuera de comillas."""
    quote = ""
    index = 0
    while index < len(line):
        char = line[index]
        if quote:
            if quote == '"' and char == "\\":
                index += 2
                continue
            if char == quote:
                if quote == "'" and index + 1 < len(line) and line[index + 1] == "'":
                    index += 2
                    continue
                quote = ""
        elif char in "'\"":
            quote = char
        elif char == "#" and (index == 0 or line[index - 1].isspace()):
            return line[:index]
        index += 1
    return line


def quoted_positions(line: str) -> list[bool]:
    """Marca los caracteres que están dentro de comillas simples o dobles."""
    mask = [False] * len(line)
    quote = ""
    index = 0
    while index < len(line):
        char = line[index]
        if quote:
            mask[index] = True
            if quote == '"' and char == "\\" and index + 1 < len(line):
                mask[index + 1] = True
                index += 2
                continue
            if char == quote:
                if quote == "'" and index + 1 < len(line) and line[index + 1] == "'":
                    mask[index + 1] = True
                    index += 2
                    continue
                quote = ""
        elif char in "'\"":
            quote = char
            mask[index] = True
        index += 1
    return mask


def parse_value(raw: str) -> str:
    """Quita las comillas de un valor de `uses:` ya sin comentario YAML."""
    raw = raw.strip()
    if raw.startswith(("'", '"')):
        end = raw.find(raw[0], 1)
        if end == -1:
            raise ValueError(f"comilla sin cerrar en {raw!r}")
        return raw[1:end]
    return raw


def classify(value: str) -> tuple[str, str]:
    if value.startswith(("./", "../")):
        if ".." in value.split("/"):
            return "hallazgo", "ruta local fuera del repositorio (`..`)"
        return "local", "ruta local"
    if value.startswith("docker://"):
        if DIGEST.search(value):
            return "sha", "imagen fijada por digest"
        return "hallazgo", "imagen sin digest completo (`docker://...@sha256:...`)"
    if "@" not in value:
        return "hallazgo", "referencia sin `@`"
    action, ref = value.rsplit("@", 1)
    if SHA.fullmatch(ref):
        return "sha", "SHA completo"
    if OWN_ACTION.fullmatch(action) and OWN_TAG.fullmatch(ref):
        return "propia", f"etiqueta de versión propia ({ref})"
    return "hallazgo", "referencia mutable; fijar a SHA completo de 40 hex"


def scan_text(path: Path, text: str) -> list[Reference]:
    references: list[Reference] = []
    block_indent: int | None = None
    for number, raw_line in enumerate(text.splitlines(), 1):
        indent = len(raw_line) - len(raw_line.lstrip(" \t"))
        if block_indent is not None:
            if raw_line.strip() and indent <= block_indent:
                block_indent = None
            else:
                continue
        line = strip_comment(raw_line)
        block = BLOCK_SCALAR.match(line)
        if block:
            block_indent = indent
            if block.group("key").strip("\"'") == "uses":
                references.append(
                    Reference(
                        path,
                        number,
                        line.strip(),
                        "hallazgo",
                        "`uses` en bloque escalar no soportado; usar una línea `uses: accion@SHA`",
                    )
                )
            continue
        match = USES.match(line)
        if match:
            raw_value = match.group("value").strip()
            if not raw_value:
                references.append(
                    Reference(
                        path,
                        number,
                        line.strip(),
                        "hallazgo",
                        "`uses` sin valor en línea o sintaxis no soportada; usar una línea `uses: accion@SHA`",
                    )
                )
            else:
                value = parse_value(raw_value)
                kind, detail = classify(value)
                references.append(Reference(path, number, value, kind, detail))
            continue
        if RUN_LINE.match(line):
            continue
        mask = quoted_positions(line)
        for flow in FLOW_USES.finditer(line):
            if mask[flow.start("prefix")]:
                continue
            value = parse_value(flow.group("value"))
            kind, detail = classify(value)
            references.append(Reference(path, number, value, kind, detail))
    return references


def scan_file(path: Path) -> list[Reference]:
    return scan_text(path, path.read_text(encoding="utf-8"))


def workflow_files(paths: list[str]) -> list[Path]:
    files: list[Path] = []
    for raw in paths:
        path = Path(raw)
        if path.is_dir():
            files.extend(sorted([*path.glob("*.yml"), *path.glob("*.yaml")]))
        elif path.is_file():
            files.append(path)
        else:
            raise OSError(f"no existe: {raw}")
    return files


def markdown(references: list[Reference]) -> str:
    counts = {kind: sum(1 for ref in references if ref.kind == kind) for kind in ("sha", "propia", "local", "hallazgo")}
    lines = [
        "## Auditoría de acciones fijadas",
        "",
        "| Archivo | Línea | Referencia | Resultado |",
        "|---|---:|---|---|",
        *(ref.as_row() for ref in references),
        "",
        (
            f"**Resumen:** {len(references)} referencias: {counts['sha']} por SHA, "
            f"{counts['propia']} propias por etiqueta, {counts['local']} locales y "
            f"{counts['hallazgo']} hallazgos."
        ),
        "",
    ]
    return "\n".join(lines)


def run_selftest() -> None:
    digest = "b" * 64
    cases = [
        ("actions/checkout@v7", "hallazgo"),
        ("actions/checkout@" + "a" * 40, "sha"),
        ("actions/checkout@" + "a" * 40 + "#foo", "hallazgo"),
        ("lanuzalorenzo/core/actions/scan@v1.11", "propia"),
        ("lanuzalorenzo/other/action@v1", "hallazgo"),
        ("./local/action", "local"),
        ("./../fuera", "hallazgo"),
        (f"docker://ghcr.io/example/app@sha256:{digest}", "sha"),
        ("docker://ghcr.io/example/app:latest", "hallazgo"),
    ]
    for value, expected in cases:
        kind, _detail = classify(value)
        if kind != expected:
            raise AssertionError(f"{value}: se esperaba {expected}, se obtuvo {kind}")

    fixture = "\n".join(
        [
            "jobs:",
            "  demo:",
            "    steps:",
            "      - uses: actions/checkout@v7",
            "      - uses: actions/checkout@" + "a" * 40,
            "      - uses: actions/checkout@" + "a" * 40 + "#foo",
            "      - uses: lanuzalorenzo/core/actions/scan@v1.11",
            "      - uses: lanuzalorenzo/other/action@v1",
            "      - uses: ./local/action",
            "      - uses: ./../fuera",
            "      - { name: flujo, uses: actions/setup-dotnet@v6 }",
            '      - "uses": actions/checkout@v7',
            "      - uses:",
            "          actions/checkout@v7",
            "      - uses: >-",
            "          actions/checkout@v7",
            "      - run: |",
            "          uses: actions/checkout@v7",
            "      - run: |2",
            "          uses: actions/checkout@v7",
            "      - run: echo '{\"uses\": \"actions/checkout@v7\"}'",
            "",
        ]
    )
    references = scan_text(Path("autoprueba.yml"), fixture)
    expected_kinds = [
        "hallazgo",
        "sha",
        "hallazgo",
        "propia",
        "hallazgo",
        "local",
        "hallazgo",
        "hallazgo",
        "hallazgo",
        "hallazgo",
        "hallazgo",
    ]
    observed_kinds = [ref.kind for ref in references]
    if observed_kinds != expected_kinds:
        raise AssertionError(
            f"fixture YAML: se esperaba {expected_kinds}, se obtuvo {observed_kinds}"
        )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("paths", nargs="*", default=[".github/workflows"], help="Workflow, carpeta o lista")
    parser.add_argument("--report", metavar="ARCHIVO", help="Añade un informe Markdown al archivo")
    args = parser.parse_args()
    try:
        run_selftest()
    except AssertionError as error:
        print(f"error: autoprueba falló: {error}", file=sys.stderr)
        return 2
    print("Autopruebas: OK")
    try:
        files = workflow_files(args.paths or [".github/workflows"])
        if not files:
            raise OSError("no hay workflows en las rutas indicadas")
        references: list[Reference] = []
        for path in files:
            references.extend(scan_file(path))
    except (OSError, UnicodeError, ValueError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 2

    for ref in references:
        label = "OK" if ref.ok else "ERROR"
        print(f"{label} {ref.path}:{ref.line} {ref.value} ({ref.detail})")

    findings = [ref for ref in references if not ref.ok]
    print(
        f"Resumen: {len(references)} referencias, "
        f"{sum(1 for ref in references if ref.kind == 'sha')} por SHA, "
        f"{sum(1 for ref in references if ref.kind == 'propia')} propias por etiqueta, "
        f"{sum(1 for ref in references if ref.kind == 'local')} locales, "
        f"{len(findings)} hallazgos"
    )
    if args.report:
        try:
            with open(args.report, "a", encoding="utf-8") as report:
                report.write(markdown(references))
        except OSError as error:
            print(f"error: no se pudo escribir {args.report}: {error}", file=sys.stderr)
            return 2
    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(main())
