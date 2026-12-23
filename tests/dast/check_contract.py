#!/usr/bin/env python3
"""Comprueba que el contrato OpenAPI y las reglas de ZAP cubren lo exigido.

Se ejecuta antes del escaneo para que un endpoint olvidado o una regla de ZAP
demasiado amplia hagan fallar el lote en vez de pasar desapercibidos.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]

REQUIRED_OPERATIONS = {
    ("/health", "get"),
    ("/api/products", "get"),
    ("/api/products", "post"),
    ("/api/products/{id}", "get"),
    ("/api/orders", "get"),
    ("/api/orders", "post"),
    ("/api/orders/{id}", "get"),
    ("/api/pedidos/{id}/eventos", "get"),
    ("/mcp", "post"),
}

PROTECTED_PATHS = {
    "/api/products",
    "/api/products/{id}",
    "/api/orders",
    "/api/orders/{id}",
    "/api/pedidos/{id}/eventos",
    "/mcp",
}


def main() -> int:
    failures: list[str] = []

    spec = json.loads((HERE / "openapi.json").read_text(encoding="utf-8"))
    operations = {
        (path, method)
        for path, methods in spec.get("paths", {}).items()
        for method in methods
        if method in {"get", "post", "put", "patch", "delete"}
    }
    missing = sorted(REQUIRED_OPERATIONS - operations)
    if missing:
        failures.append(f"OpenAPI sin operaciones: {missing}")
    if spec.get("components", {}).get("securitySchemes", {}).get("bearerAuth", {}).get("scheme") != "bearer":
        failures.append("OpenAPI no declara bearerAuth")

    for path in sorted(PROTECTED_PATHS):
        for method, operation in spec.get("paths", {}).get(path, {}).items():
            if method not in {"get", "post"}:
                continue
            responses = operation.get("responses", {})
            if "401" not in responses or "403" not in responses:
                failures.append(f"{method.upper()} {path} no documenta 401 y 403")
            if operation.get("security") == []:
                failures.append(f"{method.upper()} {path} está marcado como anónimo")

    health = spec["paths"]["/health"]["get"]
    if health.get("security") != []:
        failures.append("/health debe declararse anónimo")

    active_rules: list[tuple[str, str, str]] = []
    for number, raw in enumerate((HERE / "zap-rules.conf").read_text(encoding="utf-8").splitlines(), 1):
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue
        parts = raw.split("\t", 2)
        if len(parts) < 2:
            failures.append(f"zap-rules.conf:{number}: faltan columnas separadas por tabulador")
            continue
        active_rules.append((parts[0], parts[1], parts[2] if len(parts) > 2 else ""))

    if active_rules != [("100001", "INFO", active_rules[0][2] if active_rules else "")]:
        failures.append(f"zap-rules.conf debe contener solo 100001 INFO; contiene {active_rules}")
    if active_rules and not active_rules[0][2].strip():
        failures.append("zap-rules.conf:100001 debe explicar el motivo")
    if any(level in {"IGNORE", "WARN", "FAIL"} for _, level, _ in active_rules):
        failures.append("zap-rules.conf no debe silenciar ni rebajar el resto de reglas")

    workflow = ROOT / ".github" / "workflows" / "dast.yml"
    runner = ROOT / "scripts" / "run-dast-authenticated.sh"
    if not workflow.exists():
        failures.append("falta .github/workflows/dast.yml")
    elif "scripts/run-dast-authenticated.sh" not in workflow.read_text(encoding="utf-8"):
        failures.append("dast.yml no ejecuta scripts/run-dast-authenticated.sh")
    if not runner.exists():
        failures.append("falta scripts/run-dast-authenticated.sh")
    else:
        text = runner.read_text(encoding="utf-8")
        if "zap-api-scan.py" not in text:
            failures.append("el runner no ejecuta zap-api-scan.py")
        if not re.search(r"ghcr\.io/zaproxy/zaproxy@sha256:[0-9a-f]{64}", text):
            failures.append("el runner no fija la imagen de ZAP por digest")
        if re.search(r"ghcr\.io/zaproxy/zaproxy:stable", text):
            failures.append("el runner no debe usar la etiqueta mutable stable")

    if failures:
        for failure in failures:
            print(f"FAIL: {failure}")
        print(f"Resumen: 0 FAIL permitidos; {len(failures)} hallazgos")
        return 1

    print("OK: OpenAPI contiene las 9 operaciones exigidas y declara 401/403 en los endpoints protegidos")
    print("OK: zap-rules.conf solo clasifica 100001 como INFO con motivo; no ignora ninguna regla")
    print("OK: dast.yml ejecuta el runner, que invoca zap-api-scan.py con la imagen fijada por digest")
    print("Resumen: contrato DAST válido")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
