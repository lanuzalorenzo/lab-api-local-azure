#!/usr/bin/env python3
"""Pruebas unitarias de los scripts locales de tests/dast con entradas sintéticas."""

from __future__ import annotations

import base64
import contextlib
import io
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE))
import check_auth_matrix  # noqa: E402
import check_contract  # noqa: E402
import check_zap_coverage  # noqa: E402
import mint_rs256_token  # noqa: E402


def request_log(entries: list[tuple[str, str, list[int]]]) -> str:
    lines: list[str] = []
    for method, url, statuses in entries:
        lines.append(f"Request starting HTTP/1.1 {method} {url}")
        for status in statuses:
            lines.append(f"Request finished HTTP/1.1 {method} {url} - {status}")
    return "\n".join(lines) + "\n"


def full_requests() -> list[tuple[str, str, list[int]]]:
    base = "http://localhost:5080"
    return [
        ("GET", f"{base}/health", [200]),
        ("GET", f"{base}/api/products", [200]),
        ("POST", f"{base}/api/products", [201]),
        ("GET", f"{base}/api/products/1", [200]),
        ("GET", f"{base}/api/orders", [200]),
        ("POST", f"{base}/api/orders", [201]),
        ("GET", f"{base}/api/orders/1", [200]),
        ("GET", f"{base}/api/pedidos/1/eventos", [200, 200]),
        ("POST", f"{base}/mcp", [200]),
    ]


def write_fixture_root(tmp: Path) -> tuple[Path, Path]:
    dast = tmp / "tests" / "dast"
    dast.mkdir(parents=True)
    for name in ("openapi.json", "zap-rules.conf"):
        shutil.copy(HERE / name, dast / name)
    workflow = tmp / ".github" / "workflows" / "dast.yml"
    workflow.parent.mkdir(parents=True)
    shutil.copy(ROOT / ".github" / "workflows" / "dast.yml", workflow)
    runner = tmp / "scripts" / "run-dast-authenticated.sh"
    runner.parent.mkdir(parents=True)
    shutil.copy(ROOT / "scripts" / "run-dast-authenticated.sh", runner)
    return dast, tmp


