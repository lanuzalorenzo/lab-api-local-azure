#!/usr/bin/env python3
"""Verifica que ZAP solicitó cada operación del contrato durante el escaneo.

Se alimenta del log de peticiones HTTP de la API filtrado por el runner. Una
operación ausente o sin respuesta 2xx en métodos no SSE hace fallar el lote:
el informe de ZAP no lista las URLs que no generan alertas y no basta para
demostrar cobertura.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path
from urllib.parse import urlsplit

REQUIRED = {
    ("GET", "/health", True),
    ("GET", "/api/products", False),
    ("POST", "/api/products", False),
    ("GET", "/api/products/1", False),
    ("GET", "/api/orders", False),
    ("POST", "/api/orders", False),
    ("GET", "/api/orders/1", False),
    ("GET", "/api/pedidos/1/eventos", True),
    ("POST", "/mcp", False),
}

STARTING = re.compile(r"^Request starting HTTP/\S+ (\S+) (\S+)")
FINISHED = re.compile(r"^Request finished HTTP/\S+ (\S+) (\S+) - (\d{3})")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--requests", required=True)
    args = parser.parse_args()

    started: set[tuple[str, str]] = set()
    completed: dict[tuple[str, str], list[int]] = {}
    for line in Path(args.requests).read_text(encoding="utf-8").splitlines():
        line = line.strip()
        start_match = STARTING.match(line)
        if start_match:
            method, url = start_match.groups()
            started.add((method.upper(), urlsplit(url).path))
            continue
        finish_match = FINISHED.match(line)
        if finish_match:
            method, url, status = finish_match.groups()
            completed.setdefault((method.upper(), urlsplit(url).path), []).append(int(status))

    failures: list[str] = []
    for method, path, allow_stream in REQUIRED:
        if (method, path) not in started:
            failures.append(f"ZAP no solicitó {method} {path}")
            continue
        statuses = completed.get((method, path), [])
        if allow_stream:
            if not statuses or any(not 200 <= status < 300 for status in statuses):
                failures.append(f"{method} {path} sin respuesta 2xx completada: {statuses}")
                continue
        elif not any(200 <= status < 300 for status in statuses):
            failures.append(f"{method} {path} sin respuesta 2xx: {statuses}")
            continue
        print(f"OK {method} {path}: {statuses}")

    if failures:
        for failure in failures:
            print(f"FAIL: {failure}")
        print(f"Resumen: {len(failures)} operaciones sin cobertura 2xx")
        return 1
    print(f"OK: ZAP cubrió las {len(REQUIRED)} operaciones exigidas con respuesta 2xx")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
