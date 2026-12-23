#!/usr/bin/env bash
# Ejecuta el DAST autenticado local contra EcommerceApi en entorno Testing.
#
# Genera una clave RSA efímera, tokens RS256 sintéticos, arranca la API con el
# pipeline real de JwtBearer, valida 401/403/2xx de todos los endpoints y lanza
# ZAP API scan con los informes y la cobertura de peticiones en el directorio de
# salida. No imprime ni guarda tokens en los artefactos.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DAST_DIR="$REPO_ROOT/tests/dast"
API_DLL="$REPO_ROOT/EcommerceApi/bin/Release/net10.0/EcommerceApi.dll"
DAST_PORT="${DAST_PORT:-5080}"
BASE_URL="http://localhost:${DAST_PORT}"
DAST_OUTPUT_DIR="${DAST_OUTPUT_DIR:-$REPO_ROOT/dast-artifacts}"
ZAP_IMAGE="ghcr.io/zaproxy/zaproxy@sha256:9624669db72f54d86c4b46a7064518bd9bf79d8c61a4c31befa9923489f328af"

if [[ ! -f "$API_DLL" ]]; then
  echo "Falta $API_DLL; ejecuta antes dotnet build EcommerceApi.sln -c Release" >&2
  exit 1
fi

for tool in docker openssl python3 curl; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "Herramienta requerida no encontrada: $tool" >&2
    exit 1
  fi
done

mkdir -p "$DAST_OUTPUT_DIR"
OUT_DIR="$(cd "$DAST_OUTPUT_DIR" && pwd)"
WORK_DIR="$(mktemp -d)"
API_PID=""

cleanup() {
  if [[ -n "$API_PID" ]] && kill -0 "$API_PID" >/dev/null 2>&1; then
    kill "$API_PID" >/dev/null 2>&1 || true
    wait "$API_PID" 2>/dev/null || true
  fi
  rm -rf "$WORK_DIR"
}
trap cleanup EXIT
trap 'cleanup; exit 130' INT
trap 'cleanup; exit 143' TERM

verificar_artefactos() {
  local fuga=0
  for token in "$TOKEN_ALL" "$TOKEN_CATALOG_READ" "$TOKEN_ORDERS_READ"; do
    if grep -R -F -q -- "$token" "$OUT_DIR"; then
      echo "Fallo de seguridad: un token efímero apareció en los artefactos" >&2
      fuga=1
    fi
  done
  if grep -R -F -q -- "BEGIN PRIVATE KEY" "$OUT_DIR"; then
    echo "Fallo de seguridad: la clave privada apareció en los artefactos" >&2
    fuga=1
  fi
  if [[ "$fuga" -ne 0 ]]; then
    grep -R -F -l -Z \
      -e "$TOKEN_ALL" \
      -e "$TOKEN_CATALOG_READ" \
      -e "$TOKEN_ORDERS_READ" \
      -e "BEGIN PRIVATE KEY" \
      -- "$OUT_DIR" 2>/dev/null | xargs -0 -r rm -f -- || true
    echo "Artefactos con posibles fugas eliminados" >&2
    return 1
  fi
}

python3 "$DAST_DIR/check_contract.py" | tee "$OUT_DIR/contract-check.log"

openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
  -out "$WORK_DIR/private.pem" 2>/dev/null
openssl pkey -in "$WORK_DIR/private.pem" -pubout \
  -out "$WORK_DIR/public.pem" 2>/dev/null

ISSUER="https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0"
AUDIENCE="api://11111111-1111-1111-1111-111111111111"
mint() {
  python3 "$DAST_DIR/mint_rs256_token.py" \
    --key "$WORK_DIR/private.pem" \
    --issuer "$ISSUER" \
    --audience "$AUDIENCE" \
    --subject dast-user \
    --scope "$1"
}
TOKEN_ALL="$(mint 'catalog.read catalog.write orders.read orders.write mcp.read')"
TOKEN_CATALOG_READ="$(mint 'catalog.read')"
TOKEN_ORDERS_READ="$(mint 'orders.read')"

env \
  ASPNETCORE_ENVIRONMENT=Testing \
  "ASPNETCORE_URLS=http://127.0.0.1:${DAST_PORT}" \
  AzureAd__TenantId=00000000-0000-0000-0000-000000000000 \
  AzureAd__ClientId=11111111-1111-1111-1111-111111111111 \
  "AzureAd__Audience=${AUDIENCE}" \
  "AzureAd__Authority=${ISSUER}" \
  "Storage__ConnectionString=Data Source=${WORK_DIR}/dast.db;Pooling=False" \
  Publisher__Mode=Log \
  OrderEvents__HeartbeatInterval=00:00:02 \
  "TestingJwt__PublicKeyPem=$(cat "$WORK_DIR/public.pem")" \
  dotnet "$API_DLL" >"$WORK_DIR/api.log" 2>&1 &
