# Referencia de la API

> **Estado:** Parcial (2026-12-23): contrato HTTP verificado el 2026-10-29 contra `main`; el `413` del límite de 16 KB se validó el 2026-11-12 en catálogo y el 2026-12-23 en pedidos, el rate limit añadió `Retry-After`, cuerpo vacío y SLO local medido el 2026-12-23 con `RateLimitTests`, pendiente de CI, y el flujo SSE y las tools MCP tienen pruebas de integración locales. El 2026-12-23 la API pasó a exigir permisos exactos por endpoint (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` y `mcp.read`) en `scp` o `roles`, y a aceptar solo `RS256`; ambas cosas están probadas en local con el pipeline real de `JwtBearer`, pendientes de CI. La suite JWT previa a este lote se ejecutó en CI el 2026-12-23 (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)). Evidencia: [`OrdersEndpointsTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/OrdersEndpointsTests.cs), [`ProductsEndpointsTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/ProductsEndpointsTests.cs), [`RequestBodyLimitTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/RequestBodyLimitTests.cs), [`JwtBearerTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/JwtBearerTests.cs), [`OrderEventsEndpointsTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/OrderEventsEndpointsTests.cs), [`McpToolsTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/McpToolsTests.cs) y [`ErrorContractTests`](https://github.com/lanuzalorenzo/lab-api-local-azure/blob/main/tests/EcommerceApi.Tests/ErrorContractTests.cs).
> **Ámbito:** contrato HTTP de `EcommerceApi` (endpoints, autenticación, cuerpos, errores y límites).
> **Evidencia:** `EcommerceApi/Controllers`, `EcommerceApi/Models`, `EcommerceApi.Application` y `tests/EcommerceApi.Tests`.
> **Relacionada con:** [Persistencia y paginación](persistence.md), [Entra ID](entra-id.md), [ADR-0005](adr/0005-observabilidad.md) y [ADR-0007](adr/0007-rate-limiting.md).

Imagina el mostrador de una tienda: un portero comprueba la identificación, cada
cliente solo ve sus propios pedidos y, cuando algo falla, se entrega un número de
reclamación con el que rastrear qué pasó. La API funciona así. Este documento es el
manual del mostrador: qué se puede pedir, con qué credencial, qué se devuelve y qué
se rechaza.

Quien vaya a escribir código encontrará el contrato exacto en la tabla de
convenciones y en los contratos; quien solo quiera saber qué permite el sistema
puede leer las convenciones y las limitaciones del final.

Este documento describe lo que la API hace hoy, no lo que debería hacer. Los
comportamientos no implementados se listan al final para que no se confundan con
el contrato vigente.

## 1. Convenciones

| Aspecto | Valor |
|---|---|
| URL base local | `http://localhost:5080` |
| URL base en contenedor | `http://localhost:8080` (`ASPNETCORE_URLS`) |
| Formato | JSON UTF-8; `Content-Type: application/json` en escrituras |
| Nombres de campo | `camelCase` (serialización por defecto de ASP.NET Core) |
| Fechas | ISO 8601 en UTC, por ejemplo `2026-10-29T09:15:00Z` |
| Importes | Decimal con dos posiciones; internamente se guardan en céntimos enteros |
| Versionado de ruta | No existe; el contrato se mantiene estable mientras no se anuncie lo contrario |
| Autenticación | `Authorization: Bearer <access token>` en todo `/api/*` y en `/mcp` |
| Endpoint anónimo | Solo `GET /health` |

## 2. Autenticación y autorización

El host actúa como *resource server*: no emite tokens, los valida. La validación
la registra `LL.Security` (`AddHardenedJwtBearer`) y la configura el host en
`EcommerceApi/Program.cs`, incluido un `PostConfigure<JwtBearerOptions>` con la
allowlist de algoritmos.

| Comprobación | Detalle |
|---|---|
| Firma | Claves públicas del `Authority` (`JWKS`), `ValidateIssuerSigningKey` activo |
| Emisor | `ValidateIssuer` contra `AzureAd:Authority` |
| Audiencia | `ValidateAudience` contra `AzureAd:Audience` |
| Vigencia | `ValidateLifetime` con `ClockSkew` de 2 minutos |
| Algoritmo | Allowlist `RS256` (`ValidAlgorithms = [RS256]`, `RequireSignedTokens = true`); rechaza `alg:none`, HS256 y cualquier otro algoritmo o `alg` manipulado |

Identidad del llamante (`EcommerceApi/Identity/ClaimsPrincipalExtensions.cs`):

1. `ClaimTypes.NameIdentifier` (ASP.NET Core mapea `sub` aquí).
2. `oid`.
3. `sub`.

La misma extensión usan los controladores, los tools MCP y la línea de auditoría.
Si el token no aporta ninguno de los tres, el controlador lanza
`InvalidOperationException` y la petición termina en `500`. No es un caso esperado
con tokens de Entra ID, pero conviene saberlo si se usa un emisor distinto.

Autorización:

- Todos los endpoints de negocio y `/mcp` exigen usuario autenticado y un permiso
  exacto. Sin token la respuesta es `401` con cabecera `WWW-Authenticate`; con un
  token válido sin el permiso del endpoint, `403`.
- El permiso se busca en el claim `scp` (scopes separados por espacios) o en
  `roles`/`ClaimTypes.Role` (roles de aplicación de Entra ID). `ApiAuthorizationPolicies`
  registra una política por permiso y `ApiScopes` define la matriz:

| Endpoint | Permiso exigido |
|---|---|
| `GET /api/products`, `GET /api/products/{id}` | `catalog.read` |
| `POST /api/products` | `catalog.write` |
| `GET /api/orders`, `GET /api/orders/{id}` | `orders.read` |
| `POST /api/orders` | `orders.write` |
| `GET /api/pedidos/{id}/eventos` | `orders.read` |
| `POST /mcp` | `mcp.read` |

- No hay implicación entre permisos: `orders.write` no concede `orders.read` y
  `catalog.read` no concede `catalog.write`. Cada endpoint solo acepta el nombre
  exacto en `scp` o en `roles`; un valor distinto da `403`. `AddPermissionPolicies`
  de `LL.Security` sigue registrando la política `permission:catalog.write` para
  roles, pero los endpoints usan las políticas de `ApiAuthorizationPolicies`.
- Los pedidos se filtran por identidad del usuario. Un pedido de otro usuario
  responde `404`, no `403`, para no revelar su existencia (protección frente a
  enumeración de objetos).

Auditoría:

- Cada petición que supera el *rate limiter* y atraviesa la autenticación registra
  una línea al completarse la respuesta desde `AuditLogMiddleware`, situado entre
  la autenticación y la autorización. El estado es el final, después de los
  manejadores de excepciones (`400`/`413` tratados, `401`, `403`, negocio o `500`),
  no el inicial: `AUDIT method=<método> path=<ruta> status=<código> user=<identidad> traceId=<id>`.
- Un `429` del *rate limiter* no se audita: `UseRateLimiter` se ejecuta antes de
  autenticar y de `AuditLogMiddleware`, así que la petición se rechaza sin llegar a
  esa línea.
- `user` es la identidad estable (`NameIdentifier`, `oid`, `sub`), `anonimo` si no
  hay usuario autenticado y `desconocido` si lo hay sin identificador. Los campos
  se sanean (espacios y caracteres de control a `_`) y se limitan a 128 caracteres.
- No se registran cabeceras, query string, cuerpo ni token. La línea va al log de
  aplicación; todavía no es un almacén persistente e inmutable ([ADR-0005](adr/0005-observabilidad.md)).
  `AuditLogTests` cubre los estados finales tratados, `desconocido`, el truncado y el saneo.

La suite `JwtBearerTests` ejecuta el pipeline real de `JwtBearer` en local con un
emisor RSA de clave generada para `RS256` y el `LocalJwtIssuer` de `LL.Security`
para el caso HS256 rechazado; no descarga JWKS ni valida un token real de Entra
ID. Cubre ausencia, token malformado, firma ajena, otro tenant, audiencia
incorrecta, expirado, `alg:none`, HS256, `alg` manipulado, allowlist de opciones
y la matriz de scopes y roles con `403`/`200`/`201`, además de BOLA con `404`. La
suite JWT previa a este lote se ejecutó en CI el 2026-12-23 (run
[51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746));
la allowlist RS256, la matriz de permisos y sus pruebas ampliadas se añadieron
después y solo se han ejecutado en local, pendientes de CI. Cómo obtener un token
de laboratorio y probar el tenant real está en [docs/azure-ad-tests.md](azure-ad-tests.md).
El flujo interactivo con PKCE lo ejecuta el cliente; este repositorio no lo
implementa.

## 3. Endpoints

| Método | Ruta | Cuerpo | Éxito | Errores documentados |
|---|---|---|---|---|
| `GET` | `/api/products` | — | `200` `ProductView[]` | `401`, `403` |
| `GET` | `/api/products/{id}` | — | `200` `ProductView` | `401`, `403`, `404` |
| `POST` | `/api/products` | `CreateProductRequest` | `201` + `Location` | `400`, `401`, `403`, `413` |
| `GET` | `/api/orders` | — | `200` `OrderPage` | `400`, `401`, `403` |
| `GET` | `/api/orders/{id}` | — | `200` `OrderSummary` | `401`, `403`, `404` |
| `POST` | `/api/orders` | `CreateOrderRequest` | `201` + `Location` | `400`, `401`, `403`, `413` |
| `GET` | `/api/pedidos/{id}/eventos` | — | `200` `text/event-stream` | `401`, `403`, `404` |
| `POST` | `/mcp` | JSON-RPC de MCP | `200` JSON-RPC | `401`, `403` |
| `GET` | `/health` | — | `200` texto `Healthy` | — |

`{id}` es un entero positivo. El `201` incluye `Location` con la ruta del recurso
creado (`CreatedAtAction`).

El endpoint SSE reutiliza la comprobación de propiedad de `GET /api/orders/{id}`:
un pedido de otro usuario responde `404` y no abre el flujo. Emite un evento
`pedido` con el snapshot, un evento `estado` y un `heartbeat` periódico hasta que
el cliente cierra la conexión; el detalle operativo está en
[`operacion-sse-mcp.md`](operacion-sse-mcp.md).

`/mcp` expone dos tools de solo lectura, `listar_productos` y
`consultar_pedido`, con autenticación obligatoria y el permiso `mcp.read` en
`scp` o `roles`; sin él responde `403`. No publica tools de escritura.
El transporte está en modo stateless; las restricciones de despliegue y consumo
están en [`operacion-sse-mcp.md`](operacion-sse-mcp.md). En ese modo no hay flujo
GET servidor → cliente: `GET /mcp` responde `405` aunque la petición lleve token
(prueba `Mcp_GetWithToken_IsNotMappedInStatelessMode`).

El `429` es global: cualquier ruta puede devolverlo al superar 120 peticiones por
minuto e IP, incluido `/health`, que también consume cuota ([ADR-0007](adr/0007-rate-limiting.md)).
El rechazo incluye `Retry-After` en segundos (1–60) y cuerpo vacío; el SLO local
de latencia y ausencia de `5xx` está en ADR-0007 y su medición del 2026-12-23.

## 4. Contratos

### 4.1. `ProductView` (respuesta)

| Campo | Tipo | Notas |
|---|---|---|
| `id` | entero | Asignado por la base de datos |
| `name` | cadena | Máximo 100 caracteres, sin espacios sobrantes |
| `price` | decimal | Entre `0` y `1.000.000` |
| `stock` | entero | Entre `0` y `1.000.000` |

### 4.2. `CreateProductRequest` (entrada)

| Campo | Tipo | Validación | Respuesta si falla |
|---|---|---|---|
| `name` | cadena | `[Required]`, longitud 1..100 | `400` `ValidationProblemDetails` |
| `price` | decimal | `[Range(0, 1000000)]` | `400` `ValidationProblemDetails` |
| `stock` | entero | `[Range(0, 1000000)]` | `400` `ValidationProblemDetails` |

Un `name` compuesto solo por espacios lo rechaza la validación del transporte
(`[Required]`), no el dominio. Las reglas del dominio repiten los mismos límites
como segunda barrera; con el contrato HTTP actual, `DataAnnotations` las cubre
antes.

### 4.3. `OrderSummary` (respuesta)

| Campo | Tipo | Notas |
|---|---|---|
| `id` | entero | Identificador del pedido |
| `createdAt` | fecha UTC | Momento de creación |
| `productIds` | entero[] | Productos incluidos, en el orden de la petición |
| `total` | decimal | Suma de líneas con el precio capturado al crear el pedido |

El precio de cada línea se captura en el momento de la compra: un cambio
posterior en el catálogo no altera pedidos ya creados.

### 4.4. `OrderPage` (respuesta)

| Campo | Tipo | Notas |
|---|---|---|
| `items` | `OrderSummary[]` | Página actual |
| `nextCursor` | entero o `null` | Identificador a pasar como `afterId`; `null` en la última página |

### 4.5. `CreateOrderRequest` (entrada)

| Campo | Tipo | Validación | Respuesta si falla |
|---|---|---|---|
| `productIds` | entero[] | `[Required]`, `[MinLength(1)]`, `[MaxLength(20)]` | `400` `ValidationProblemDetails` |

Errores de negocio adicionales:

- Producto inexistente: `400` con `detail: "Products not found: 7, 9"`.
- Identificadores duplicados: se deduplican antes de crear el pedido y no
  devuelven error. `{"productIds":[1,1]}` crea un pedido con una sola línea.
- Cada línea es una unidad del producto; no hay campo de cantidad.

## 5. Pedidos: paginación y filtros

`GET /api/orders` usa paginación por cursor (*keyset*), no `offset`. El detalle del
diseño y de los planes de consulta está en [docs/persistence.md](persistence.md).

| Parámetro | Tipo | Por defecto | Regla |
|---|---|---|---|
| `limit` | entero | `20` | Entre `1` y `100` |
| `afterId` | entero | ausente | `>= 0`; devuelve pedidos con `id` mayor |
| `from` | fecha | ausente | Límite inferior **inclusivo** |
| `to` | fecha | ausente | Límite superior **exclusivo** |

Si `from` y `to` llegan juntos, `from` debe ser anterior a `to`. Cada
incumplimiento devuelve `400` con `ProblemDetails` y el mensaje en `detail`.

Ejemplo:

```bash
curl -s -H "Authorization: Bearer ${TOKEN}" \
  "${API_URL}/api/orders?limit=2&afterId=0&from=2026-10-01T00:00:00Z&to=2026-11-01T00:00:00Z"
```

```json
{
  "items": [
    { "id": 1, "createdAt": "2026-10-29T09:15:00Z", "productIds": [1, 2], "total": 79.98 }
  ],
  "nextCursor": 1
}
```

Para la página siguiente se repite la llamada con `afterId=<nextCursor>`. El
cursor es el `id` del último elemento, no un índice: insertar pedidos nuevos no
desplaza las páginas ya leídas. El orden es ascendente por `id`.

`GET /api/products` no pagina ni filtra: devuelve el catálogo completo. Es una
decisión de alcance, no un olvido; ver la sección 10.

## 6. Errores

Todas las respuestas con cuerpo usan `application/problem+json` (RFC 9457). Los
códigos sin cuerpo son `401`, `403` y `429`; el `413` lo emite Kestrel al superar el
límite de cuerpo y se escribe como ProblemDetails.

| Código | Cuándo | Forma | `traceId` |
|---|---|---|---|
| `400` | Validación de entrada (`DataAnnotations`) | `ValidationProblemDetails` con `errors` | Sí |
| `400` | Parámetro de consulta inválido, producto inexistente o invariante de dominio | `ProblemDetails` con `detail` | Sí |
| `401` | Token ausente, malformado, expirado, con firma/emisor/audiencia inválidos o algoritmo distinto de `RS256` | Vacío + `WWW-Authenticate` | No |
| `403` | Autenticado sin el permiso exacto del endpoint (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`) | Vacío | No |
| `404` | Recurso inexistente o pedido de otro usuario | `ProblemDetails` con `detail` | Sí |
| `413` | Cuerpo mayor de 16 KB en `POST` | [`ProblemDetails` con `detail` en catálogo](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-12-11-api-body-limit/artefactos/17kb-body.json) y [en pedidos](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-orders-limits/artefactos/17kb-body.json) | Sí |
| `429` | Más de 120 peticiones por minuto y IP | Vacío + `Retry-After` en segundos | No |
| `500` | Excepción no controlada | `ProblemDetails` sin `detail` ni traza | Sí |

Los títulos son estables y se pueden usar para ramificar: `Invalid request` en los
`400` de negocio, `Not found` en los `404` y el genérico del framework en los
`500`. El `detail` está pensado para el cliente: describe la regla incumplida sin
exponer detalles internos.

El `400` de dominio es una red de seguridad, no un camino principal: el agregado
repite los límites que ya valida el transporte y el caso de uso deduplica los
identificadores, así que con los endpoints actuales no se alcanza. Existe para
que una ruta futura que rompa una invariante responda `400` en lugar de `500`.

### 6.1. Validación de entrada

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Name": ["The Name field is required."]
  },
  "traceId": "00-3f2a...-01"
}
```

El diccionario `errors` usa el nombre de la propiedad en PascalCase y puede traer
varios mensajes por campo.

### 6.2. Regla de negocio

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Invalid request",
  "status": 400,
  "detail": "Products not found: 999999",
  "traceId": "00-e580...-00"
}
```

Se emite para parámetros de consulta inválidos, productos inexistentes y, como
red de seguridad, para una `DomainException`.

### 6.3. Recurso no encontrado

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Not found",
  "status": 404,
  "detail": "Order with ID 999999 not found",
  "traceId": "00-af7d...-00"
}
```

Un pedido de otro usuario devuelve el mismo `404` con su propio `detail`, sin
revelar que el recurso existe.

### 6.4. Error no controlado

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.1",
  "title": "An error occurred while processing your request.",
  "status": 500,
  "traceId": "00-8c1d...-01"
}
```

No incluye mensaje de la excepción ni traza. El detalle queda en el log del
servidor, a nivel `Error`, con la categoría
`Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware`. El `traceId` de la
respuesta contiene el `TraceId` W3C que la configuración de logging añade al
scope; el logger de consola imprime scopes (`IncludeScopes`) y App Service envía
la consola a Log Analytics. La correlación en un despliegue real sigue pendiente
de validar; ver [ADR-0005](adr/0005-observabilidad.md).

El contrato de `400`, `404` y `500` está fijado por
`tests/EcommerceApi.Tests/ErrorContractTests.cs`: código, `Content-Type`,
`detail` cuando corresponde, presencia de `traceId` y ausencia de mensaje y tipo
de excepción en el `500`.

Regla para el cliente: leer `detail` si existe; en un `500`, conservar el
`traceId` para pedir el log al operador.

## 7. Límites operativos

| Límite | Valor | Dónde |
|---|---|---|
| Peticiones por IP | 120 por minuto, ventana fija, sin cola | `LL.Security` (`AddRemoteIpRateLimiting`) |
| Cuerpo en `POST` | 16 KB | `OrdersController`, `ProductsController` |
| Líneas por pedido | 20 | `Order.MaxLines` |
| Tamaño de página | 100 | `OrderQuery.MaxLimit` |
| Longitud de nombre de producto | 100 | `Product.NameMaxLength` |
| Precio y stock | 0 a 1.000.000 | `Product.MaxPrice`, `Product.MaxStock` |

El rate limit es un control de laboratorio por IP; el `429` incluye `Retry-After`
en segundos y cuerpo vacío. El SLO local se midió el 2026-12-23 en [ADR-0007](adr/0007-rate-limiting.md):
en pruebas de carga de 50 s sobre `GET /health`, con un cliente, se mantienen 120
aceptadas por ventana, sin `5xx`, y todos los `429` llevan `Retry-After` válido;
el umbral de 120/min sigue sin calibrar contra el coste real por endpoint ni un
SLO de producción. Detrás de un proxy inverso todas las peticiones pueden
compartir la misma IP de origen. El límite de cuerpo lo aplica Kestrel: `TestServer` no lo
reproduce, así que `RequestBodyLimitTests` arranca Kestrel en proceso y comprueba
`POST /api/orders` con 16 384 bytes (`201`) y 17 408 (`413`). Además de esa prueba
automática, se validó en local el 2026-11-12 en `POST /api/products` y el
2026-12-23 en `POST /api/orders`: 16 384 bytes pasan y 17 408 devuelven `413`.

## 8. Swagger, health y diagnóstico

- Swagger UI y el documento OpenAPI solo se exponen en `Development`; en
  `Production` no hay endpoint de documentación.
- `GET /health` es anónimo y devuelve `200` con el texto `Healthy`
  (`LL.Hosting`, `MapApiHealthChecks`).
- Cabeceras de seguridad en todas las respuestas: `X-Content-Type-Options`,
  `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy` y
  `Cross-Origin-Resource-Policy: same-origin`
  (`LL.Security`, `UseSecurityHeaders`). La misma llamada apaga `Server` en
  Kestrel, así que las respuestas servidas por Kestrel no identifican el
  servidor web.
- CORS: lista vacía deniega cualquier origen; solo se permite lo declarado en
  `Cors:AllowedOrigins`.

## 9. Flujo completo

```bash
export API_URL="http://localhost:5080"
export TOKEN="<token-de-laboratorio>"

