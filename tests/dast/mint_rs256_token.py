#!/usr/bin/env python3
"""Genera un JWT RS256 efímero para el escaneo DAST local en entorno Testing.

La clave privada se crea en el directorio temporal de la ejecución y nunca se
guarda en el repositorio. El token solo lleva datos sintéticos y claims que la
API valida con el pipeline real de JwtBearer.
"""

from __future__ import annotations

import argparse
import base64
import json
import subprocess
import sys
import time


def b64url(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--key", required=True, help="Clave privada RSA en PEM")
    parser.add_argument("--issuer", required=True)
    parser.add_argument("--audience", required=True)
    parser.add_argument("--subject", default="dast-user")
    parser.add_argument("--scope", action="append", default=[])
    parser.add_argument("--role", action="append", default=[])
    parser.add_argument("--lifetime-seconds", type=int, default=600)
    args = parser.parse_args()

    now = int(time.time())
    claims: dict[str, object] = {
        "sub": args.subject,
        "iss": args.issuer,
        "aud": args.audience,
        "iat": now,
        "nbf": now - 30,
        "exp": now + args.lifetime_seconds,
    }
    scopes = [scope for value in args.scope for scope in value.split()]
    if scopes:
        claims["scp"] = " ".join(scopes)
    if args.role:
        claims["roles"] = args.role

    header = {"alg": "RS256", "typ": "JWT"}
    segments = [
        b64url(json.dumps(header, separators=(",", ":")).encode("utf-8")),
        b64url(json.dumps(claims, separators=(",", ":")).encode("utf-8")),
    ]
    signing_input = ".".join(segments).encode("ascii")
    signed = subprocess.run(
        ["openssl", "dgst", "-sha256", "-sign", args.key],
        input=signing_input,
        check=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    ).stdout
    sys.stdout.write(".".join(segments) + "." + b64url(signed) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
