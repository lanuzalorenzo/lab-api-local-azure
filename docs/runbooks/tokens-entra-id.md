# Runbook: tokens reales de Entra ID para el módulo 11

> **Estado:** Runbook preparado (validación estática; sin tenant ni credenciales ejecutadas). Los comandos de `az` y `curl` se han contrastado con la documentación de Microsoft Learn, pero no se ha ejecutado ningún flujo de Entra ID, no se ha creado ninguna aplicación y no se ha pedido ningún token real.
> **Ámbito:** registro de la API y de dos clientes de laboratorio en Entra ID, permisos y consentimiento, obtención de tokens con `client_credentials`, validación contra la API local o desplegada, prueba de BOLA con dos identidades y limpieza. No incluye desplegar la API ni API Management; la matriz de scopes y roles por endpoint está aplicada en el código y probada en local, sin validar contra un tenant real.
> **Evidencia:** comprobaciones estáticas de §8, ejecutadas el 2026-12-14 y repetidas el 2026-12-23; sintaxis de la CLI contrastada con Microsoft Learn. No hay evidencia de token real ni de llamada a un tenant.
> **Relacionado con:** [`entra-id.md`](../entra-id.md), [`azure-ad-tests.md`](../azure-ad-tests.md), [`plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md), [`capacidades.md`](../capacidades.md), [`threat-model-appsec.md`](../threat-model-appsec.md), [`README.md`](../../README.md) (módulo 11) y [`apim.md`](apim.md) si la API se prueba a través de API Management.

Este runbook obtiene tokens reales de Entra ID para el módulo 11 (Hacking ético de APIs) y los usa contra la API local o desplegada. No despliega nada: prepara las aplicaciones, pide los tokens, comprueba los códigos esperados, intenta leer con una segunda identidad un pedido creado por la primera y deja instrucciones para borrarlo todo.

Hay una diferencia importante entre obtener un token y demostrar autorización. La API valida firma, emisor, audiencia, vigencia y allowlist `RS256`; rechaza `alg:none`, HS256 y cualquier otro algoritmo (probado en local con el pipeline real de `JwtBearer`). Cada endpoint de negocio y `/mcp` exige un permiso exacto en `scp` o en el claim `roles`: `catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`, sin implicación entre ellos ([`entra-id.md`](../entra-id.md) §2.2 y [`AGENTS.md`](../../AGENTS.md) §Línea base, fila `permisos` = `Parcial`). La matriz está probada en local con emisores y claves de prueba; la validación con un tenant real y la ejecución en CI de este lote siguen pendientes. Este runbook declara esa limitación en lugar de inventar resultados que el código no produce.

## 1. Qué se prepara

| Pieza | Qué se crea | Para qué |
|---|---|---|
| API `EcommerceApi` | Registro de aplicación, *Application ID URI* `api://<api-client-id>` (o uno legible como `api://ecommerce-api`), scopes y app roles `catalog.read`, `catalog.write`, `orders.read`, `orders.write` y `mcp.read`, y su *service principal* | Que Entra ID emita tokens con la audiencia y los permisos que la API espera |
| Cliente A | Aplicación confidencial de laboratorio con secreto o certificado, permisos sobre la API y consentimiento | Identidad que crea y lee su propio pedido |
| Cliente B | Segunda aplicación confidencial, con credenciales distintas y los mismos permisos de lectura | Identidad que intenta leer el pedido de A; debe recibir `404` |
| Consentimiento | Concesión de administrador para los permisos solicitados | Que el flujo `client_credentials` pueda emitir el token |

Entra ID Free basta para registrar aplicaciones, crear *service principals*, emitir tokens de `client_credentials` y validar el JWT. Los planes P1 y P2 añaden acceso condicional, PIM e Identity Protection; **no son necesarios para este runbook** y tienen coste. La tabla de [`plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md) mide 6,10 €/usuario/mes para P1 y 8,70 €/usuario/mes para P2; aquí no se usan.

No hace falta una suscripción de Azure para registrar aplicaciones en Entra ID. Si la prueba se hace a través de API Management, sí hace falta su infraestructura y su coste, que quedan en [`apim.md`](apim.md).

## 2. Requisitos previos

1. **Tenant de laboratorio**, separado del de producción. No uses cuentas, aplicaciones ni datos reales. El tenant debe permitir registrar aplicaciones y conceder consentimiento de administrador.
2. **Permisos en el directorio:** un rol que pueda crear aplicaciones y secretos, como *Application Administrator*, y una cuenta con permiso para conceder consentimiento de administrador (*Global Administrator*, que es el rol que la CLI documenta para `admin-consent`, o el rol equivalente que use tu organización). Sin ese segundo permiso, el token puede fallar por consentimiento pendiente.
3. **Herramientas locales:** `az` (Azure CLI), `curl`, `jq` y `python3`. Opcionalmente `openssl` para comprobar TLS si se usa un endpoint HTTPS.
4. **Almacén de secretos:** Key Vault, un gestor de secretos local o una variable de entorno de una shell aislada. No se guardan secretos en el repositorio, en `appsettings.json` ni en un archivo dentro del proyecto.
5. **API local o URL desplegada:** para la prueba local, `http://localhost:5080`; para una API desplegada, su URL pública o la URL de APIM. La capa privada de `infra/main.bicep` no es alcanzable sin exponerla; no la uses como backend de esta prueba.
6. **Aviso de tokens:** no pegues un token en jwt.io, en un decodificador web, en un chat o en una captura. La decodificación de §4 se hace en local con Python y la biblioteca estándar.

Variables base:

```bash
export TENANT_ID="<tenant-id>"
export API_APP_ID="<api-client-id>"
export API_APP_ID_URI="api://<api-client-id>"
export API_URL="http://localhost:5080"
```

`<tenant-id>`, `<api-client-id>` y `<client-secret>` son marcadores: el secreto real se carga en una variable y nunca se escribe en este documento. `API_APP_ID_URI` debe coincidir exactamente con `AzureAd:Audience` de la API. Si eliges un URI legible, cámbialo en los dos sitios.

**Orden de ejecución:** §3.1 crea la aplicación. Si aún no existe, ejecútala antes de arrancar la API y vuelve a exportar `API_APP_ID` y `API_APP_ID_URI`. Para arrancar la API en local con la configuración de Entra ID:

```bash
export AzureAd__TenantId="${TENANT_ID}"
export AzureAd__ClientId="${API_APP_ID}"
export AzureAd__Audience="${API_APP_ID_URI}"
export AzureAd__Authority="https://login.microsoftonline.com/${TENANT_ID}/v2.0"

dotnet run --project EcommerceApi --urls "${API_URL}"
```

La API lee `AzureAd` de configuración. También puede configurarse en `appsettings.Development.json` (ignorado por Git) o con user-secrets. Si cambias estas variables con la API en marcha, reiníciala antes de probar.

Antes de escribir secretos, considera desactivar el historial de la shell en esa sesión:

```bash
set +o history
```

No uses `set -x` en una sesión con secretos: volcaría las credenciales en la salida.

## 3. App registration y permisos

### 3.1. Registrar la API

En un tenant limpio, crea el registro y su *service principal*. Los valores entre `<...>` son marcadores; no son identificadores reales.

```bash
az login --tenant "${TENANT_ID}"

export API_APP_ID="$(az ad app create \
  --display-name "EcommerceApi" \
  --sign-in-audience AzureADMyOrg \
  --query appId -o tsv)"

if [ -z "${API_APP_ID_URI:-}" ] || [ "${API_APP_ID_URI}" = "api://<api-client-id>" ]; then
  export API_APP_ID_URI="api://${API_APP_ID}"
fi

az ad app update \
  --id "${API_APP_ID}" \
  --identifier-uris "${API_APP_ID_URI}"

az ad sp create --id "${API_APP_ID}" \
  --query '{appId:appId, objectId:id}' -o json
```

`--sign-in-audience AzureADMyOrg` limita el registro a este directorio. `az ad sp create` crea la identidad de servicio de la API; si ya existe, `az ad sp show --id "${API_APP_ID}"` lo confirma y no hay que repetirlo. Si arrancaste la API en §2 antes de crear la aplicación, deténla, vuelve a exportar `API_APP_ID` y `API_APP_ID_URI` y arráncala de nuevo.

Comprueba el registro:

```bash
az ad app show --id "${API_APP_ID}" \
  --query '{appId:appId, uri:identifierUris, audience:signInAudience}' -o json

az ad sp show --id "${API_APP_ID}" \
  --query '{appId:appId, objectId:id}' -o json
```

### 3.2. Exponer los scopes

La CLI consultada **no ofrece un comando `az ad app expose`**. `az ad app update --identifier-uris` fija el *Application ID URI*, pero los scopes se añaden en el portal o actualizando el manifiesto. Para no inventar una estructura JSON, este runbook usa el portal para los scopes:

1. Abre <https://entra.microsoft.com> y entra en **App registrations**.
2. Abre la aplicación `EcommerceApi` y selecciona **Expose an API**.
3. En **Application ID URI**, confirma `api://<api-client-id>` o define uno legible como `api://ecommerce-api`. El URI debe ser único; si el legible ya está ocupado, usa `api://<api-client-id>`. Si lo cambias, actualiza `AzureAd:Audience` en la API.
4. En **Scopes defined by this API**, selecciona **Add a scope** y crea los permisos con nombre exacto `catalog.read`, `catalog.write`, `orders.read`, `orders.write` y `mcp.read`:
   - *Who can consent*: **Admins and users**.
   - *Admin consent display name* y *description*: textos de laboratorio.
   - *State*: **Enabled**.

Los scopes quedan como `<API_APP_ID_URI>/catalog.read`, `<API_APP_ID_URI>/catalog.write`, etc.; por ejemplo, `api://<api-client-id>/orders.read`. La API acepta el nombre exacto en el claim `scp` de un token delegado (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`), sin implicación entre permisos. Los tokens de `client_credentials` no llevan `scp`: usan los roles de aplicación de §3.4 con esos mismos nombres.

Comprueba los scopes y guarda sus identificadores:

```bash
az ad app show --id "${API_APP_ID}" \
  --query 'api.oauth2PermissionScopes[]' -o json
```

Cada scope tiene un `id` que se usa si añades el permiso por CLI. No copies esos identificadores en el repositorio: son metadatos del tenant, no secretos, pero tampoco hacen falta en el documento.

### 3.3. Registrar los clientes A y B

Cada cliente es una aplicación confidencial distinta. Dos identidades permiten probar BOLA: A crea un pedido y B intenta leerlo.

```bash
export CLIENT_A_ID="$(az ad app create \
  --display-name "EcommerceApi-lab-client-a" \
  --sign-in-audience AzureADMyOrg \
  --query appId -o tsv)"

export CLIENT_B_ID="$(az ad app create \
  --display-name "EcommerceApi-lab-client-b" \
  --sign-in-audience AzureADMyOrg \
  --query appId -o tsv)"

az ad sp create --id "${CLIENT_A_ID}" \
  --query '{appId:appId, objectId:id}' -o json

az ad sp create --id "${CLIENT_B_ID}" \
  --query '{appId:appId, objectId:id}' -o json
```

Crea un secreto por cliente con caducidad corta. El valor solo se muestra una vez; guárdalo fuera del repositorio. Ajusta la fecha a la ventana del laboratorio:

```bash
CLIENT_A_SECRET="$(az ad app credential reset \
  --id "${CLIENT_A_ID}" \
  --display-name "lab-a" \
  --end-date "2027-01-31T23:59:59Z" \
  --query password -o tsv)"
export CLIENT_A_SECRET

CLIENT_B_SECRET="$(az ad app credential reset \
  --id "${CLIENT_B_ID}" \
  --display-name "lab-b" \
  --end-date "2027-01-31T23:59:59Z" \
  --query password -o tsv)"
export CLIENT_B_SECRET

test -n "${CLIENT_A_SECRET}" && test -n "${CLIENT_B_SECRET}" || {
  echo "No se creó alguno de los secretos."
  exit 1
}
```

La caducidad por defecto de la CLI es de un año; el ejemplo la acorta. No uses «Never». `az ad app credential reset` limpia las credenciales anteriores por defecto: úsalo solo con las aplicaciones de laboratorio recién creadas y no lo lances contra una aplicación que tenga credenciales en uso. Comprueba las credenciales sin recuperar el valor, que ya no se puede leer:

```bash
az ad app credential list --id "${CLIENT_A_ID}" \
  --query '[].{keyId:keyId, end:endDateTime, display:displayName}' -o table

az ad app credential list --id "${CLIENT_B_ID}" \
  --query '[].{keyId:keyId, end:endDateTime, display:displayName}' -o table
```

Si prefieres certificado en lugar de secreto, `az ad app credential reset --create-cert` lo genera; si se guarda en Key Vault, su coste y su limpieza van aparte. Este runbook usa secreto porque es el flujo que ya documenta [`azure-ad-tests.md`](../azure-ad-tests.md).

### 3.4. Permisos y consentimiento

Para `client_credentials`, el permiso que cuenta es un **rol de aplicación**, no un permiso delegado. Crea en `EcommerceApi` un rol por permiso de la matriz (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`) y concede a cada cliente los que necesite:

1. **App roles** → **Create app role**.
2. Para cada permiso, *Display name* de laboratorio, *Allowed member types*: **Applications**; *Value*: el nombre exacto (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`); *State*: **Enabled**.
3. En cada cliente, **API permissions** → **Application permissions** → `EcommerceApi` → roles asignados → **Add permissions**.
4. **Grant admin consent for <tenant>** y confirma.

Para las pruebas de §5, asigna a A y B los roles `catalog.read`, `orders.read` y `orders.write`; deja `catalog.write` y `mcp.read` para cuando se prueben esas superficies. El equivalente por CLI usa el `id` del rol, no el de los scopes:

```bash
for ROLE in catalog.read orders.read orders.write; do
  ROLE_ID="$(az ad app show --id "${API_APP_ID}" \
    --query "appRoles[?value=='${ROLE}'].id | [0]" -o tsv)"

  test -n "${ROLE_ID}" || {
    echo "No se encontró el rol ${ROLE}; créalo en el manifiesto de la API."
    exit 1
  }

  for CLIENT in "${CLIENT_A_ID}" "${CLIENT_B_ID}"; do
    az ad app permission add \
      --id "${CLIENT}" \
      --api "${API_APP_ID}" \
      --api-permissions "${ROLE_ID}=Role"
  done
done

az ad app permission admin-consent --id "${CLIENT_A_ID}"
az ad app permission admin-consent --id "${CLIENT_B_ID}"
```

`admin-consent` requiere una cuenta con permiso para conceder consentimiento de administrador; la documentación de la CLI pide *Global Administrator*.

Comprueba permisos y concesiones:

```bash
az ad app permission list --id "${CLIENT_A_ID}" -o json

export CLIENT_A_SP_ID="$(az ad sp show --id "${CLIENT_A_ID}" --query id -o tsv)"
az ad app permission list-grants \
  --id "${CLIENT_A_SP_ID}" --show-resource-name true -o table
```

Los scopes `catalog.read`, `catalog.write`, `orders.read`, `orders.write` y `mcp.read` de §3.2 quedan para un flujo con usuario; `client_credentials` no los consume y lleva los permisos como roles en `roles`. Si el token sale sin `roles`, revisa que los roles estén concedidos con consentimiento de administrador y que el cliente sea una aplicación, no un usuario. Con los roles exactos asignados, cada endpoint aplica su permiso y devuelve `403` si falta: `POST /api/products` necesita `catalog.write`, `GET /api/orders` y las lecturas de pedidos y SSE necesitan `orders.read`, y `POST /api/orders` necesita `orders.write`. Esa matriz está probada en local con el emisor de pruebas y con el pipeline real de `JwtBearer`; este runbook no ha ejecutado la prueba contra un tenant real.

## 4. Obtener tokens

### 4.1. Flujo `client_credentials`

El endpoint y el scope deben usar el mismo *Application ID URI* que la API tiene configurado:

```bash
export TOKEN_ENDPOINT="https://login.microsoftonline.com/${TENANT_ID}/oauth2/v2.0/token"
export SCOPE="${API_APP_ID_URI}/.default"
```

Ejemplos de scope:

- Si el URI es `api://<api-client-id>`, el scope es `api://<api-client-id>/.default`.
- Si el URI legible es `api://ecommerce-api`, el scope es `api://ecommerce-api/.default`.

No dupliques la barra: `api://...//.default` no es el mismo valor. Si el scope no coincide con la configuración de la API, el token puede emitirse para otra audiencia y la API responderá `401`.

Función de apoyo para pedir un token y no imprimirlo:

```bash
obtener_token() {
  local client_id="$1"
  local client_secret="$2"
  local respuesta token

  respuesta="$(curl -sS -X POST "${TOKEN_ENDPOINT}" \
    -H "Content-Type: application/x-www-form-urlencoded" \
    --data-urlencode "client_id=${client_id}" \
    --data-urlencode "client_secret=${client_secret}" \
    --data-urlencode "scope=${SCOPE}" \
    --data-urlencode "grant_type=client_credentials")"

  token="$(printf '%s' "${respuesta}" | jq -r '.access_token // empty')"

  if [ -z "${token}" ]; then
    printf '%s\n' "${respuesta}" \
      | jq '{error, error_description, error_codes}' >&2
    return 1
  fi

  printf '%s' "${token}"
}
```

Obtén los dos tokens:

```bash
TOKEN_A="$(obtener_token "${CLIENT_A_ID}" "${CLIENT_A_SECRET}")"
TOKEN_B="$(obtener_token "${CLIENT_B_ID}" "${CLIENT_B_SECRET}")"

test -n "${TOKEN_A}" && test -n "${TOKEN_B}" || {
  echo "No se obtuvo alguno de los tokens."
  exit 1
}
```

La respuesta cruda contiene `access_token`, `token_type` y `expires_in`. No guardes la respuesta completa en un archivo compartido ni la imprimas en un log. Si necesitas diagnosticar un error, muestra solo los campos `error`, `error_description` y `error_codes`, como hace la función.

### 4.2. Comprobar que el token existe y decodificarlo en local

Comprueba que hay un valor y que tiene tres partes:

```bash
test -n "${TOKEN_A}" && test -n "${TOKEN_B}" || {
  echo "Falta un token."
  exit 1
}

python3 - "${TOKEN_A}" <<'PY'
import base64
import json
import sys

token = sys.argv[1]
partes = token.split(".")
if len(partes) != 3:
    raise SystemExit("El valor no tiene forma de JWT de tres partes.")

def decodificar(parte):
    relleno = "=" * (-len(parte) % 4)
    return json.loads(base64.urlsafe_b64decode(parte + relleno))

cabecera = decodificar(partes[0])
payload = decodificar(partes[1])

print("header:", json.dumps(cabecera, ensure_ascii=False, sort_keys=True))
claves = ("aud", "iss", "tid", "appid", "azp", "oid", "sub", "scp", "roles", "exp")
print("payload:", json.dumps(
    {k: payload[k] for k in claves if k in payload},
    ensure_ascii=False,
    sort_keys=True,
))
PY
```

Comprueba en la salida:

- `aud` coincide con `API_APP_ID_URI`; si no, la API responderá `401`.
- `iss` es el emisor del tenant configurado, con la forma `https://login.microsoftonline.com/<tenant-id>/v2.0`.
- `tid` es el tenant de laboratorio.
- `appid` o `azp` identifica al cliente A (y en el token B, al cliente B).
- `oid`/`sub` identifican a la identidad de la aplicación; A y B no deben compartir el mismo valor.
- `exp` está en el futuro; un token caducado también da `401`.
- `scp` no aparece en un token de `client_credentials`; `roles` contiene los roles de aplicación con los nombres exactos que la API exige (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`). Si `roles` no aparece o le falta el permiso del endpoint, la API responde `403`.

La firma no se valida en local. La valida la API con las claves públicas (JWKS) del emisor; decodificar solo sirve para comprobar la forma y los claims, no para confiar en el token.

### 4.3. `az account get-access-token` como comprobación limitada

`az account get-access-token` obtiene un token para la identidad con la que has iniciado sesión, no para los clientes A y B. Puede fallar o devolver un token de otra audiencia:

```bash
az account get-access-token \
  --resource "${API_APP_ID_URI}" \
  --query accessToken -o tsv
```

Si lo usas, decodifica el `aud` antes de enviarlo. No sustituye al flujo `client_credentials` ni sirve para la prueba de BOLA con dos identidades de aplicación.

## 5. Validar contra la API

Parte de la API local:

```bash
export API_URL="http://localhost:5080"
```

Si usas API Management, cambia la URL por la del gateway, por ejemplo `https://<apim-name>.azure-api.net`; las rutas conservan el prefijo `/api`. La plantilla de APIM valida el JWT con la misma audiencia y el mismo emisor, y aplica 120 llamadas por minuto y por IP antes de validar el token. El backend vuelve a validar el token, así que ambos deben compartir configuración.

### 5.1. Salud, sin token y con token inválido

```bash
curl -sS -o /dev/null -w 'health: %{http_code}\n' "${API_URL}/health"
curl -sS -o /dev/null -w 'sin token: %{http_code}\n' "${API_URL}/api/products"
curl -sS -o /dev/null -w 'token invalido: %{http_code}\n' \
  -H "Authorization: Bearer invalid-token" "${API_URL}/api/products"
```

Esperado: `200`, `401` y `401`. `/health` es anónimo; los endpoints de productos y pedidos requieren autenticación. El cuerpo de `/health` debe ser `Healthy`:

```bash
curl -sS "${API_URL}/health"
```

### 5.2. Token válido

```bash
curl -sS -o /dev/null -w 'products A: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN_A}" "${API_URL}/api/products"
```

Esperado: `200`, porque los clientes A y B tienen el rol `catalog.read`. Repite con `TOKEN_B` si quieres comprobar que la segunda identidad también obtiene un token válido; el catálogo no está separado por usuario, así que ambos deben poder leerlo. Sin `catalog.read`, la respuesta sería `403`.

### 5.3. BOLA con dos identidades

A crea un pedido. El ejemplo usa el producto `1`, como [`azure-ad-tests.md`](../azure-ad-tests.md) §4; si tu catálogo no tiene ese id, usa uno que exista.

```bash
RESPUESTA_A="$(curl -sS -X POST "${API_URL}/api/orders" \
  -H "Authorization: Bearer ${TOKEN_A}" \
  -H "Content-Type: application/json" \
  -d '{"productIds":[1]}' \
  -w '\n%{http_code}')"

CODIGO_A="${RESPUESTA_A##*$'\n'}"
CUERPO_A="${RESPUESTA_A%$'\n'*}"
ORDER_ID="$(printf '%s' "${CUERPO_A}" | jq -r '.id // empty')"

printf 'crear pedido A: %s\n' "${CODIGO_A}"
test -n "${ORDER_ID}" || {
  echo "No se obtuvo el id del pedido. Revisa el cuerpo y el catálogo."
  exit 1
}
```

Esperado: `201` y un `id`. Después:

```bash
curl -sS -o /dev/null -w 'leer pedido A: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN_A}" "${API_URL}/api/orders/${ORDER_ID}"

curl -sS -o /dev/null -w 'leer pedido B: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN_B}" "${API_URL}/api/orders/${ORDER_ID}"
```

Esperado: `200` para A y `404` para B. El `404` es deliberado: la API no confirma que el pedido exista a otra identidad, para no facilitar la enumeración. La prueba demuestra BOLA a nivel de objeto con dos identidades de aplicación, no con dos personas: en `client_credentials`, `sub` identifica a la aplicación cliente.

### 5.4. Cuándo aparece un `403`

Un `403` significa «autenticado, pero sin permiso». En esta prueba A y B llevan `orders.write` y `orders.read`, así que A crea (`201`) y lee (`200`) su pedido y B recibe `404` de forma deliberada: el pedido existe, pero es de otra identidad y la API no revela su existencia. Con `orders.read` ausente, `GET /api/orders/<id>` devolvería `403` antes de comprobar la propiedad.

La matriz de permisos se aplica en el backend: `catalog.read`, `catalog.write`, `orders.read`, `orders.write` y `mcp.read`, en `scp` o en `roles`, sin implicación entre ellos. La política de APIM de `infra/apim.bicep` solo valida el JWT y limita peticiones; no exige un scope concreto. Si aparece un `403` en una llamada que debería estar autorizada, revisa primero el claim `roles` del token y la asignación del rol al cliente; si el claim es correcto, identifica si la respuesta viene de APIM o de un proxy.

La matriz y el `403` por permiso ausente están probados en local con el pipeline real de `JwtBearer` y emisores de prueba. La ejecución contra un tenant real queda pendiente, no en Validado.

### 5.5. Trazas esperadas y errores comunes

| Prueba | Esperado | Qué demuestra |
|---|---:|---|
| `GET /health` sin token | `200` | La salud es anónima y la API está viva |
| `GET /api/products` sin token | `401` | El endpoint exige autenticación |
| `GET /api/products` con `invalid-token` | `401` | La API rechaza un token que no puede validar |
| `GET /api/products` con `TOKEN_A` | `200` | Un token real del tenant y la audiencia correctos se acepta |
| `POST /api/orders` con `TOKEN_A` | `201` | A puede crear su pedido |
| `GET /api/orders/<id>` con `TOKEN_A` | `200` | A puede leer su pedido |
| `GET /api/orders/<id>` con `TOKEN_B` | `404` | B no puede leer el pedido de A (BOLA mitigado) |
| `GET` con token de otra audiencia o emisor | `401` | La validación de `aud`/`iss` funciona; no es un `403` |
| `GET` con un permiso ausente (p. ej. `GET /api/orders` sin `orders.read`) | `403` | La API exige el permiso exacto; probado en local, no ejecutado con tenant |
| `POST /api/products` con token sin `catalog.write` | `403` | La API exige el rol o scope exacto; probado en local, no ejecutado en este runbook |
| 121 llamadas en un minuto (APIM o API) | `429` | Límite de 120/min por IP; espera un minuto |

| Error | Causa probable | Comprobación |
|---|---|---|
| `invalid_client` o `AADSTS7000215` | Client ID o secreto incorrectos, o secreto caducado | Revisa `CLIENT_A_ID` y el secreto; genera uno nuevo si caducó |
| `invalid_scope` o `AADSTS70011` | El scope no coincide con el *Application ID URI* o no está registrado | Revisa §3.2 y que `SCOPE` sea `${API_APP_ID_URI}/.default` |
| `AADSTS700016` | Aplicación no encontrada en el tenant | Revisa `TENANT_ID` y el Client ID |
| `AADSTS65001` | Consentimiento de administrador pendiente | Concede consentimiento y espera la propagación |
| `401` con un token que parece válido | `aud` o `iss` no coinciden, algoritmo distinto de `RS256`, o la API no se reinició tras cambiar la configuración | Decodifica el token y revisa `AzureAd:Audience`, `AzureAd:Authority` y la cabecera `alg` |
| `403` | Falta el permiso exacto del endpoint (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`) en `scp` o `roles` | Revisa los claims del token y la asignación del rol; si el endpoint correcto devuelve `403` con el permiso presente, identifica la capa (APIM) |
| `404` también para A | El pedido no se creó o el id es incorrecto | Revisa el `201` y el cuerpo de `POST /api/orders` |
| `429` | Límite de peticiones | Espera la ventana de un minuto; APIM y backend pueden limitar por separado |
| CORS bloqueado en navegador | Origen no incluido en la allowlist | Añade el origen exacto en `Cors:AllowedOrigins`; `curl` no se ve afectado |

### 5.6. Criterios de aceptación

- `/health` responde `200` sin token.
- `/api/products` responde `401` sin token y con un token inválido.
- `/api/products` responde `401` sin token, con un token inválido y con `alg:none`/HS256; responde `200` con un token real del tenant y `catalog.read`.
- A crea un pedido con `201` y lo lee con `200` (requiere `orders.write` y `orders.read`).
- B recibe `404` al leer el pedido de A; si a B le falta `orders.read`, recibiría `403`.
- `POST /api/products` con un token sin `catalog.write` responde `403`, y `GET /api/orders` sin `orders.read` también; ambos controles están probados en local con el pipeline de `JwtBearer` y pendientes de validar con el tenant real.
- La limpieza de §7 deja el tenant sin las aplicaciones, *service principals* ni secretos de laboratorio.

## 6. Coste

| Pieza | Coste para este runbook | Nota |
|---|---:|---|
| Entra ID Free | 0 € | Cubre el registro de aplicaciones, los *service principals*, los tokens de `client_credentials` y la validación del JWT |
| Entra ID P1 | 6,10 €/usuario/mes | No es necesario; cifra medida en [`plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md) |
| Entra ID P2 | 8,70 €/usuario/mes | No es necesario; cifra medida en el mismo documento |
| API local | 0 € en Azure | Consume recursos de la máquina; no se factura como servicio de Azure |
| API Management | Según [`apim.md`](apim.md) | Solo si se usa como puerta; su SKU Developer se midió en 48,03 USD/mes para 730 h, sin impuestos, el 2026-12-14 |
| Key Vault, si se usa para el secreto | No medido aquí | Tiene coste propio y su propia limpieza; la opción sin coste es una variable de entorno de laboratorio |

No se ha ejecutado ningún consumo de Entra ID ni de Azure para preparar este documento. Las cifras de P1/P2 y de APIM son las que constan en los documentos citados; no se recalcularon aquí. Si se usa APIM, su facturación empieza al crearse el servicio y se detiene al eliminarlo; no se despliega en este runbook.

## 7. Limpieza

La limpieza se ejecuta solo sobre las aplicaciones creadas en §3 de este runbook y en un tenant de laboratorio. No ejecutes estos borrados contra una aplicación que no hayas creado tú: `az ad app delete` no pregunta si el identificador es el correcto.

### 7.1. Borrar tokens y variables locales

Primero borra lo que está en la máquina. Si guardaste respuestas en `/tmp`, elimínalas; este runbook evita escribir tokens en disco, pero puede haber restos de pruebas anteriores:

```bash
unset TOKEN_A TOKEN_B CLIENT_A_SECRET CLIENT_B_SECRET
unset TOKEN_ENDPOINT SCOPE
unset AzureAd__TenantId AzureAd__ClientId AzureAd__Audience AzureAd__Authority

rm -f /tmp/ecomlab-token* /tmp/tokens-entra-id* /tmp/token-a* /tmp/token-b*
```

Cierra la shell aislada y revisa el historial si los secretos llegaron a escribirse. Si usaste `set +o history`, no deberían estar ahí; si no, elimina las entradas con secretos y no reutilices esa sesión para otra prueba. Borra también capturas de pantalla, portapapeles y archivos temporales que hayan podido contener un token.

Los identificadores de las aplicaciones se conservan hasta terminar §7.4: hacen falta para borrar y comprobar. No los elimines de la shell antes de tiempo.

### 7.2. Borrar secretos y consentimientos

Si vas a eliminar las aplicaciones, el borrado de la aplicación se lleva sus credenciales. Si necesitas retirar solo el secreto antes, lista el `keyId` y bórralo:

```bash
az ad app credential list --id "${CLIENT_A_ID}" \
  --query '[].keyId' -o tsv

az ad app credential delete \
  --id "${CLIENT_A_ID}" \
  --key-id "<key-id>"
```

Repite para el cliente B. El valor del secreto no se puede recuperar después de crearlo; si necesitas conservarlo, guárdalo en el almacén antes de borrar la credencial.

Los consentimientos se retiran al eliminar el *service principal* del cliente. Antes de borrarlo, puedes comprobar las concesiones:

```bash
export CLIENT_A_SP_ID="$(az ad sp show --id "${CLIENT_A_ID}" --query id -o tsv)"
az ad app permission list-grants \
  --id "${CLIENT_A_SP_ID}" --show-resource-name true -o table
```

### 7.3. Eliminar aplicaciones y service principals

Borra primero el *service principal* y después la aplicación. Si la aplicación ya eliminó su *service principal*, el `show` devuelve error y se salta ese paso:

```bash
for id in "${CLIENT_A_ID}" "${CLIENT_B_ID}" "${API_APP_ID}"; do
  if SP_ID="$(az ad sp show --id "${id}" --query id -o tsv 2>/dev/null)"; then
    az ad sp delete --id "${SP_ID}"
  fi
  if az ad app show --id "${id}" >/dev/null 2>&1; then
    az ad app delete --id "${id}"
  fi
done
```

`az ad sp delete --id` acepta el *object ID* del *service principal*; el bucle lo obtiene antes con `az ad sp show`. `az ad app delete --id` acepta el *Application ID*, el *Object ID* o el URI del identificador. No borres por nombre a ciegas: usa los identificadores que apuntaste al crear las aplicaciones.

### 7.4. Comprobar que no queda nada

```bash
for id in "${CLIENT_A_ID}" "${CLIENT_B_ID}" "${API_APP_ID}"; do
  if az ad app show --id "${id}" >/dev/null 2>&1; then
    echo "Queda la aplicación: ${id}"
  else
    echo "Aplicación eliminada: ${id}"
  fi
  if az ad sp show --id "${id}" >/dev/null 2>&1; then
    echo "Queda el service principal: ${id}"
  else
    echo "Service principal eliminado: ${id}"
  fi
done
```

Busca restos por nombre si usaste variantes:

```bash
az ad app list --display-name "EcommerceApi-lab-client-a" \
  --query '[].{name:displayName, appId:appId}' -o table

az ad app list --display-name "EcommerceApi-lab-client-b" \
  --query '[].{name:displayName, appId:appId}' -o table
```

Comprueba también que no quedan secretos en el almacén que hayas usado y que la API ha vuelto a su configuración anterior si la cambiaste para la prueba.

Con las comprobaciones hechas, retira también los identificadores de la shell:

```bash
unset TENANT_ID API_APP_ID API_APP_ID_URI CLIENT_A_ID CLIENT_B_ID CLIENT_A_SP_ID API_URL SP_ID
```

**Sobre el borrado:** una *app registration* eliminada pasa a una papelera de aplicaciones eliminadas y Microsoft documenta una restauración limitada; pasado ese periodo, el borrado es definitivo. Este runbook no fija el plazo porque no se ha verificado en un tenant. No presentes el borrado como inmediato e irreversible sin comprobar el estado del directorio. Si el objetivo es que no quede ninguna credencial utilizable, revoca el secreto y elimina el *service principal* antes de borrar la aplicación.

## 8. Validación estática ejecutada

No se ejecutó ningún flujo de Entra ID: no hubo `az login`, no se llamó a `login.microsoftonline.com`, no se creó ninguna aplicación y no se pidió ningún token. La validación de este documento es estática: enlaces, coherencia con los documentos del repositorio, marcadores, formato y sintaxis de los comandos según Microsoft Learn.

### 8.1. Comprobaciones

Comprobaciones reproducibles sobre este archivo y sus enlaces:

```bash
python3 - <<'PY'
from pathlib import Path
import re
import subprocess

f = Path('docs/runbooks/tokens-entra-id.md')
t = f.read_text(encoding='utf-8')
links = re.findall(r'\[[^\]]*\]\(([^)#]+)(?:#[^)]*)?\)', t)
locales = [d for d in links if not d.startswith(('http://', 'https://', 'mailto:'))]
rotos = [d for d in locales if not (f.parent / d).resolve().exists()]
uuid = re.findall(r'\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b', t)
jwt = re.findall(r'eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}', t)
marcadores = all(m in t for m in ('<tenant-id>', '<api-client-id>', '<client-secret>'))
secciones = all(f'## {i}. ' in t for i in range(1, 10))
bloques = re.findall(r'^```(\w*)\n(.*?)^```', t, re.M | re.S)
bash_ok = all(subprocess.run(['bash', '-n'], input=cuerpo, text=True, capture_output=True).returncode == 0
              for lenguaje, cuerpo in bloques if lenguaje == 'bash')
python_ok = True
for lenguaje, cuerpo in bloques:
    if lenguaje == 'python':
        try:
            compile(cuerpo, '<bloque>', 'exec')
        except SyntaxError:
            python_ok = False
lineas = t.splitlines()
espacios = [i + 1 for i, l in enumerate(lineas) if l.rstrip(' \t') != l]
emojis = re.findall(r'[\U0001F300-\U0001FAFF\u2600-\u27BF]', t)
print(f'enlaces_locales={len(locales)} enlaces_rotos={rotos or 0} uuid={len(uuid)} '
      f'jwt={len(jwt)} marcadores={marcadores} secciones={secciones} bloques={len(bloques)} '
      f'bash_ok={bash_ok} python_ok={python_ok} espacios={len(espacios)} '
      f'tabuladores={chr(9) in t} emojis={len(emojis)}')
PY

git diff --no-index --check /dev/null docs/runbooks/tokens-entra-id.md
```

Los enlaces externos (`https://...`) no se descargan: se comprueba que los relativos apunten a archivos existentes. `git diff --no-index --check` compara el archivo completo con `/dev/null` y no depende del estado de Git del clon.

### 8.2. Resultados observados

Las filas marcadas **Revisión manual** no las ejecuta el script de §8.1: se comprobaron el 2026-12-14 leyendo los documentos citados y la documentación de Microsoft Learn. El script de §8.1 se repitió el 2026-12-23 tras actualizar la matriz de permisos y la allowlist `RS256`; los resultados de esa pasada son los de la tabla.

| Comprobación | Resultado observado |
|---|---|
| Enlaces relativos (script) | OK: 16 enlaces relativos resueltos; 0 rotos. |
| **Revisión manual:** coherencia con `entra-id.md` y `azure-ad-tests.md` | OK: el endpoint de token, `client_credentials`, los scopes y el `404` de BOLA coinciden con los documentos citados; README enlaza el módulo 11 y `plataforma-gratis-y-pago.md` contiene las cifras P1/P2. |
| Marcadores y ausencia de identificadores reales (script) | OK: `<tenant-id>`, `<api-client-id>` y `<client-secret>` presentes; 0 UUID y 0 valores con pinta de JWT real. |
| Estructura de §1 a §9 y bloques de código (script) | OK: las nueve secciones están presentes; 30 bloques de código balanceados; `bash -n` sobre los bloques bash devuelve 0 errores; el bloque Python compila; sin espacios finales, tabuladores ni emojis. |
| `git diff --no-index --check` sobre el archivo (comando de §8.1) | Sin diagnósticos de espacio; código de salida 1 por las diferencias esperadas al comparar todo el archivo con `/dev/null`. |
| **Revisión manual:** sintaxis de CLI en Microsoft Learn | Contrastada el 2026-12-14 en `az ad app`, `az ad app permission`, `az ad app credential` y `az ad sp`; `az` no está instalado en el entorno de validación, así que no se ejecutó `az --help`. |

No se ejecutó `az login`, ni una llamada a `login.microsoftonline.com`, ni una petición `curl` a la API, ni ningún flujo de Entra ID. El bloque de §8.1 se ejecutó sobre el archivo; los enlaces externos no se descargan. El estado sigue siendo **Runbook preparado**, no Validado, hasta que haya una ejecución con tenant y evidencia de los códigos observados.

## 9. Riesgos y límites conocidos

- **El secreto puede filtrarse por la shell.** Variables de entorno, historial, argumentos de `curl`, portapapeles y capturas son superficies habituales. Usa una shell aislada, `set +o history`, caducidad corta y un almacén de secretos; no uses `set -x`.
- **El token puede acabar en un log.** No imprimas la respuesta completa ni el token; la función de §4 solo muestra el error. Revisa los logs de la API y del proxy por si alguna traza registra la cabecera `Authorization`.
- **Los tokens caducan.** Un token de acceso dura alrededor de una hora; si la prueba tarda, pide otro. No lo reutilices en otra sesión ni lo guardes para más tarde.
- **La API aplica una matriz de permisos por endpoint (probada en local).** `catalog.read` en lecturas de catálogo, `catalog.write` en `POST /api/products`, `orders.read` en pedidos y SSE, `orders.write` en `POST /api/orders` y `mcp.read` en `/mcp`, en `scp` o en `roles`, sin implicación entre permisos. Un `403` indica permiso ausente; un `200` en lecturas no demuestra que otro permiso esté concedido. La matriz está probada en local con emisores de prueba; la fila `permisos` de `AGENTS.md` está en `Parcial` hasta validar el tenant real y ejecutar la suite ampliada en CI.
- **`client_credentials` identifica aplicaciones, no personas.** `sub` y `oid` corresponden al *service principal* del cliente. Para BOLA de usuarios finales harían falta dos usuarios y un flujo delegado (authorization code + PKCE), que este runbook no cubre.
- **BOLA solo se demuestra con dos identidades.** Si usas el mismo cliente para A y B, el `404` no prueba nada: el pedido sería del mismo `UserId`. Comprueba que los tokens tienen `appid` distintos.
- **El scope y la audiencia deben coincidir.** Cambiar el *Application ID URI* sin actualizar `AzureAd:Audience` produce `401`. El scope con doble barra o con otro URI también puede emitir un token para otra audiencia.
- **El flujo de permisos tiene matices.** Microsoft no permite permisos delegados en `client_credentials`; `.default` emite el token para permisos de aplicación. Un token sin `roles` no lleva permisos y los endpoints protegidos devuelven `403`; §3.4 crea los roles de aplicación con los nombres exactos de la matriz y los asigna a cada cliente. Para un flujo delegado, los permisos viajan como scopes en `scp`.
- **APIM añade otra capa.** Si la prueba va por APIM, un `401` puede venir del gateway o del backend, y el `429` del límite de 120/min por IP. La plantilla de APIM es opt-in y no está desplegada; su runbook es [`apim.md`](apim.md).
- **El borrado de aplicaciones tiene ventana de restauración.** No se afirma un plazo aquí. Para retirar credenciales de inmediato, borra el secreto y el *service principal*; después elimina la aplicación y comprueba con `az ad app show` y `az ad sp show`.
- **No hay evidencia de tenant real.** Todo lo anterior es procedimiento y validación estática. El estado de este runbook es **Runbook preparado**, no Validado. La primera ejecución con un tenant debe registrar fecha, comandos, códigos observados y limpieza en una evidencia aparte.
- **El tenant es de laboratorio.** No uses una suscripción o un directorio de producción para probar tokens, BOLA o borrados. Un error de identificador en `az ad app delete` puede afectar a una aplicación real.
