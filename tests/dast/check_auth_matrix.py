#!/usr/bin/env python3
"""Comprueba 401 sin token, 403 sin permiso y respuestas positivas por endpoint.

Usa solo la biblioteca estándar y tokens efímeros recibidos por variables de
entorno. No imprime tokens, cabeceras de autorización ni cuerpos con datos
sensibles: registra método, ruta, estado esperado y estado observado.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from dataclasses import dataclass

PRODUCT_BODY = {"name": "Dast Seed", "price": 19.99, "stock": 3}
ORDER_BODY = {"productIds": [1]}
MCP_BODY = {"jsonrpc": "2.0", "id": 1, "method": "tools/list", "params": {}}
MCP_ACCEPT = "application/json, text/event-stream"


@dataclass
class Result:
    name: str
    expected: str
    observed: str
    passed: bool


def request(
    base_url: str,
    method: str,
    path: str,
    token: str | None = None,
    body: dict | None = None,
    headers: dict[str, str] | None = None,
    read_stream: str | None = None,
) -> tuple[int, dict[str, str], str]:
    data = json.dumps(body).encode("utf-8") if body is not None else None
    req_headers = {"Accept": "*/*"}
    if data is not None:
        req_headers["Content-Type"] = "application/json"
    if headers:
        req_headers.update(headers)
    if token is not None:
        req_headers["Authorization"] = f"Bearer {token}"
    request_obj = urllib.request.Request(
        base_url + path,
        data=data,
        headers=req_headers,
        method=method,
    )
    try:
        response = urllib.request.urlopen(request_obj, timeout=10)
    except urllib.error.HTTPError as error:
        response = error
        status = error.code
        response_headers = {k.lower(): v for k, v in error.headers.items()}
        payload = error.read().decode("utf-8", errors="replace")
        return status, response_headers, payload

    with response:
        status = response.status
        response_headers = {k.lower(): v for k, v in response.headers.items()}
        if read_stream:
            chunks: list[str] = []
            collected = ""
            deadline_lines = 40
            for _ in range(deadline_lines):
                line = response.readline()
                if not line:
                    break
                text = line.decode("utf-8", errors="replace")
                chunks.append(text)
                collected += text
                if read_stream in collected:
                    break
            payload = "".join(chunks)
        else:
            payload = response.read().decode("utf-8", errors="replace")
        return status, response_headers, payload


def check(results: list[Result], name: str, expected: int, status: int, extra_ok: bool = True, detail: str = "") -> None:
    passed = status == expected and extra_ok
    observed = str(status) + (f" ({detail})" if detail else "")
    results.append(Result(name, str(expected), observed, passed))
    print(f"{'PASS' if passed else 'FAIL'} {name}: esperado {expected}, observado {observed}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", default="http://localhost:5080")
    args = parser.parse_args()

    token_all = os.environ.get("DAST_TOKEN_ALL", "")
    token_catalog = os.environ.get("DAST_TOKEN_CATALOG_READ", "")
    token_orders = os.environ.get("DAST_TOKEN_ORDERS_READ", "")
    if not all([token_all, token_catalog, token_orders]):
        print("FAIL: faltan variables DAST_TOKEN_ALL, DAST_TOKEN_CATALOG_READ o DAST_TOKEN_ORDERS_READ", file=sys.stderr)
        return 2

    base = args.base_url.rstrip("/")
    results: list[Result] = []

    # Matriz negativa: 401 sin token y 403 con un token válido sin el permiso exacto.
    protected = [
        ("GET", "/api/products", token_orders, None, None),
        ("POST", "/api/products", token_catalog, PRODUCT_BODY, None),
        ("GET", "/api/products/1", token_orders, None, None),
        ("GET", "/api/orders", token_catalog, None, None),
        ("POST", "/api/orders", token_catalog, ORDER_BODY, None),
        ("GET", "/api/orders/1", token_catalog, None, None),
        ("GET", "/api/pedidos/1/eventos", token_catalog, None, None),
        ("POST", "/mcp", token_catalog, MCP_BODY, {"Accept": MCP_ACCEPT}),
    ]
    for method, path, forbidden_token, body, headers in protected:
        status, _, _ = request(base, method, path, body=body, headers=headers)
        check(results, f"401 {method} {path} sin token", 401, status)
        status, _, _ = request(base, method, path, token=forbidden_token, body=body, headers=headers)
        check(results, f"403 {method} {path} sin permiso requerido", 403, status)

    # Matriz positiva: cada operación responde con el permiso exacto (o es anónima).
    status, _, _ = request(base, "GET", "/health")
    check(results, "200 GET /health anónimo", 200, status)

    status, _, _ = request(base, "GET", "/api/products", token=token_all)
    check(results, "200 GET /api/products con catalog.read", 200, status)

    status, _, _ = request(base, "POST", "/api/products", token=token_all, body=PRODUCT_BODY)
    check(results, "201 POST /api/products con catalog.write", 201, status)

    status, _, _ = request(base, "GET", "/api/products/1", token=token_all)
    check(results, "200 GET /api/products/1 con catalog.read", 200, status)

    status, _, _ = request(base, "GET", "/api/orders", token=token_all)
    check(results, "200 GET /api/orders con orders.read", 200, status)

    status, _, body = request(base, "POST", "/api/orders", token=token_all, body=ORDER_BODY)
    order_id = None
    try:
        order_id = json.loads(body).get("id")
    except json.JSONDecodeError:
        order_id = None
    check(
        results,
        "201 POST /api/orders con orders.write",
        201,
        status,
        extra_ok=order_id == 1,
        detail=f"order_id={order_id}",
    )
    stream_order_id = order_id or 1

    status, _, _ = request(base, "GET", f"/api/orders/{stream_order_id}", token=token_all)
    check(results, f"200 GET /api/orders/{stream_order_id} con orders.read", 200, status)

    status, headers, body = request(
        base,
        "GET",
        f"/api/pedidos/{stream_order_id}/eventos",
        token=token_all,
        read_stream="event: pedido",
    )
    content_type = headers.get("content-type", "")
    check(
        results,
        f"200 GET /api/pedidos/{stream_order_id}/eventos con orders.read",
        200,
        status,
        extra_ok=content_type.startswith("text/event-stream") and "event: pedido" in body,
        detail=f"content-type={content_type.split(';')[0]}",
    )

    status, headers, body = request(
        base,
        "POST",
        "/mcp",
        token=token_all,
        body=MCP_BODY,
        headers={"Accept": MCP_ACCEPT},
        read_stream="listar_productos",
    )
    content_type = headers.get("content-type", "")
    check(
        results,
        "200 POST /mcp con mcp.read",
        200,
        status,
        extra_ok=content_type.split(";")[0] in {"text/event-stream", "application/json"} and "listar_productos" in body,
        detail=f"content-type={content_type.split(';')[0]}",
    )

    passed = sum(1 for result in results if result.passed)
    failed = len(results) - passed
    print(f"Resumen: {passed} PASS, {failed} FAIL, {len(results)} comprobaciones")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
