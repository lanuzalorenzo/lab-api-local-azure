# Guía para agentes: EcommerceApi

API empresarial en .NET 10 y banco de pruebas del portfolio público. Este archivo cubre el código, la seguridad y la verificación del repositorio.

## Papel en el conjunto

Este repositorio estrena lo que después se aplica en otro sitio: una versión nueva de `LL.Security` o `LL.Hosting`, un patrón de infraestructura o un diseño asíncrono se prueban aquí antes de salir de aquí. Su CI en verde es lo que autoriza el traslado.

- Es la carga sobre la que se tomaron las evidencias de los módulos de infraestructura, red y mensajería.
- No guarda datos personales: el conjunto es sintético y un experimento se puede romper sin coste.
- Un control que solo viva aquí no se presenta como capacidad de la aplicación principal.
- No se archiva mientras la aplicación principal no tenga infraestructura y despliegue propios: hoy cubre lo que a ella le falta.

## Arquitectura

- Desacoplada: `Domain` y `Contracts` sin dependencias, `Application` depende de `Domain` y `Contracts`, `Infrastructure` de `Application`, `Domain` y `Contracts` y el host compone todo. Verificado en `tests/EcommerceApi.Architecture.Tests`; no debilites esa separación.
- Toda decisión estructural se documenta como ADR en `docs/adr/`.
- `Directory.Build.props` fija la configuración común de compilación y `Directory.Packages.props` la única versión de cada paquete; los `.csproj` no repiten `Nullable`, `ImplicitUsings` ni `Version`. Ver [ADR-0008](docs/adr/0008-configuracion-de-compilacion-y-paquetes-centralizada.md).
- La versión de .NET, las actualizaciones mayores y las dependencias directas y transitivas siguen la [política de plataforma](https://github.com/lanuzalorenzo/core/blob/main/docs/versiones-y-dependencias.md): LTS, mayores de la familia bloqueados y pin de transitivas en el centro.
- `global.json` fija el SDK en un mínimo —hoy 10.0.115, `rollForward: latestFeature`—: un `10.0.x` igual o posterior compila, otra rama mayor se detiene. El protocolo de cambio de versión está en [ADR-0010](docs/adr/0010-plataforma-dotnet-y-ciclo-de-vida.md).
- `functions/` contiene el procesador de pedidos; los diseños de plataforma están en `docs/app-service.md`, `docs/functions.md` y `docs/ai-integration.md`. Si un cambio los contradice, actualiza el documento en el mismo lote.
- `infra/main.bicep` es la infraestructura; sin recursos públicos por defecto y con el parámetro `desplegarServiciosDePago` —por defecto `false`— que despliega solo la red y deja fuera la capa de servicios ([ADR-0012](docs/adr/0012-despliegue-por-capas-de-coste.md)). API Management, AKS/ACR y Sentinel viven en plantillas opt-in separadas (`infra/apim.bicep`, `infra/aks.bicep` e `infra/sentinel.bicep`), con sus runbooks en `docs/runbooks/`, para no encarecer el despliegue por defecto ([ADR-0014](docs/adr/0014-apim-optin-sku-developer.md)). Los nombres de recurso salen de la función `resourceName` —tipo, carga, entorno y región, con las abreviaturas del CAF—, salvo los que fija la plataforma (`logs`, las zonas DNS privadas y `policy` de las políticas de APIM); el nombre de ACR omite los guiones porque el registro no los admite, sin salir de `resourceName` ([ADR-0011](docs/adr/0011-nombres-de-recurso-caf.md) y [ADR-0015](docs/adr/0015-aks-acr-optin-y-nombre-de-acr.md)). El CI rechaza un nombre escrito a mano con `scripts/check-infra-names.py`.

## Código

Se aplica la guía pública [Convenciones de código](https://github.com/lanuzalorenzo/shared-dotnet/blob/main/docs/convenciones-de-codigo.md):

- **DDD pragmático:** invariantes en `Domain`, casos de uso y puertos en `Application`, adaptadores en `Infrastructure`, composición en el host; sin MediatR, AutoMapper, CQRS genérico ni repositorio genérico sin ADR. La separación de capas y los patrones están en los [ADR 0002](docs/adr/0002-capas-y-regla-de-dependencias.md), [0003](docs/adr/0003-cqrs-ligero-en-pedidos.md) y [0017](docs/adr/0017-reglas-de-validacion-como-estrategias.md) y en [`patrones-diseno.md`](docs/patrones-diseno.md); las pruebas de arquitectura bloquean las dependencias prohibidas.
- **SOLID:** una responsabilidad por clase, dependencias por constructor, interfaces pequeñas del consumidor, composición frente a herencia, sin service locator ni estado estático mutable; opciones tipadas validadas al arrancar.
- **TDD y pruebas:** todo cambio de comportamiento empieza con una prueba que falla por la razón esperada; rojo-verde-refactor. Dominio y aplicación con dobles, sin red, reloj real ni esperas; infraestructura con base de prueba y fixtures sintéticos; contrato y arquitectura con pruebas propias. Un control nuevo entra con su prueba y no se debilita una prueba para que pase el código.
- **Código limpio y errores:** nombres que dicen intención; funciones pequeñas, retorno temprano, sin código muerto ni comentado; comentar el porqué; sin abstracción especulativa ni duplicación de reglas o validaciones; el borde valida y devuelve ProblemDetails; excepciones solo para invariantes rotas; no capturar `Exception` genérica ni tragar errores.
- **Configuración centralizada:** `Directory.Build.props` fija la compilación común (`Nullable`, `ImplicitUsings`, `TreatWarningsAsErrors`, `AnalysisLevel` `latest-recommended`, `EnforceCodeStyleInBuild`, `NuGetAudit` en modo `all` con `NU1901`–`NU1904` como errores) y `Directory.Packages.props` la única versión de cada paquete con `ManagePackageVersionsCentrally` y `CentralPackageTransitivePinningEnabled` en `true`. Los `.csproj` no repiten esas propiedades ni llevan `Version`; `.editorconfig` solo desactiva un analizador con motivo escrito.

## Seguridad

- Security by Design y OWASP API Security Top 10.
- No elimines ni debilites la validación criptográfica JWT/JWKS: la aplica `LL.Security` (`AddHardenedJwtBearer`) y `Program.cs` aporta emisor y audiencia y fija la allowlist `RS256` (`ValidAlgorithms`) con firma, emisor, audiencia y vigencia activas.
- Los controles de plataforma se consumen por la versión publicada de `LL.Security`, `LL.Hosting` y `LL.Observabilidad`, fijada en `Directory.Packages.props`. Una versión nueva entra por su PR y su CI; no se copia el código de otro consumidor.
- CORS con denegación por defecto y orígenes explícitos.
- Cabeceras de seguridad y política de contenido restrictiva desde `LL.Security`: la API devuelve JSON y no carga ni incrusta nada. Servir HTML o un recurso externo exige cambiar la política, no copiar el middleware.
- Dockerfile con usuario no privilegiado (`USER $APP_UID`).
- Las acciones de terceros de los workflows se fijan a un SHA completo de 40 hex; las acciones propias `lanuzalorenzo/core` usan etiqueta de versión y las rutas locales no salen del repositorio. `scripts/check-workflow-pins.py` lo comprueba en el job de compilación y en la verificación local.
- Sin secretos ni cadenas reales en el código: `appsettings.Development.json` (ignorado), user-secrets o variables de entorno.
- Pruebas de integración en `tests/EcommerceApi.Tests` para cualquier cambio de comportamiento.

## Línea base

Los identificadores y el criterio son los de [`shared-dotnet/docs/linea-base.md`](https://github.com/lanuzalorenzo/shared-dotnet/blob/main/docs/linea-base.md). Esta sección es la declaración canónica del estado: traduce a los cinco estados lo que documentan `docs/capacidades.md` y el pipeline, y no añade controles fuera de su alcance. `README.md` y `docs/capacidades.md` usan ya los cinco estados con el alcance entre paréntesis —`Validado (CI)`, `Validado (local)`, `Parcial (…)`, `Diseño (validación estática)`—, que no crean estados nuevos. Esta tabla manda si una fila discrepa.

| Id | Estado | Evidencia |
|---|---|---|
| `auth` | Parcial | `AddHardenedJwtBearer` en `Program.cs` y `PostConfigure<JwtBearerOptions>` con `ValidAlgorithms = [RS256]`, firma, emisor, audiencia y vigencia activas; `JwtBearerTests` prueba en local con emisor RSA de clave generada sin red ni JWKS el token RS256 válido y el rechazo de ausente, malformado, firma ajena, otro tenant, audiencia incorrecta, expirado, `alg:none`, HS256 y `alg` manipulado, además de la allowlist de opciones. En `Testing`, `TestingJwt:PublicKeyPem` sustituye solo la fuente de clave para pruebas y DAST; `Production_IgnoresTestingJwtKeyOverride` verifica que `Production` ignora esa variable. La suite JWT previa a este lote entró por el pipeline compartido de .NET y está validada en CI (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746), 2026-12-23); la allowlist RS256 y la matriz de scopes/roles de este lote solo se han ejecutado en local, pendientes de CI. La validación contra un tenant real y sus claves JWKS queda fuera del CI ([`azure-ad-tests.md`](docs/azure-ad-tests.md)). |
| `permisos` | Parcial | `ApiAuthorizationPolicies` registra una política por permiso que acepta el valor exacto en `scp`/`scope` o como rol en `roles`/`ClaimTypes.Role`; `ApiScopes` y los controladores aplican `catalog.read` en `GET /api/products` y `/api/products/{id}`, `catalog.write` en `POST /api/products`, `orders.read` en `GET /api/orders`, `/api/orders/{id}` y SSE `/api/pedidos/{id}/eventos`, `orders.write` en `POST /api/orders` y `mcp.read` en `/mcp`. `JwtBearerTests` prueba en local `403` sin permiso o con otro y `200`/`201` con scope o rol, sin implicación entre permisos; `ProductsEndpointsTests`, `OrdersEndpointsTests`, `OrderEventsEndpointsTests` y `McpToolsTests` usan `X-Test-Role`/`X-Test-Scope` explícitos. CI y tenant real quedan pendientes; `AddPermissionPolicies` sigue registrando la política de rol `permission:catalog.write`. |
| `cors` | Validado | `AddDenyByDefaultCors` y `UseCors("ApiCors")`; `CorsTests` con origen permitido y ajeno en el CI del 2026-11-24 ([run 45411139036](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45411139036)). |
| `cabeceras` | Parcial | `UseSecurityHeaders` y `SecurityHeadersOptions.Headers` con `Cross-Origin-Resource-Policy: same-origin` añadida el 2026-12-23; `SecurityHeadersTests` verifica CSP y CORP, `ServerHeaderTests` la opción de Kestrel y la batería del paquete cubre el resto (`LL.Security.Tests/SecurityHeadersTests`). Las cabeceras previas se validaron contra el contenedor en el [run 42685834576](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/42685834576) (2026-11-09); CORP solo se ha validado en local, pendiente de CI. |
| `dast` | Parcial | `.github/workflows/dast.yml`, `scripts/run-dast-authenticated.sh` y `tests/dast/` (`openapi.json`, `zap-rules.conf`, `mint_rs256_token.py`, `check_contract.py`, `check_auth_matrix.py`, `check_zap_coverage.py`). En local el 2026-12-23: baseline ZAP autenticado sobre 9 operaciones con `JwtBearer` real y clave RSA efímera en `Testing`; 25/25 comprobaciones `401`/`403`/`2xx`, 0 FAIL, 0 WARN, 1 INFO justificado (`100001`) y 9/9 operaciones con `2xx`. Escaneo activo, tenant real/JWKS y CI de este lote pendientes; el workflow no es aún check obligatorio. |
| `auditoria` | Parcial | `AuditLogMiddleware`, entre `UseAuthentication` y `UseAuthorization`, escribe al completar la respuesta `AUDIT method= path= status= user= traceId=` con el estado final tras los manejadores de excepciones (incluidos `400`/`413`) por petición que supera el *rate limiter*; la identidad sale de `ClaimsPrincipalExtensions` (`NameIdentifier`, `oid`, `sub`) compartida con controladores y MCP, con `anonimo` sin autenticar y `desconocido` sin identificador; un `429` del *rate limiter* no se audita porque `UseRateLimiter` actúa antes de autenticar; `AuditLogTests` (9 casos, incluido token JWT real, 401/403, `desconocido`, truncado/saneo y estados finales) y `ClaimsPrincipalExtensionsTests` lo validan en local y no registra cabeceras, query string, cuerpo ni token. Los logs no están centralizados, firmados ni son un almacén inmutable; CI de este lote pendiente ([ADR-0005](docs/adr/0005-observabilidad.md)). |
| `csp` | Validado | `ContentSecurityPolicy.DenyAll()`; `SecurityHeadersTests` compara la cabecera. |
| `limite` | Parcial | `AddRemoteIpRateLimiting` y `UseRateLimiter()`; `429` con `Retry-After` y cuerpo vacío mediante `PostConfigure`/`OnRejected` en `Program.cs`; `RateLimitTests` comprueba estado, cabecera y cuerpo; SLO local escrito en [ADR-0007](docs/adr/0007-rate-limiting.md) y medido en local el 2026-12-23 con carga de 10 y 50 peticiones/s sin `5xx`; CI de este lote pendiente y umbral de 120/min sin calibrar en producción. |
| `problemdetails` | Validado | `AddApiProblemDetails` y `UseApiProblemDetails`; cuatro casos en `ErrorContractTests` con `application/problem+json`. |
| `salud` | Validado | `AddApiHealthChecks` y `MapApiHealthChecks`; `/health` anónimo en `HealthEndpointTests` y cuerpo `Healthy` sin detalle en la prueba del paquete (`LL.Hosting.Tests/HealthChecksTests`). |
| `permisos-workflow` | Validado | `contents: read` global y en los jobs que lo declaran; `security-events: write` en SAST, SCA, contenedor e IaC; [run 45411139036](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45411139036) (2026-11-24). |
| `secretos` | Validado | Gitleaks en cada push a `main` y en cada PR (`.github/workflows/devsecops-ci.yml`, job `secret-scanning`); el hook local sigue `Parcial` porque es opt-in en cada clon. |
| `formato-commits` | Validado | `.github/workflows/commit-format.yml` llama a `core/actions/commit-format@v1.12` y el ruleset exige `Commit format`; el hook local `commit-msg` se instala con `scripts/install-git-hooks.sh` y se comprueba con `--check`; `Commit format` en verde en `main` ([run 52127457687](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52127457687), 2026-12-27). |
| `sast` | Validado | job `sast` con CodeQL `security-extended`; 0 alertas abiertas de Code Scanning y [run 45411139036](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45411139036) en verde (2026-11-24). |
| `sca` | Validado | job `sca` con Trivy, bloqueante en `HIGH` y `CRITICAL` con corrección disponible; [run 45411139036](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45411139036) (2026-11-24). |
| `contenedor` | Validado | `Dockerfile` con `USER $APP_UID`; el CI comprueba que el UID no es 0 y escanea la imagen; [run 45411139036](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45411139036) (2026-11-24). |
| `dependabot` | Validado | `.github/dependabot.yml` y `dependabot-auto-merge.yml` para parche y menor; [PR #55](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/55) fusionada por el flujo. |
| `acciones-fijadas` | Validado | `scripts/check-workflow-pins.py`: 33 referencias, 24 por SHA, 9 propias por etiqueta y 0 hallazgos en local el 2026-12-25 (incluye `deploy-oidc.yml` y `dast.yml`); paso de `build-and-test` en CI en verde con 29 referencias ([run 50852280641](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/50852280641), 2026-12-21) y siete checks obligatorios en verde en la [PR #106](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/106) (ocho desde la incorporación de `Commit format`). |
| `main` | Validado | ruleset `main` con pull request y ocho checks; sin revisor humano porque un solo mantenedor no puede aprobar su PR; [`repo-governance.md`](docs/repo-governance.md). |
| `cobertura` | Parcial | `tests/coverage/check_coverage.py` fusiona los informes Cobertura, exige datos de los cinco proyectos de producción, falla ante rutas de producción no reconocidas y aplica un umbral del 80 % de líneas; excluye `functions/OrderProcessor` por ser un adaptador sin proyecto de pruebas propio. En local el 2026-12-28: `dotnet test EcommerceApi.sln -c Debug --no-restore --collect:"XPlat Code Coverage" --results-directory /tmp/cobertura` con 166 pruebas correctas y 1314/1412 líneas (93,06 %), más las pruebas unitarias de `tests/coverage` y `tests/dast`. El gate está en el job `build-and-test`; queda promovible, pendiente de run remoto de CI. |
| `iac` | Validado | `bicep build infra/main.bicep`, Trivy config y `scripts/check-infra-names.py` en el job de IaC; [run 45468481809](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45468481809) en `main` y un nombre a mano rechazado en el [job 138705083970](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/45467177693/job/138705083970) (2026-11-24). La red de la capa sin coste se desplegó el 2026-11-26 y se retiró el 2026-11-28; la API se desplegó aparte en Container Apps por CLI en la capa gratuita y se retiró en la misma ventana; la capa de servicios sigue sin desplegar. El despliegue manual de la red por OIDC (`.github/workflows/deploy-oidc.yml`) está preparado y no validado: [Runbook preparado](docs/runbooks/despliegue-oidc.md), sin identidad federada creada ni ejecución en Azure. |

## Contrato editorial

El contrato completo —apertura llana, jerga, estados, evidencias y claridad que no cambia lo que se afirma— está en [portfolio-ciberseguridad-lorenzo](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/AGENTS.md). En este repo: español claro, estados explícitos (Validado · Parcial · Runbook preparado · Diseño · Pendiente) y lo ejecutado separado de lo diseñado; un hallazgo no es un PASS. La publicación no admite rutas locales del equipo (prefijos de directorio personal o `~`) ni menciones o enlaces a repositorios privados en archivos nuevos, modificados o commits nuevos; comandos, ejemplos, runbooks y evidencias usan rutas relativas al clon o variables. El historial completo se revisa antes de publicar un cambio y la exposición histórica se documenta sin reescribir para ocultar errores.

## Verificación

```bash
dotnet restore EcommerceApi.sln
dotnet build EcommerceApi.sln -c Release --no-restore
dotnet test EcommerceApi.sln -c Release --no-build --no-restore
dotnet format EcommerceApi.sln --verify-no-changes --no-restore
rm -rf /tmp/cobertura && dotnet test EcommerceApi.sln -c Debug --no-restore --collect:"XPlat Code Coverage" --results-directory /tmp/cobertura
python3 tests/coverage/check_coverage.py --reports /tmp/cobertura --threshold 80
python3 -m unittest discover -s tests/coverage -p 'test_*.py'
python3 tests/dast/check_contract.py
python3 -m unittest discover -s tests/dast -p 'test_*.py'
bicep build infra/main.bicep --outfile /tmp/main.json
bicep build infra/apim.bicep --outfile /tmp/apim.json
bicep build infra/aks.bicep --outfile /tmp/aks.json
bicep build infra/sentinel.bicep --outfile /tmp/sentinel.json
python3 scripts/check-infra-names.py infra
python3 scripts/check-workflow-pins.py .github/workflows
gitleaks detect --source . --redact --verbose --exit-code 2
```

Los pasos .NET, el escaneo de secretos, SAST, SCA, el escaneo de imagen y el de IaC se ejecutan con las acciones compartidas de [`core`](https://github.com/lanuzalorenzo/core) desde `.github/workflows/devsecops-ci.yml`; construir la imagen, comprobar el UID y compilar las cuatro plantillas Bicep siguen en ese workflow. El formato de commits lo valida `.github/workflows/commit-format.yml` con `core/actions/commit-format` en cada PR y push a `main`. El job de compilación ejecuta además `scripts/check-workflow-pins.py` sobre `.github/workflows`. Los hooks locales de secretos y formato de commit se instalan con `scripts/install-git-hooks.sh` y se comprueban con `--check`; son un aviso temprano, no sustituyen al CI. **Definición de cambio listo:** los dieciséis comandos anteriores sin fallos y los ocho checks del pipeline en verde, sin bypass. La gobernanza de `main` y los checks obligatorios están en `docs/repo-governance.md`; no presentes un bypass como flujo válido.

La cobertura de líneas se mide con `dotnet test -c Debug --collect:"XPlat Code Coverage"` porque `Directory.Build.props` quita los símbolos en `Release` ([ADR-0008](docs/adr/0008-configuracion-de-compilacion-y-paquetes-centralizada.md)); la pasada `Release` sigue siendo la verificación funcional y de formato, y la medición en `Debug` no la sustituye. `tests/coverage/check_coverage.py` fusiona los informes, exige datos de los cinco proyectos de producción, falla si aparecen rutas de producción no reconocidas y aplica un umbral del 80 % de líneas; `functions/OrderProcessor` queda excluido expresamente por ser un adaptador de transporte sin proyecto de pruebas propio, y su caso de uso se mide en `Application` e `Infrastructure`. El gate corre en el job `build-and-test`; resultado local del 2026-12-28: 166 pruebas correctas, 1314/1412 líneas (93,06 %) y las pruebas unitarias de `tests/coverage` y `tests/dast` en verde. Queda promovible, pendiente de run remoto de CI para pasar a Validado (CI).

Un cambio que introduzca una regla nueva que el repositorio deba cumplir —un archivo raíz que pueda romper la compilación, un check obligatorio nuevo o un cambio del estado declarado de un control— actualiza este archivo y los documentos que repiten esa regla, en el mismo lote.

La composición del camino de mensajería vive fuera de la suite normal: `scripts/servicebus-emulator.sh up`, `dotnet test tests/EcommerceApi.Emulator.Tests/EcommerceApi.Emulator.Tests.csproj -c Release`, `dotnet format tests/EcommerceApi.Emulator.Tests/EcommerceApi.Emulator.Tests.csproj --verify-no-changes --no-restore` y `scripts/servicebus-emulator.sh down`. El proyecto está fuera de `EcommerceApi.sln`, lo ejecuta el workflow del emulador y no entra en los dieciséis comandos ni en los ocho checks obligatorios.

## Commits

Formato: `type(scope): imperative summary in English`. Scopes: `api`, `auth`, `docker`, `ci`, `tests`, `infra`, `docs`, `deps`, `repo`. Tipos: `feat`, `fix`, `docs`, `refactor`, `test`, `chore`. Asunto imperativo, conciso y en inglés. El título de la PR y el commit de squash siguen el mismo formato; Dependabot se normaliza a `chore(deps): bump ...`.

Los cambios entran por rama y pull request: `main` exige PR, los ocho checks del pipeline y rama actualizada; solo el propietario fusiona, salvo las PRs de Dependabot de parche y minor, que fusiona el flujo automático si pasan los checks. No empujes directamente.