API_PID=$!

ready=0
for _ in $(seq 1 30); do
  if curl -fsS --max-time 2 "${BASE_URL}/health" >/dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 1
done
if [[ "$ready" -ne 1 ]]; then
  echo "La API no respondió en ${BASE_URL}/health" >&2
  tail -n 30 "$WORK_DIR/api.log" >&2 || true
  exit 1
fi

DAST_TOKEN_ALL="$TOKEN_ALL" \
DAST_TOKEN_CATALOG_READ="$TOKEN_CATALOG_READ" \
DAST_TOKEN_ORDERS_READ="$TOKEN_ORDERS_READ" \
python3 "$DAST_DIR/check_auth_matrix.py" --base-url "$BASE_URL" \
  | tee "$OUT_DIR/auth-matrix.log"

ZAP_WORK="$WORK_DIR/zapwrk"
mkdir -p "$ZAP_WORK"
chmod 0777 "$ZAP_WORK"
cp "$DAST_DIR/openapi.json" "$DAST_DIR/zap-rules.conf" "$ZAP_WORK/"
python3 - "$ZAP_WORK/openapi.json" "$DAST_PORT" <<'PY'
import json
import sys
from pathlib import Path

path = Path(sys.argv[1])
port = sys.argv[2]
spec = json.loads(path.read_text(encoding="utf-8"))
spec.setdefault("servers", [{}])[0]["url"] = f"http://localhost:{port}"
path.write_text(json.dumps(spec, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
PY
chmod 0644 "$ZAP_WORK/openapi.json" "$ZAP_WORK/zap-rules.conf"

API_LOG_LINES="$(wc -l < "$WORK_DIR/api.log")"
ZAP_OPTIONS_FILE="$ZAP_WORK/zap-options.properties"
cat > "$ZAP_OPTIONS_FILE" <<EOF
replacer.full_list(0).description=Bearer
replacer.full_list(0).enabled=true
replacer.full_list(0).matchtype=REQ_HEADER
replacer.full_list(0).matchstr=Authorization
replacer.full_list(0).regex=false
replacer.full_list(0).replacement=Bearer ${TOKEN_ALL}
EOF
chmod 0644 "$ZAP_OPTIONS_FILE"
ZAP_OPTS="-configfile /zap/wrk/zap-options.properties"

set +e
docker run --rm --network host \
  -v "${ZAP_WORK}:/zap/wrk:rw" \
  "$ZAP_IMAGE" \
  zap-api-scan.py \
  -t /zap/wrk/openapi.json \
  -f openapi \
  -c /zap/wrk/zap-rules.conf \
  -S \
  -T 5 \
  -r zap-report.html -J zap-report.json -w zap-report.md \
  -z "$ZAP_OPTS" >"$OUT_DIR/zap-scan.log" 2>&1
ZAP_STATUS=$?
set -e

for artifact in zap-report.html zap-report.json zap-report.md; do
  if [[ -f "$ZAP_WORK/$artifact" ]]; then
    cp "$ZAP_WORK/$artifact" "$OUT_DIR/$artifact"
  fi
done

tail -n +"$((API_LOG_LINES + 1))" "$WORK_DIR/api.log" \
  | grep -E 'Request (starting|finished)' \
  | sed 's/^[[:space:]]*//' > "$OUT_DIR/zap-requests.log" || true

{
  echo "Fecha UTC: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  OS_NAME="$(. /etc/os-release 2>/dev/null && printf '%s' "${PRETTY_NAME:-desconocido}" || printf 'desconocido')"
  echo "Sistema: ${OS_NAME}"
  echo "Docker: $(docker --version)"
  echo ".NET SDK: $(dotnet --version)"
  echo "Python: $(python3 --version)"
  echo "OpenSSL: $(openssl version)"
  echo "ZAP: ${ZAP_IMAGE}"
} > "$OUT_DIR/entorno.txt"

verificar_artefactos

if [[ "$ZAP_STATUS" -ne 0 ]]; then
  echo "ZAP falló con código ${ZAP_STATUS} (1 FAIL, 2 WARN, 3 error)" >&2
  tail -n 25 "$OUT_DIR/zap-scan.log" >&2 || true
  exit "$ZAP_STATUS"
fi

python3 "$DAST_DIR/check_zap_coverage.py" --requests "$OUT_DIR/zap-requests.log" \
  | tee "$OUT_DIR/zap-coverage.log"

echo "DAST autenticado correcto; artefactos en ${OUT_DIR}"
tail -n 3 "$OUT_DIR/zap-scan.log"