# 1. Crear producto
curl -i -X POST "${API_URL}/api/products" \
  -H "Authorization: Bearer ${TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"name":"Keyboard","price":49.99,"stock":20}'

# 2. Crear pedido
curl -i -X POST "${API_URL}/api/orders" \
  -H "Authorization: Bearer ${TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"productIds":[1]}'

# 3. Listar los pedidos propios
curl -i -H "Authorization: Bearer ${TOKEN}" "${API_URL}/api/orders"

# 4. Leer un pedido propio
curl -i -H "Authorization: Bearer ${TOKEN}" "${API_URL}/api/orders/1"
```

Resultados esperados: `201`, `201`, `200` con `items`, `200`. El paso 1 necesita
un token con `catalog.write`; el paso 2 necesita `orders.write`; los pasos 3 y 4
necesitan `orders.read`. Cada permiso puede viajar como scope en `scp` o como rol
en `roles`, sin implicación entre ellos: un token con solo `orders.write` obtiene
`403` al listar o leer pedidos. Con un token de otro usuario, el paso 4 devuelve
`404`.

## 10. Lo que la API no ofrece

Listado para evitar suposiciones al integrar:

- Versionado de API ni negociación de contenido.
- `PUT`, `PATCH` o `DELETE`: el catálogo solo crea y lee; los pedidos no se modifican.
- Clave de idempotencia en `POST`: repetir la petición crea otro recurso.
- Error por identificadores repetidos: `productIds` se deduplica en silencio.
- Paginación o búsqueda en `/api/products`.
- `ETag`, `If-Match` ni control de concurrencia optimista en HTTP.
- Idempotencia del consumidor expuesta por HTTP: vive en la Function
  (`ProcessedMessages`), no en la API.
- Validación contra un tenant real de Entra ID ni descarga de JWKS en las
  pruebas automáticas: la matriz de permisos y la allowlist `RS256` se probaron en
  local con un emisor y una clave RSA generados. Las pruebas manuales con tenant
  real están en [`azure-ad-tests.md`](azure-ad-tests.md).

## 11. Pruebas manuales

Con la API en marcha y un token de laboratorio ([`azure-ad-tests.md`](azure-ad-tests.md)):

```bash
export API_URL="http://localhost:5080"
export TOKEN="<token-de-laboratorio>"
```

### 11.1. Mass assignment

«Mass assignment» es el intento de colar en la petición campos que solo debe fijar el servidor, como el identificador. El DTO de entrada los ignora:

```bash
curl -i -X POST "${API_URL}/api/products" \
  -H "Authorization: Bearer ${TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"id":999999,"name":"Intento","price":10,"stock":1}'