class CheckContractTests(unittest.TestCase):
    def run_contract(self, dast: Path, root: Path) -> tuple[int, str]:
        output = io.StringIO()
        with mock.patch.object(check_contract, "HERE", dast), mock.patch.object(check_contract, "ROOT", root):
            with contextlib.redirect_stdout(output):
                code = check_contract.main()
        return code, output.getvalue()

    def test_accepts_repository_contract(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()):
            code = check_contract.main()
        self.assertEqual(code, 0)

    def test_rejects_missing_operation_and_anonymous_protected_endpoint(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dast, root = write_fixture_root(Path(tmp))
            spec_path = dast / "openapi.json"
            spec = json.loads(spec_path.read_text(encoding="utf-8"))
            del spec["paths"]["/mcp"]
            spec["paths"]["/api/orders"]["get"]["security"] = []
            spec_path.write_text(json.dumps(spec), encoding="utf-8")
            code, output = self.run_contract(dast, root)
        self.assertEqual(code, 1)
        self.assertIn("OpenAPI sin operaciones", output)
        self.assertIn("/mcp", output)
        self.assertIn("GET /api/orders está marcado como anónimo", output)

    def test_rejects_protected_endpoint_without_401_and_403(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dast, root = write_fixture_root(Path(tmp))
            spec_path = dast / "openapi.json"
            spec = json.loads(spec_path.read_text(encoding="utf-8"))
            del spec["paths"]["/api/products"]["post"]["responses"]["403"]
            spec_path.write_text(json.dumps(spec), encoding="utf-8")
            code, output = self.run_contract(dast, root)
        self.assertEqual(code, 1)
        self.assertIn("POST /api/products no documenta 401 y 403", output)

    def test_rejects_rule_downgrade_or_disable(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dast, root = write_fixture_root(Path(tmp))
            (dast / "zap-rules.conf").write_text("100001\tIGNORE\tmotivo\n", encoding="utf-8")
            code, output = self.run_contract(dast, root)
        self.assertEqual(code, 1)
        self.assertIn("zap-rules.conf debe contener solo 100001 INFO", output)

    def test_rejects_mutable_zap_image_and_missing_workflow(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dast, root = write_fixture_root(Path(tmp))
            runner = root / "scripts" / "run-dast-authenticated.sh"
            runner.write_text(
                '#!/usr/bin/env bash\nzap-api-scan.py -S ghcr.io/zaproxy/zaproxy:stable\n',
                encoding="utf-8",
            )
            (root / ".github" / "workflows" / "dast.yml").unlink()
            code, output = self.run_contract(dast, root)
        self.assertEqual(code, 1)
        self.assertIn("falta .github/workflows/dast.yml", output)
        self.assertIn("el runner no fija la imagen de ZAP por digest", output)
        self.assertIn("el runner no debe usar la etiqueta mutable stable", output)


class CheckZapCoverageTests(unittest.TestCase):
    def run_coverage(self, log_text: str) -> tuple[int, str]:
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "requests.log"
            log.write_text(log_text, encoding="utf-8")
            output = io.StringIO()
            with mock.patch.object(sys, "argv", ["check_zap_coverage.py", "--requests", str(log)]):
                with contextlib.redirect_stdout(output):
                    code = check_zap_coverage.main()
        return code, output.getvalue()

    def test_accepts_all_required_operations_including_streaming(self) -> None:
        code, output = self.run_coverage(request_log(full_requests()))
        self.assertEqual(code, 0, output)
        self.assertIn("OK: ZAP cubrió las 9 operaciones exigidas", output)

    def test_ignores_query_string_when_matching_path(self) -> None:
        entries = full_requests()
        entries[1] = ("GET", "http://localhost:5080/api/products?limit=5", [200])
        code, output = self.run_coverage(request_log(entries))
        self.assertEqual(code, 0, output)

    def test_fails_when_operation_is_missing(self) -> None:
        entries = [entry for entry in full_requests() if entry[0:2] != ("POST", "http://localhost:5080/mcp")]
        code, output = self.run_coverage(request_log(entries))
        self.assertEqual(code, 1)
        self.assertIn("FAIL: ZAP no solicitó POST /mcp", output)

    def test_fails_when_operation_has_no_2xx(self) -> None:
        entries = full_requests()
        entries[1] = ("GET", "http://localhost:5080/api/products", [500])
        code, output = self.run_coverage(request_log(entries))
        self.assertEqual(code, 1)
        self.assertIn("FAIL: GET /api/products sin respuesta 2xx: [500]", output)

    def test_fails_when_streaming_operation_has_non_2xx(self) -> None:
        entries = full_requests()
        entries[7] = ("GET", "http://localhost:5080/api/pedidos/1/eventos", [200, 500])
        code, output = self.run_coverage(request_log(entries))
        self.assertEqual(code, 1)
        self.assertIn("GET /api/pedidos/1/eventos sin respuesta 2xx completada", output)


class MintRs256TokenTests(unittest.TestCase):
    def test_b64url_has_no_padding(self) -> None:
        self.assertEqual(mint_rs256_token.b64url(b"hi"), "aGk")
        self.assertEqual(mint_rs256_token.b64url(b"a"), "YQ")

    @unittest.skipUnless(shutil.which("openssl"), "requiere openssl")
    def test_generates_signed_token_with_claims(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            key = Path(tmp) / "key.pem"
            subprocess.run(
                ["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", str(key)],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            argv = [
                "mint_rs256_token.py",
                "--key",
                str(key),
                "--issuer",
                "https://issuer.test",
                "--audience",
                "ecommerce-api",
                "--subject",
                "dast-user",
                "--scope",
                "orders.read orders.write",
                "--scope",
                "products.read",
                "--role",
                "catalog.write",
            ]
            output = io.StringIO()
            with mock.patch.object(sys, "argv", argv), contextlib.redirect_stdout(output):
                code = mint_rs256_token.main()
        self.assertEqual(code, 0)
        token = output.getvalue().strip()
        segments = token.split(".")
        self.assertEqual(len(segments), 3)
        header = json.loads(base64.urlsafe_b64decode(segments[0] + "=="))
        claims = json.loads(base64.urlsafe_b64decode(segments[1] + "=="))
        self.assertEqual(header, {"alg": "RS256", "typ": "JWT"})
        self.assertEqual(claims["sub"], "dast-user")
        self.assertEqual(claims["iss"], "https://issuer.test")
        self.assertEqual(claims["aud"], "ecommerce-api")
        self.assertEqual(claims["scp"], "orders.read orders.write products.read")
        self.assertEqual(claims["roles"], ["catalog.write"])
        self.assertGreater(claims["exp"], claims["iat"])


class CheckAuthMatrixTests(unittest.TestCase):
    def test_check_records_pass_and_fail_results(self) -> None:
        results: list[check_auth_matrix.Result] = []
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            check_auth_matrix.check(results, "401 GET /health sin token", 401, 401)
            check_auth_matrix.check(results, "403 sin permiso", 403, 200)
        self.assertTrue(results[0].passed)
        self.assertFalse(results[1].passed)
        self.assertIn("PASS 401 GET /health sin token", output.getvalue())

    def test_fails_fast_without_required_tokens(self) -> None:
        env = {
            key: value
            for key, value in __import__("os").environ.items()
            if not key.startswith("DAST_TOKEN_")
        }
        stderr = io.StringIO()
        with mock.patch.object(sys, "argv", ["check_auth_matrix.py"]), mock.patch.dict(
            "os.environ", env, clear=True
        ), contextlib.redirect_stderr(stderr):
            code = check_auth_matrix.main()
        self.assertEqual(code, 2)
        self.assertIn("faltan variables DAST_TOKEN_ALL", stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
