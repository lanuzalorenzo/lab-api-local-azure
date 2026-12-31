# Capacidades y evidencia

> **Estado:** Parcial (2026-12-28). Matriz normalizada a los cinco estados del workspace, con el alcance entre paréntesis cuando importa (`CI`, `local`, `documento`). Queda por comprobar la validación JWT contra un tenant real, el escaneo DAST activo y con tenant real/JWKS, el hook de secretos opt-in, el despliegue de Service Bus y la capa de pago —red privada, Key Vault y observabilidad—, que sigue en Diseño; OIDC está preparado y no validado. El paso que audita las acciones fijadas a SHA está validado en local el 2026-12-31 y en CI ([run 50852280641](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/50852280641), 2026-12-21); el formato de commits está validado en CI ([run 52127457687](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52127457687), 2026-12-27); el baseline DAST autenticado con 9 operaciones y el límite de cuerpo en pedidos están validados en local el 2026-12-23, sin CI todavía; la línea de auditoría con identidad está validada en local el 2026-12-24, sin CI ni almacén persistente. La cobertura de líneas con umbral del 80 % está medida en local el 2026-12-28 (93,06 % y 166 pruebas correctas) y validada en CI ([run 52366361296](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52366361296), [PR #122](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/122)). El despliegue de la red y de la API en la capa gratuita se registra en la evidencia de la Fase 1; se retiró el 2026-11-28.
> **Ámbito:** qué puede afirmarse sobre este repositorio, con qué se comprueba y qué queda fuera.
> **Evidencia:** `dotnet test`, `tests/coverage/check_coverage.py`, `.github/workflows/devsecops-ci.yml`, `infra/main.bicep`, `scripts/check-infra-names.py`, `scripts/check-workflow-pins.py` y `docs/`.
> **Relacionada con:** [Referencia de la API](api.md), [resumen de estado](../README.md#estado-de-seguridad), [capas gratuitas y de pago](plataforma-gratis-y-pago.md), [ADR](adr/README.md).

Cualquier repositorio puede decir que «hace seguridad». Este documento hace la
pregunta incómoda: de todo lo que este repositorio afirma, qué se puede comprobar
hoy, con qué prueba y qué no está demostrado. Si alguien revisa el repositorio o
pregunta en una entrevista, ¿qué afirmaciones sostiene el código y cuáles no?

Cada fila de la matriz apunta a algo ejecutable; cuando no lo hay, el estado lo
reconoce y no se presenta como validado.

## 1. Verificación en un bloque

```bash
dotnet restore EcommerceApi.sln
dotnet build EcommerceApi.sln -c Release --no-restore
dotnet test EcommerceApi.sln -c Release --no-build --no-restore
dotnet format EcommerceApi.sln --verify-no-changes --no-restore
bicep build infra/main.bicep --outfile /tmp/main.json
bicep build infra/apim.bicep --outfile /tmp/apim.json
bicep build infra/aks.bicep --outfile /tmp/aks.json
bicep build infra/sentinel.bicep --outfile /tmp/sentinel.json
python3 scripts/check-infra-names.py infra
python3 scripts/check-workflow-pins.py .github/workflows
rm -rf /tmp/cobertura && dotnet test EcommerceApi.sln -c Debug --no-restore --collect:"XPlat Code Coverage" --results-directory /tmp/cobertura
python3 tests/coverage/check_coverage.py --reports /tmp/cobertura --threshold 80
python3 -m unittest discover -s tests/coverage -p 'test_*.py'
python3 tests/dast/check_contract.py
python3 -m unittest discover -s tests/dast -p 'test_*.py'
gitleaks detect --source . --redact --verbose --exit-code 2
```

El DAST autenticado se ejecuta aparte, con Docker y la imagen de ZAP fijada por digest:

```bash
DAST_OUTPUT_DIR="$PWD/dast-artifacts" bash scripts/run-dast-authenticated.sh
```

Resultado observado el 2026-12-28:

| Proyecto de pruebas | Casos | Cobertura de qué |
|---|---|---|
| `EcommerceApi.UnitTests` | 54 | Invariantes de dominio y handlers de aplicación |
| `EcommerceApi.Architecture.Tests` | 9 | Regla de dependencias entre capas |
| `EcommerceApi.Infrastructure.Tests` | 13 | SQLite, outbox, rollback, consultas, dispatcher y registro |
| `EcommerceApi.Tests` | 90 | Contrato HTTP, JWT RS256 con emisor local y clave RSA generada, scopes y roles por endpoint, BOLA, CORS, *rate limit* con `Retry-After`, límite de cuerpo con Kestrel en proceso, errores, composición, observabilidad y auditoría por identidad |
| **Total** | **166** | Umbral del 80 % de líneas; 1314/1412 (93,06 %) en local el 2026-12-28 |

La cobertura se mide en `Debug` porque `Directory.Build.props` quita los símbolos en `Release` ([ADR-0008](adr/0008-configuracion-de-compilacion-y-paquetes-centralizada.md)); no sustituye la pasada `Release` de pruebas y formato. `check_coverage.py` fusiona los informes, exige los cinco proyectos de producción, falla ante rutas de producción no reconocidas y excluye expresamente `functions/OrderProcessor`, un adaptador sin proyecto de pruebas propio cuyo caso de uso se mide en `Application` e `Infrastructure`. El gate está en el job `build-and-test` y pasó en CI ([run 52366361296](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52366361296)).

Los recuentos cambian con el código: si actualizas la matriz, ejecuta la
verificación y ajusta la tabla en el mismo lote.

## 2. Matriz de capacidades

### 2.1. Plataforma y contrato HTTP

| Capacidad | Dónde | Cómo se comprueba | Estado |
|---|---|---|---|
| .NET 10 en API, dominio, aplicación, infraestructura y Function | `*.csproj` (`net10.0`) | `dotnet build EcommerceApi.sln -c Release` | Validado (CI) |
| ASP.NET Core Web API con controladores y *host* mínimo | `EcommerceApi/Program.cs` | Swagger en `Development` o `curl` a `/api/products` | Validado (CI) |
| Contrato REST con `201` + `Location`, `404` y validación por DTO | `Controllers/`, `Models/` | `tests/EcommerceApi.Tests` | Validado (CI) |
| Paginación por cursor (*keyset*) con límites y filtro temporal | `OrderQuery`, `SqliteOrderReadModel` | `GetOrders_WithLimit_ReturnsCursorAndNextPage` | Validado (CI) |
| Contrato de error único (`400`, `404`, `500`) | `LL.Hosting` (`AddApiProblemDetails`), controladores y `DomainExceptionHandler` | `ErrorContractTests` (4 casos) | Validado (CI) |
| CORS con denegación por defecto | `LL.Security` (`AddDenyByDefaultCors`) | `AllowedOrigin_ReceivesCorsHeader`, `UnknownOrigin_DoesNotReceiveCorsHeader` | Validado (CI) |
| Cabeceras de seguridad y política de contenido restrictiva | `LL.Security` (`UseSecurityHeaders` con `ContentSecurityPolicy.DenyAll`) y `SecurityHeadersOptions.Headers` con `Cross-Origin-Resource-Policy: same-origin` | `SecurityHeadersTests` (CSP y CORP) | Parcial (CI para las cabeceras previas; CORP local, pendiente de CI) |
| DAST autenticado (baseline ZAP) | `tests/dast/`, `scripts/run-dast-authenticated.sh` y `.github/workflows/dast.yml` | `check_contract.py`, `check_auth_matrix.py` (25 comprobaciones), ZAP `zap-api-scan.py -S` con imagen fijada por digest y `check_zap_coverage.py` (9/9 operaciones `2xx`) | Parcial (local, 2026-12-23): 0 FAIL, 0 WARN y 1 INFO justificado; escaneo activo, tenant real/JWKS y CI pendientes |
| Rate limit global de 120 req/min por IP con `429`, `Retry-After` y cuerpo vacío | `LL.Security` (`AddRemoteIpRateLimiting`) y `PostConfigure`/`OnRejected` en `Program.cs` ([ADR-0007](adr/0007-rate-limiting.md)) | `ExceedingGlobalLimit_ReturnsTooManyRequests` (estado, cabecera y cuerpo); carga con k6 en local el 2026-12-23 y [evidencia del SLO](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-rate-limit-slo/README.md) | Parcial (local: SLO medido; CI de este lote pendiente y umbral sin calibrar en producción) |
| Salud anónima en `/health` | `LL.Hosting` (`MapApiHealthChecks`) | `Health_IsAnonymous_ReturnsHealthy` | Validado (CI) |
| Controles compartidos con versión fijada: `LL.Hosting` `0.1.0`, `LL.Observabilidad` `0.1.1` y `LL.Security` `0.4.0` | [`Directory.Packages.props`](../Directory.Packages.props), [`NuGet.config`](../NuGet.config) | `dotnet restore` desde GitHub Packages en CI | Validado (CI) |
| Credencial de solo lectura para el feed privado `LL.*` | Gestor de secretos local y secreto `LL_PACKAGES_TOKEN` de Dependabot | [`credenciales.md`](credenciales.md); PR #55 generada por Dependabot y fusionada por el flujo automático con los checks en verde | Validado (2026-11-09) |
| Límite de cuerpo de 16 KB en `POST /api/products` y `POST /api/orders` | `[RequestSizeLimit]`; `BadHttpRequestExceptionHandler` conserva el estado | `RequestBodyLimitTests` con Kestrel en proceso (`201` a 16 384 bytes y `413` a 17 408 en pedidos); pruebas locales contra Kestrel y [evidencia de pedidos](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-orders-limits/README.md) y [de catálogo](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-12-11-api-body-limit/README.md) | Parcial (local: ambos endpoints medidos; CI pendiente) |

El contrato completo, incluido el formato de error, está en
[docs/api.md](api.md).

### 2.2. Seguridad

| Capacidad | Dónde | Cómo se comprueba | Estado |
|---|---|---|---|
| Validación JWT: firma, `iss`, `aud`, `exp`, *clock skew* y allowlist `RS256` | `LL.Security` (`AddHardenedJwtBearer` en la API y `LocalJwtIssuer` en las pruebas) y `PostConfigure<JwtBearerOptions>` en `Program.cs` | `JwtBearerTests` en local con pipeline real de `JwtBearer`, clave RSA generada y emisor local: token RS256 válido `200` y rechazo de ausente, malformado, firma ajena, otro tenant, audiencia incorrecta, expirado, `alg:none`, HS256 y `alg` manipulado; la suite JWT previa a este lote entró por el paso compartido `lanuzalorenzo/core/actions/dotnet@v1.12` y se ejecutó en CI el 2026-12-23 (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)). La allowlist RS256, el rechazo de algoritmos y la matriz de scopes/roles se añadieron después y están pendientes de CI. El JWKS y un token reales de Entra ID siguen en [azure-ad-tests.md](azure-ad-tests.md) | Parcial (CI para la suite JWT previa; allowlist, scopes/roles y rechazo de algoritmos en local, tenant real sin ejecutar) |
| Autorización por scope o rol por endpoint (BFLA) | `ApiScopes`, `ApiAuthorizationPolicies`, controladores y `MapMcp`; `AddPermissionPolicies` conserva `permission:catalog.write` para roles | `JwtBearerTests`: `403` sin permiso o con otro y `200`/`201` con scope o rol para catálogo (`catalog.read`/`catalog.write`), pedidos (`orders.read`/`orders.write`), SSE y MCP (`mcp.read`), sin implicación entre permisos; `ProductsEndpointsTests`, `OrdersEndpointsTests`, `OrderEventsEndpointsTests` y `McpToolsTests` usan `X-Test-Role`/`X-Test-Scope` explícitos | Parcial (local, 2026-12-23; CI, tenant real y matriz contra Entra ID sin ejecutar) |
| Autorización por propietario (BOLA/IDOR) | `OrdersController`, `GetOrderByIdHandler` | `UserCannotReadAnotherUsersOrder` y `CreateOrder_ReturnsOnlyOwnOrders` | Validado (CI) |
| `404` en lugar de `403` para pedidos ajenos | `OrdersController.GetOrderById` | La misma prueba | Validado (CI) |
| Auditoría de peticiones por identidad y correlación | `AuditLogMiddleware`, `ClaimsPrincipalExtensions` y `Program.cs`; [ADR-0005](adr/0005-observabilidad.md) | `AuditLogTests` (9 casos: 200 con identidad y `traceId`, 401 anónimo, 403 autenticado, token JWT real, saneo, `desconocido`, truncado a 128, error tratado `400` y cuerpo sobredimensionado `413` en Kestrel) y `ClaimsPrincipalExtensionsTests` (3 casos), en local el 2026-12-24; el estado es el final y un `429` del *rate limiter* no llega a la línea; los logs no están centralizados ni firmados | Parcial (local; CI y almacén inmutable pendientes) |
| DTOs de entrada contra *mass assignment* | `Models/Create*Request.cs` | Revisión de código; `Id` no es asignable | Validado (CI) |
| Sin cabecera `Server` (huella del servidor web) | `LL.Security`, dentro de `UseSecurityHeaders` | `ServerHeaderTests` fija la opción; job `container-security`: `scripts/check-server-header.sh` contra el contenedor | Validado (CI, 2026-11-09) |
| Escaneo de secretos sobre historial completo | Acción `gitleaks` de [`core`](https://github.com/lanuzalorenzo/core), en el job `secret-scanning` de `.github/workflows/devsecops-ci.yml` | Ejecución en GitHub Actions | Validado (CI) |
| Acciones de terceros fijadas a SHA completo | `.github/workflows/*.yml` y `scripts/check-workflow-pins.py` | Paso del job `build-and-test`; comprobación local del 2026-12-31 con 35 referencias, 25 por SHA, 10 propias y 0 hallazgos (incluye `deploy-oidc.yml`, `dast.yml` y `devsecops-ci.yml`); en CI, 29 referencias en el [run 50852280641](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/50852280641) (2026-12-21) | Validado (CI; local actualizado) |
| Aviso de secretos antes del commit (hook local) | `scripts/hooks/pre-commit` | `scripts/install-git-hooks.sh --check` (instalación y versión) y `gitleaks git --staged` sobre un cambio preparado | Parcial: opt-in por clon, no lo impone la plataforma |
| SAST con CodeQL (`security-extended`) | Workflow, job `sast` | Ejecución en GitHub Actions | Validado (CI) |
| SCA con Trivy, bloqueante en `CRITICAL`/`HIGH` | Workflow, job `sca` | Ejecución en GitHub Actions | Validado (CI) |
| Escaneo de imagen y verificación de usuario no-root | Workflow, job `container-security` | `docker run --entrypoint id ... -u` distinto de `0` | Validado (CI) |
| Threat model STRIDE y OWASP API Top 10 | [threat-model-appsec.md](threat-model-appsec.md) | Revisión del documento | Validado (documento) |

La mayoría de las pruebas de integración sustituyen el esquema por
`TestAuthHandler` para fijar el usuario y, cuando aplica, el rol o el scope con
`X-Test-Role` y `X-Test-Scope` explícitos (nada se concede por defecto). La
suite `JwtBearerTests` usa el pipeline real de `JwtBearer` con un emisor RSA
local de clave generada para RS256 y el `LocalJwtIssuer` de `LL.Security` para
el caso HS256 rechazado: en local demuestra firma,
`iss`, `aud`, vigencia, allowlist RS256 y la matriz de scopes y roles, pero no la
federación con Entra ID ni la descarga de JWKS. `AuditLogTests` usa el mismo
pipeline real con un token RS256 para comprobar que la línea `AUDIT` registra la
identidad del token sin copiar el token. Entra en el pipeline por el paso
compartido `lanuzalorenzo/core/actions/dotnet@v1.13`, que ejecuta
`dotnet test EcommerceApi.sln`; la ampliación de este lote está pendiente de un
run en CI. Ese límite se mantiene en `Parcial` y en el threat model como
*Information Disclosure* pendiente del tenant real.

### 2.3. Arquitectura

| Capacidad | Dónde | Cómo se comprueba | Estado |
|---|---|---|---|
| Arquitectura por capas con dependencias en una sola dirección | `Domain` ← `Application` ← `Infrastructure` ← host | `LayerDependencyTests` (9 casos) | Parcial (local, 2026-12-27; CI del lote pendiente) |
| Inversión de dependencias con puertos y adaptadores | Interfaces en `Application/Abstractions`, adaptadores en `Infrastructure` | Pruebas de arquitectura y de infraestructura | Validado (CI) |
| DDD táctico: agregados, *value objects*, invariantes y evento de dominio | `Domain/Orders`, `Domain/Products`, `Money` | `OrderTests`, `ProductTests`, `MoneyTests` | Validado (CI) |
| CQRS ligero solo en pedidos | `Application/Orders`, [ADR-0003](adr/0003-cqrs-ligero-en-pedidos.md) | `CreateOrderHandlerTests`, `OrderQueryHandlerTests` | Validado (CI) |
| Monolito modular con criterios de extracción escritos | [ADR-0001](adr/0001-monolito-modular-vs-microservicios.md) | Revisión del documento | Validado (decisión) |

### 2.4. Datos y mensajería

| Capacidad | Dónde | Cómo se comprueba | Estado |
|---|---|---|---|
| Persistencia transaccional sobre SQLite | `SqliteUnitOfWork`, `SqliteSession` | `EcommerceApi.Infrastructure.Tests` | Validado (local, laboratorio) |
| Importes en céntimos enteros | `Money`, `MoneyCents` | `MoneyTests`, pruebas de infraestructura | Validado (CI) |
| Outbox transaccional: pedido y mensaje en la misma transacción | `SqliteOrderRepository`, `SqliteOutboxStore` | `SqliteOutboxTests` (rollback incluido) | Validado (CI) |
| Reintentos y *dead-letter* tras 5 fallos | `OutboxPublisher` | `SqliteOutboxTests` | Validado (CI) |
| Contrato versionado `OrderCreatedV1` | `EcommerceApi.Contracts` | Compilación compartida por API y Function | Validado (CI) |
| Consumidor idempotente por `messageId` | `ProcessOrderHandler`, `ProcessedMessages` | `ProcessOrderHandlerTests` | Validado (local) |
| Publicación en Service Bus | `ServiceBusEventPublisher` | Humo contra el emulador local, 2026-11-14 ([ADR-0009](adr/0009-como-se-prueba-la-mensajeria-en-local.md)) | Parcial (emulador, sin namespace real) |
| Function de Service Bus | `functions/OrderProcessor` | `dotnet build`; sin despliegue | Diseño |

### 2.5. Entrega y operación

| Capacidad | Dónde | Cómo se comprueba | Estado |
|---|---|---|---|
| Artefacto de publicación sin PDB | `Directory.Build.props` (`DebugType=none` y `DebugSymbols=false` en `Release`) | `dotnet publish` + `find -name '*.pdb'`; [evidencia](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-12-05-api-binary/README.md) | Validado (local, 2026-11-12) |
| Suite xUnit en cuatro proyectos | `tests/` | `dotnet test EcommerceApi.sln` | Validado (CI) |
| Cobertura de líneas con umbral del 80 % | `tests/coverage/check_coverage.py` y `.github/workflows/devsecops-ci.yml` | `dotnet test EcommerceApi.sln -c Debug --collect:"XPlat Code Coverage"` + `check_coverage.py --threshold 80`; unittest de `tests/coverage` | Validado (local y CI, 2026-12-28: 1314/1412 líneas, 93,06 %; gate en `build-and-test`, [run 52366361296](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52366361296), [PR #122](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/122)) |
| Fakes propios en lugar de framework de *mocking* | `tests/EcommerceApi.UnitTests/Fakes/InMemoryFakes.cs` | Revisión de código | Validado (CI) |
| Verificación de formato en CI | Workflow, job `build-and-test` | `dotnet format --verify-no-changes` | Validado (CI) |
| Pipeline con 7 jobs en `devsecops-ci.yml` (build, secretos, SAST, SCA, contenedor, IaC y revisión de dependencias) y `Commit format` aparte: ocho checks obligatorios en el ruleset | `.github/workflows/devsecops-ci.yml` y `.github/workflows/commit-format.yml` | Ejecución en Actions | Validado (CI) |
| Formato de commits en PR y push a `main` | `.github/workflows/commit-format.yml` con `core/actions/commit-format@v1.13` | Job `Commit format` en verde en `main` el 2026-12-27 ([run 52127457687](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52127457687)) | Validado (CI) |
| Imagen firmada con cosign keyless | `.github/workflows/container-publish.yml`, job `sign` | `cosign sign` y `cosign verify` en el mismo job | Validado (CI, 2026-11-12) |
| SBOM atestado y ligado al digest | `.github/workflows/container-publish.yml`, job `sign` | `cosign attest --type cyclonedx` y `cosign verify-attestation` | Validado (CI, 2026-11-12) |
| Imagen multi-stage con usuario no privilegiado | `Dockerfile` (`USER $APP_UID`) | Job `container-security` | Validado (CI) |
| IaC Bicep con VNet, NSG, Key Vault, Private Endpoints y diagnóstico | `infra/main.bicep` | `bicep build` + Trivy config + `scripts/check-infra-names.py` en el [run 45468481809](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45468481809) | Validado (CI; red de la capa sin coste desplegada el 2026-11-26 y retirada el 2026-11-28; la API gratuita se desplegó aparte por CLI y se retiró en la misma ventana; la capa de servicios sigue sin desplegar) |
| API Management opt-in (JWT, límite de peticiones y colección de Defender) | `infra/apim.bicep` y [runbook](runbooks/apim.md) | Job de IaC compila y escanea las cuatro plantillas con Trivy; `bicep lint` + `check-infra-names.py` + PSRule + Trivy config local sin `.trivyignore`, 2026-12-14; sin desplegar | Runbook preparado (validación estática) |
| AKS y ACR opt-in | `infra/aks.bicep` y [runbook](runbooks/aks-acr.md) | Job de IaC compila y escanea las cuatro plantillas con Trivy; `bicep lint` + `check-infra-names.py` + Trivy config local, 2026-12-14; sin desplegar | Runbook preparado (validación estática) |
| Sentinel opt-in (workspace, ingesta y reglas KQL) | `infra/sentinel.bicep` y [runbook](runbooks/sentinel.md) | Job de IaC compila y escanea las cuatro plantillas con Trivy; `bicep lint` + `check-infra-names.py` + Trivy config local, 2026-12-14; sin desplegar ni inscribir Sentinel | Runbook preparado (validación estática) |
| Defender for APIs y Defender for Containers sobre las capas opt-in | [Runbook de APIs](runbooks/defender-for-apis.md) y [runbook de contenedores](runbooks/defender-for-containers.md) | Validación documental: enlaces y comandos revisados; la plantilla de APIM declara la colección de APIs y la de AKS/ACR no activa el plan; sin desplegar | Runbook preparado (validación documental) |
| Tokens reales de Entra ID para el módulo 11 | [Runbook de tokens](runbooks/tokens-entra-id.md) | Validación documental del registro de aplicación, permisos, obtención de tokens, BOLA y limpieza; sin tenant ni credenciales ejecutadas | Runbook preparado (validación documental) |
| Despliegue en Azure | `infra/main.bicep` (red) y Container Apps por CLI (API) | Red y API desplegadas en la capa gratuita el 2026-11-26 y retiradas el 2026-11-28; la capa de servicios no se ha desplegado | Parcial (red y API desplegadas en capa gratuita y retiradas; capa de servicios sin desplegar) |
| OIDC de GitHub Actions a Azure | `.github/workflows/deploy-oidc.yml` y [runbook](runbooks/despliegue-oidc.md) | Job de IaC compila `main.bicep`; `check-workflow-pins.py` audita el workflow; validación estática local del 2026-12-25, sin identidad federada ni ejecución en Azure | Runbook preparado (validación estática; preparado y no validado) |
| Captura persistente de logs | `Microsoft.Web/sites/config` (`logs`) + diagnóstico a Log Analytics | `bicep build` (incluye linter); ver [ADR-0005](adr/0005-observabilidad.md) | Diseño (validación estática) |
| Telemetría de aplicación | `AddApplicationInsightsTelemetry()` condicionado a la cadena | `ObservabilityTests` | Parcial (código, sin despliegue) |
| Registro de eventos sin la carga | `LL.Observabilidad` (`RegistroDeEventos`) e `ILogger<OutboxPublisher>` para el *dead-letter*; [ADR-0005](adr/0005-observabilidad.md) | `OutboxObservabilityTests` (3 casos: publicado, fallido y muerto) | Parcial (local) |

## 3. Lo que este repositorio no demuestra

Lista deliberada. Sirve para no arrastrar afirmaciones que el código no sostiene.

| Afirmación | Por qué no |
|---|---|
| Microservicios | Es un monolito modular con un segundo desplegable asíncrono; [ADR-0001](adr/0001-monolito-modular-vs-microservicios.md) rechaza partir por defecto |
| Entity Framework Core | La persistencia usa `Microsoft.Data.Sqlite` con SQL explícito |
| Moq | No hay referencias a Moq; se usan fakes escritos a mano |
| SonarQube | El análisis estático es CodeQL, no SonarQube |
| Feature Flags | No existe infraestructura de *feature flags* en el código |
| Event Hubs | El único servicio de mensajería previsto es Service Bus |
| PKCE implementado | El flujo lo ejecuta el cliente; aquí solo se documenta y se valida el token resultante |
| Azure desplegado | La red (VNet, NSG y subredes) y la API en Container Apps por CLI se desplegaron en la capa gratuita el 2026-11-26 y se retiraron el 2026-11-28; la capa de servicios se compila y escanea en CI y las plantillas opt-in de APIM, AKS/ACR y Sentinel se compilan, escanean y validan localmente, pero no se han aplicado |
| OIDC de CI a Azure activo | Preparado y no validado: hay workflow manual y runbook, pero no hay identidad federada creada ni ejecución en Azure |
| Alta disponibilidad, SLA o tráfico elevado | SQLite, una instancia y solo una prueba puntual de carga, no tráfico elevado |
| Cobertura de la Function `OrderProcessor` | `functions/OrderProcessor` queda fuera del umbral expresamente: es un adaptador de transporte sin proyecto de pruebas propio; su caso de uso se mide en `EcommerceApi.Application` e `EcommerceApi.Infrastructure` |
| DAST activo y pentest de producción | El baseline ZAP autenticado se ejecuta en local con tokens RS256 sintéticos en `Testing`; no lanza escaneo activo, no valida JWKS reales ni sustituye una prueba de penetración |
| Validación de dominio ejercitada por HTTP | `DataAnnotations` y la deduplicación del caso de uso la cubren antes; `DomainExceptionHandler` actúa como red de seguridad y no tiene prueba de integración |

## 4. Cómo formular una afirmación defendible

| En lugar de | Escribe |
|---|---|
| «Implementé microservicios con Service Bus» | «Implementé un monolito modular con outbox transaccional sobre SQLite, reintentos y *dead-letter*, y un consumidor idempotente; el adaptador de Service Bus está escrito y no desplegado» |
| «Arquitectura en Azure» | «Desplegué la red de la plantilla Bicep y ejecuté la API en Container Apps; la capa privada —Key Vault, Private Endpoints, App Service— sigue en Diseño» |
| «Clean Architecture» | «Arquitectura por capas con inversión de dependencias, verificada con pruebas que fallan si se rompe la dirección» |
| «Alta cobertura de tests» | «166 pruebas en cuatro proyectos: dominio, aplicación, arquitectura, infraestructura e integración HTTP, incluida la validación JWT RS256 con emisor local, la autorización por scopes y roles, la línea de auditoría con identidad y el límite de cuerpo con Kestrel; 93,06 % de líneas (1314/1412) en local el 2026-12-28 con umbral del 80 % en CI, verde en el [run 52366361296](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52366361296)» |
| «API segura» | «Validación JWT con `JwtBearer` y allowlist RS256, autorización por propietario con `404` anti-enumeración, scopes y roles por endpoint (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`), CORS denegado por defecto y *rate limiting* de laboratorio» |

La forma general: **verbo + artefacto + límite**. Si falta el límite, la frase
suena a folleto y no se sostiene en una pregunta de seguimiento.

## 5. Preguntas que este repositorio permite responder

1. **¿Por qué paginación por cursor y no `offset`?** Porque el cursor es el `id`
   del último elemento: insertar pedidos no desplaza páginas ya leídas y la
   consulta usa el índice. Ver [persistence.md](persistence.md).
2. **¿Por qué `404` y no `403` cuando el pedido es de otro usuario?** Para no
   confirmar que el recurso existe; `403` facilitaría la enumeración de objetos.
3. **¿Por qué outbox y no publicar dentro del handler?** Porque el pedido y el
   mensaje deben confirmarse en la misma transacción; si el *broker* falla, el
   mensaje queda pendiente en lugar de perderse.
4. **¿Por qué importes en céntimos?** Para evitar deriva de coma flotante en
   totales y comparaciones; `Money` redondea una sola vez al construir.
5. **¿Por qué CQRS solo en pedidos?** Porque el catálogo es CRUD y separar
   modelos ahí solo añade mapeo. Ver [ADR-0003](adr/0003-cqrs-ligero-en-pedidos.md).
6. **¿Cómo evitas que las capas se mezclen?** Con pruebas de arquitectura que
   inspeccionan referencias entre ensamblados, no con revisión manual.
7. **¿Qué no llevarías a producción tal cual?** SQLite sin *backups*, *rate
   limit* por IP detrás de un proxy, telemetría sin validar en un despliegue real
   y una sola instancia.

## 6. Mantenimiento

- Esta matriz guarda el detalle y la evidencia de cada control; el estado se declara en [`AGENTS.md` §Línea base](../AGENTS.md#línea-base) y el [resumen del README](../README.md#estado-de-seguridad) no lo sustituye.
- Si una capacidad cambia de estado, actualiza la matriz y el resumen del README en el mismo lote.
- No añadas una fila sin una comprobación asociada. Si no existe, escribe `Diseño` o `Pendiente` y explica qué falta.