```

Esperado: `201` con un `id` asignado por el servidor, distinto de `999999`. El
token debe llevar `catalog.write` en `scp` o `roles`; sin él la respuesta es `403`.

### 11.2. BOLA con dos identidades

Con dos tokens de usuarios distintos, ambos con `orders.read` y `orders.write`,
se comprueba que cambiar el identificador no da acceso al pedido de otro:

```bash
# Usuario A crea un pedido
ORDER_ID=$(curl -s -X POST "${API_URL}/api/orders" \
  -H "Authorization: Bearer ${TOKEN_A}" \
  -H "Content-Type: application/json" \
  -d '{"productIds":[1]}' | jq -r '.id')

# Usuario A: 200
curl -i -H "Authorization: Bearer ${TOKEN_A}" "${API_URL}/api/orders/${ORDER_ID}"

# Usuario B: 404
curl -i -H "Authorization: Bearer ${TOKEN_B}" "${API_URL}/api/orders/${ORDER_ID}"
```

### 11.3. Comprobaciones automatizadas

```bash
dotnet test EcommerceApi.sln
```

Las cuatro suites cubren dominio y handlers, regla de dependencias, SQLite y outbox, y contrato HTTP, incluida la validación JWT con `RS256`, el rechazo de `alg:none`/HS256/`alg` manipulado, la matriz de scopes y roles por endpoint y el límite de cuerpo con Kestrel en proceso. El recuento y la cobertura de cada una están en [`capacidades.md`](capacidades.md#1-verificación-en-un-bloque). La suite JWT previa a este lote se ejecutó en CI el 2026-12-23 (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)); la allowlist RS256, la matriz de permisos ampliada y el lote de pedidos están pendientes de CI.

El `413` por cuerpo mayor de 16 KB se comprueba con `RequestBodyLimitTests` usando Kestrel en proceso porque `TestServer` no lo reproduce. Validado el 2026-11-12 en [catálogo](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-12-11-api-body-limit/README.md) y el 2026-12-23 en [pedidos](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-orders-limits/README.md): 16 384 bytes pasan y 17 408 devuelven `413`.
