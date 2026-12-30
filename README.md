<img src="assets/iconos/api.svg" width="64" alt="Icono de la API de referencia">

# EcommerceApi — API de referencia para AppSec y DevSecOps

Una tienda de juguete con las puertas de una tienda real: así es este repositorio. La API, un servicio web al que se llama por HTTP, está hecha en .NET 10 y protegida con Microsoft Entra ID; sirve de banco de pruebas para AppSec (seguridad de las aplicaciones) y DevSecOps (seguridad integrada en el ciclo de entrega). El catálogo y los pedidos son inventados; los controles de acceso, no: cada puerta rechaza a quien no debe entrar.

**In English.** A toy store with the doors of a real one: that is this repository. The API —a web service called over HTTP— is built in .NET 10 and protected with Microsoft Entra ID; it serves as a test bench for AppSec and DevSecOps. The catalogue and the orders are made up; the access controls are not: every door turns away whoever should not walk in.

[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Microsoft Entra ID](https://img.shields.io/badge/Auth-Microsoft%20Entra%20ID-0078d4?style=flat-square)](https://learn.microsoft.com/entra/)
[![DevSecOps CI](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/workflows/devsecops-ci.yml/badge.svg)](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/workflows/devsecops-ci.yml)

---

## Qué es y qué no es

Este repositorio es el banco de pruebas del portfolio; la aplicación principal es [Comicteca](https://github.com/lanuzalorenzo/comicteca), que recibe los controles cuando aquí ya están en verde.

**Es** un laboratorio reproducible de una API empresarial: validación de tokens, autorización por objeto, DTOs contra *mass assignment*, CORS restrictivo, *rate limiting*, arquitectura por capas verificada con pruebas, DDD táctico, CQRS ligero, SQLite con outbox transaccional, un consumidor idempotente y un pipeline DevSecOps con SAST, SCA, secretos, contenedor e IaC.

**No es** un sistema listo para producción ni una implementación de microservicios: es un monolito modular con un segundo despliegue asíncrono ([ADR-0001](docs/adr/0001-monolito-modular-vs-microservicios.md)). Service Bus y la Function están diseñados y probados en local, no desplegados. Las limitaciones concretas están al final.

El estado de cada control se declara en [`AGENTS.md` §Línea base](AGENTS.md#línea-base); el detalle con su prueba o su límite está en [`docs/capacidades.md`](docs/capacidades.md).

## Arquitectura

![Arquitectura de EcommerceApi: el cliente llama a la API con un JWT que valida Entra ID; Application usa Domain, guarda en SQLite y escribe en el outbox, que publica hacia una Function idempotente; la API envía telemetría a Application Insights y GitHub Actions la construye y analiza](docs/arquitectura.svg)

La API expone dos controladores: `ProductsController` (catálogo) y `OrdersController` (pedidos ligados al usuario autenticado por `oid`/`sub`). El código se organiza en cinco proyectos con una única dirección de dependencias: `Domain` ← `Application` ← `Infrastructure` ← host `EcommerceApi`, más `Contracts`, que no depende de nadie y comparten productor y consumidor. Los controladores solo conocen handlers de `Application`; los adaptadores viven en `Infrastructure`.

Las decisiones estructurales, sus alternativas y la evidencia de cada patrón están en el [registro de ADR](docs/adr/README.md). Los cuatro patrones de diseño aplicados al flujo de pedidos, con su problema, su prueba y cuándo no usarlos, están en [`docs/patrones-diseno.md`](docs/patrones-diseno.md).

### Eventos, outbox y consumidor

1. `POST /api/orders` abre una transacción y escribe el pedido, sus líneas y el mensaje `OrderCreatedV1` en la tabla de outbox (la bandeja de salida que se confirma junto al pedido).
2. La transacción confirma: o existen los tres, o no existe ninguno.
3. `OutboxDispatcher` publica los pendientes cada 2 segundos. Si el publicador falla, incrementa el contador de intentos; tras 5 fallos lo marca como *dead-letter*.
4. La Function `OrderProcessor` consume el mensaje, valida el contrato y consulta `ProcessedMessages` por `messageId` antes de registrar el efecto.
5. Un mensaje repetido se reconoce sin repetir el efecto; uno inválido se lanza para que Service Bus lo reintente y, agotado `maxDeliveryCount`, lo mueva a la DLQ.

`Publisher:Mode=Log` (por defecto) registra el mensaje en el log local; `Publisher:Mode=ServiceBus` usa un namespace real o el emulador local ([ADR-0009](docs/adr/0009-como-se-prueba-la-mensajeria-en-local.md)). **Service Bus y la Function no están desplegados**: el outbox, la idempotencia y la publicación contra el emulador se validan en local.

### Flujo de autorización

1. El cliente obtiene un token de Entra ID.
2. `JwtBearer` valida firma, emisor, audiencia, expiración, *clock skew* (el margen de desfase entre relojes) y la allowlist `RS256`; rechaza `alg:none`, HS256 y cualquier otro algoritmo.
3. Cada endpoint exige su permiso exacto en el claim `scp` (scopes, separados por espacios) o en `roles` (roles de aplicación): `catalog.read` en lecturas de catálogo, `catalog.write` en `POST /api/products`, `orders.read` en pedidos y SSE, `orders.write` en `POST /api/orders` y `mcp.read` en `/mcp`. Sin permiso responde `403`; no hay implicación entre permisos.
4. `OrdersController` resuelve la identidad del usuario y solo devuelve sus pedidos.
5. Un pedido de otro usuario responde `404` para evitar enumeración de objetos.

## Estado de seguridad

Resumen; el detalle con pruebas y límites está en [`docs/capacidades.md`](docs/capacidades.md).

| Control | Estado |
|---|---|
| Validación JWT y autorización por usuario | Parcial (CI para la suite previa, 2026-12-23): firma, `iss`, `aud`, vigencia y rechazo de tokens inválidos en `JwtBearerTests`, ejecutada en el pipeline compartido de .NET (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)); la allowlist RS256 (`alg:none`, HS256 y `alg` manipulado rechazados), los scopes/roles por endpoint y la matriz de permisos se añadieron después y solo se han ejecutado en local, pendientes de CI; token y JWKS reales de Entra ID pendientes |
| BOLA/IDOR, *mass assignment* y CORS | Validado (CI) |
| *Rate limit* global de 120 req/min por IP | Parcial (local, 2026-12-23; CI para el limiter previo): `429` con `Retry-After` en segundos y cuerpo vacío; SLO local medido con carga de 10 y 50 peticiones/s sin `5xx`; CI de este lote pendiente y umbral sin calibrar en producción ([ADR-0007](docs/adr/0007-rate-limiting.md)) |
| Límite de cuerpo de 16 KB | Parcial (local, 2026-12-23): `POST /api/orders` acepta 16 384 bytes (`201`) y rechaza 17 408 (`413`) con `RequestBodyLimitTests` en Kestrel y ejecución local; `POST /api/products` se midió en local el 2026-11-12 y solo tiene la prueba de atributo `RequestLimitTests`; CI del lote pendiente |
| Cabeceras de seguridad | Parcial (CI para las cabeceras previas; `Cross-Origin-Resource-Policy: same-origin` añadida el 2026-12-23 y validada en local, pendiente de CI) |
| Auditoría de peticiones por identidad | Parcial (local, 2026-12-24): `AuditLogMiddleware` escribe una línea `AUDIT method= path= status= user= traceId=` por petición que supera el *rate limiter*, con estado final tras los manejadores de excepciones (incluidos `400`/`413`), identidad estable `NameIdentifier`/`oid`/`sub`, sin cabeceras, query string, cuerpo ni token; un `429` del *rate limiter* no se audita porque se rechaza antes de autenticar; `AuditLogTests` y `ClaimsPrincipalExtensionsTests` lo prueban en local; CI y almacén persistente/inmutable pendientes ([ADR-0005](docs/adr/0005-observabilidad.md)) |
| DAST autenticado (baseline ZAP) | Parcial (local, 2026-12-23): `.github/workflows/dast.yml` y `scripts/run-dast-authenticated.sh` recorren las 9 operaciones con el pipeline real de `JwtBearer` y clave RSA efímera en `Testing`; 0 FAIL, 0 WARN y 1 INFO justificado; escaneo activo, tenant real/JWKS y CI pendientes |
| Aviso de secretos antes del commit (hook local) | Parcial: opt-in por clon |
| Acciones de terceros fijadas a SHA completo | Validado (CI, 2026-12-21; local, 2026-12-25): 33 referencias locales, 24 por SHA, 9 propias y 0 hallazgos (incluye `deploy-oidc.yml` y `dast.yml`); paso del job `build-and-test` con 29 referencias en el run [50852280641](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/50852280641) |
| Contrato de error único (`400`, `404`, `500`) sin fugas en el `500` | Validado (CI) |
| Arquitectura por capas verificada con pruebas | Parcial (local, 2026-12-27; CI del lote pendiente): `LayerDependencyTests` (9 casos) |
| Outbox transaccional y consumidor idempotente | Validado (CI, local) |
| Publicación en Service Bus (emulador local) | Parcial: emulador local, sin namespace real |
| Function desplegada | Diseño |
| Autorización por scope o rol (BFLA) | Parcial (local, 2026-12-23): todos los endpoints de negocio y `/mcp` exigen un permiso exacto (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`) en `scp` o `roles`; `403` sin permiso y `200`/`201` con scope o rol probados en local; CI y tenant real pendientes |
| Despliegue real en Azure | Parcial: red y API desplegadas el 2026-11-26 y retiradas el 2026-11-28; la capa de pago sigue en Diseño |

> **Criterio de rigor:** los estados son los cinco del workspace —Validado, Parcial, Runbook preparado, Diseño y Pendiente—. El paréntesis dice dónde se comprobó (`CI`, `local`, `documento`) y no crea un estado nuevo. «Diseño» no es una validación y «Pendiente» no se presenta como terminado.

## Estructura

```text
lab-api-local-azure/
├── EcommerceApi.Domain/        # Agregados, value objects, eventos, invariantes
├── EcommerceApi.Application/   # Comandos, queries, handlers, puertos y consumidor
├── EcommerceApi.Infrastructure/# SQLite, outbox, dispatcher e idempotencia
├── EcommerceApi.Contracts/     # OrderCreatedV1 compartido con la Function
├── EcommerceApi/               # Host HTTP: controladores, auth, composición
├── functions/OrderProcessor/   # Function aislada: trigger de Service Bus
├── tests/                      # Unitarias, arquitectura, infraestructura e integración
├── eng/                        # Emulador de Service Bus y herramienta de humo
├── infra/                      # Bicep: VNet, NSG, Key Vault, App Service, PE
├── docs/                       # Referencia, capacidades, ADR y diseños
├── docker-compose.yml          # Arranque local con compose
└── .github/workflows/          # Pipeline DevSecOps y formato de commits
```

## Puesta en marcha

Requisitos: .NET SDK 10.0 y, opcionalmente, Docker. Para validar tokens reales hace falta un tenant de Entra ID. La restauración necesita una credencial de solo lectura para GitHub Packages, porque los controles compartidos vienen de un feed privado (ver [Credenciales del feed](docs/credenciales.md)).

```bash
cp EcommerceApi/appsettings.Development.example.json EcommerceApi/appsettings.Development.json
# Edita el archivo con tenant, client ID, audience, authority y orígenes CORS
# La credencial de solo lectura ya debe estar en GH_PACKAGES_TOKEN (ver docs/credenciales.md).
dotnet restore EcommerceApi.sln
dotnet run --project EcommerceApi --urls http://localhost:5080
```

- Swagger (solo Development): <http://localhost:5080/swagger>
- Health check: <http://localhost:5080/health>
- Base de datos: `data/ecommerce.db`, creada al arrancar y no versionada.
- Pedidos: `GET /api/orders?limit=20&afterId=42`; las reglas de paginación están en [`docs/persistence.md`](docs/persistence.md).

`appsettings.Development.json` está ignorado por Git. No guardes secretos en `appsettings.json` ni en el repositorio.

### Paquetes compartidos

`LL.Security`, `LL.Hosting` y `LL.Observabilidad` se publican desde [`shared-dotnet`](https://github.com/lanuzalorenzo/shared-dotnet) en el feed de GitHub Packages del propietario. El feed vive en [`NuGet.config`](NuGet.config); el usuario es el propietario y la contraseña sale de `GH_PACKAGES_TOKEN`, que debe ser una credencial de solo lectura guardada en el gestor de secretos. No se llama `GITHUB_TOKEN` porque `gh` y Git le dan prioridad y un token sin `repo` deja los push en `403`. El criterio completo, la separación entre identidad y automatización, la rotación y el caso de Dependabot están en [`docs/credenciales.md`](docs/credenciales.md).

```bash
# Con la credencial de solo lectura ya exportada por el shell:
dotnet restore EcommerceApi.sln
```

GitHub Packages exige autenticación incluso para paquetes públicos, así que un clon sin token no restaura. En CI el token lo aporta el propio workflow con `packages: read`. Para construir la imagen, el token entra como secreto de BuildKit y no queda en ninguna capa:

```bash
docker build --secret id=github_token,env=GH_PACKAGES_TOKEN -t ecommerce-api -f Dockerfile .
```

### Compilación y versiones

`Directory.Build.props` fija la configuración común de compilación —`Nullable`, `ImplicitUsings`, avisos como errores, `AnalysisLevel` `latest-recommended`, `EnforceCodeStyleInBuild` y auditoría NuGet con `NU1901`–`NU1904` como errores—, `.editorconfig` fija formato y analizadores y `Directory.Packages.props` declara una sola vez la versión de cada paquete. Los `.csproj` solo declaran qué referencian y sus ajustes propios, sin repetir `Nullable`, `ImplicitUsings` ni `Version`. La decisión y sus límites están en [ADR-0008](docs/adr/0008-configuracion-de-compilacion-y-paquetes-centralizada.md).

### Pruebas

```bash
dotnet test EcommerceApi.sln
```

Cuatro suites (dominio y handlers, arquitectura, infraestructura sobre SQLite e integración HTTP): **166 pruebas**. La mayoría de las de integración usan un esquema de autenticación de test; `JwtBearerTests` usa el pipeline real con emisor RSA local, `AuditLogTests` comprueba la línea de auditoría con identidad, `RequestBodyLimitTests` arranca Kestrel en proceso para el límite de cuerpo y cada factory crea su propia base temporal. El desglose está en [`docs/capacidades.md`](docs/capacidades.md#1-verificación-en-un-bloque).

### Hook local de secretos

El pipeline escanea el historial completo en cada push a `main` y en cada pull
request, pero ese aviso llega después del commit. El repositorio incluye dos hooks: `pre-commit` pasa Gitleaks sobre lo preparado y
aborta el commit si Gitleaks falla, y `commit-msg` exige el formato
`type(scope): imperative summary in English`:

```bash
scripts/install-git-hooks.sh
```

Escribe `core.hooksPath=scripts/hooks` en la configuración local del clon, así
que hay que ejecutarlo una vez por clon. La ruta es relativa: el hook no se
copia, se lee del repositorio y cada worktree usa el suyo. Si la rama activa no
tiene `scripts/hooks`, Git no ejecuta ningún hook; `--check` lo detecta, y
también falla si falta Gitleaks o es anterior a 8.19. `--uninstall` borra el
ajuste local.

Es un eco rápido, no la barrera: si Gitleaks no está instalado, avisa y deja
pasar el commit, porque quien decide es el CI. Los falsos positivos se acotan en
`.gitleaks.toml`, no con `--no-verify`.

### Docker

Dos comandos, desde la raíz del repositorio. La credencial de solo lectura del
feed debe estar ya exportada (ver [Credenciales del feed](docs/credenciales.md));
los comandos construyen y comprueban:

```bash
docker compose up --build -d
curl -i http://localhost:8080/health
```

El compose construye la imagen con el `Dockerfile`, publica el `8080` y monta un volumen nombrado en `/app/data`, donde la API escribe la base SQLite; `docker compose down` lo conserva y `docker compose down -v` lo borra con la base. El contenedor corre sin root (`USER $APP_UID`, UID 1654), escucha en `8080` y no lleva SDK ni código fuente. El porqué de cada decisión está en [ADR-0006](docs/adr/0006-imagen-de-contenedor.md).

Comprobado el 2026-11-03 con Docker 29.1.3 y Compose 2.40.3: `/health` devuelve `200 OK`, el proceso del contenedor corre como UID 1654 y la base conserva tamaño y fecha tras `docker compose down` y `up -d`.

Sin compose, una alternativa equivalente por separado (usa otra etiqueta y otro
volumen, así que no comparte base con el compose):

```bash
docker build --secret id=github_token,env=GH_PACKAGES_TOKEN -t ecommerce-api .
docker run --rm -p 8080:8080 -v ecommerce-data:/app/data ecommerce-api
```

## Autenticación con Entra ID

El registro en el directorio, los scopes, la configuración que lee la API y los errores comunes están en [`docs/entra-id.md`](docs/entra-id.md). Las pruebas con tokens reales y BOLA con dos identidades, en [`docs/azure-ad-tests.md`](docs/azure-ad-tests.md).

La API valida `issuer`, `audience`, `lifetime`, firma y allowlist `RS256`: rechaza `alg:none`, HS256 y cualquier `alg` manipulado. La suite `JwtBearerTests` recorre ese pipeline en local con un emisor RSA de clave generada y entra por el paso compartido de .NET, que ejecuta `dotnet test EcommerceApi.sln`; la suite JWT previa a este lote se validó en CI el 2026-12-23 (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)). El tenant real y sus claves JWKS se comprueban aparte con [`docs/azure-ad-tests.md`](docs/azure-ad-tests.md). Cada endpoint exige su permiso exacto en `scp` o `roles`: `catalog.read` en lecturas de catálogo, `catalog.write` en `POST /api/products`, `orders.read` en pedidos y SSE, `orders.write` en `POST /api/orders` y `mcp.read` en `/mcp`; la matriz y la allowlist se probaron en local con el pipeline real de `JwtBearer` y quedan pendientes de CI y de un tenant real. Los pedidos se filtran por identidad y un pedido ajeno responde `404`.

## Pipeline DevSecOps

`.github/workflows/devsecops-ci.yml` ejecuta:

| Job | Herramienta | Bloqueante |
|---|---|---|
| Compilación, formato y pruebas | .NET 10, xUnit, cobertura (umbral 80 %) y unittest Python | Sí |
| Detección de secretos | Gitleaks (historial completo) | Sí |
| SAST | CodeQL C# | Sí |
| SCA | Trivy filesystem | CRITICAL/HIGH |
| Contenedor | Docker + Trivy + verificación no-root | Sí |
| IaC | Trivy config sobre Bicep | CRITICAL/HIGH |
| Dependencias en PR | Dependency Review | High |

Los resultados SARIF se publican en la pestaña **Security → Code scanning**. El octavo check obligatorio es `Commit format` (`.github/workflows/commit-format.yml`), que valida el formato en cada PR y push a `main`. La pipeline completa finalizó en verde el **2026-10-19** (run `39243360276`) con las entonces 10 pruebas de integración; la suite actual amplía esa cobertura.

El job de compilación ejecuta además `scripts/check-workflow-pins.py`: toda acción de terceros debe estar fijada a un SHA completo de 40 hex; las acciones propias de `core` van por etiqueta de versión. Un hallazgo tumba el job antes de compilar. En local, la auditoría del 2026-12-21 no tuvo hallazgos y en CI pasó como paso del run [50852280641](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/50852280641) de la [PR #106](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/106), con los siete checks obligatorios que existían entonces en verde (hoy el ruleset exige ocho desde la incorporación de `Commit format`). La comprobación local del 2026-12-25, con `deploy-oidc.yml` y `dast.yml` añadidos, da 33 referencias, 24 por SHA, 9 propias y 0 hallazgos.

El mismo job ejecuta las pruebas unitarias de `tests/dast` y `tests/coverage` y mide la cobertura de líneas con `dotnet test EcommerceApi.sln -c Debug --collect:"XPlat Code Coverage"` y `tests/coverage/check_coverage.py --threshold 80`. Se usa `Debug` porque `Release` no lleva símbolos ([ADR-0008](docs/adr/0008-configuracion-de-compilacion-y-paquetes-centralizada.md)); la pasada `Release` sigue siendo la verificación funcional y de formato. El check falla ante rutas de producción no reconocidas y excluye expresamente `functions/OrderProcessor`, un adaptador sin proyecto de pruebas propio. En local el 2026-12-28: 166 pruebas correctas, 1314/1412 líneas (93,06 %), umbral superado y pruebas unitarias de `tests/coverage` y `tests/dast` en verde; el gate está en `build-and-test` y pasó en CI ([run 52366361296](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/52366361296), [PR #122](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/122)).

Existe además `.github/workflows/dast.yml`, que restaura y compila la API y ejecuta `scripts/run-dast-authenticated.sh` con ZAP fijado por digest. Todavía no forma parte de los ocho checks obligatorios ni tiene run de CI; su ejecución local del 2026-12-23 terminó con 0 FAIL y 0 WARN en el baseline autenticado.

La política de dependencias, los plazos por severidad y el estado del primer lote agrupado están en [`docs/dependencias.md`](docs/dependencias.md).

## Infraestructura como código

`infra/main.bicep` define una arquitectura de referencia con VNet segmentada, NSG con denegación por defecto, Key Vault con RBAC y *purge protection*, Private Endpoints y Private DNS, App Service Linux .NET 10 con HTTPS only y FTPS deshabilitado, identidad gestionada y diagnóstico a Log Analytics. El parámetro `desplegarServiciosDePago` (por defecto `false`) despliega solo la red y deja fuera la capa de servicios. **La capa sin coste de `main.bicep` (VNet, NSG y subredes) se desplegó el 2026-11-26 y se retiró el 2026-11-28**; además, la API se desplegó en Container Apps por CLI en la capa gratuita y se retiró en la misma ventana. La capa de servicios sigue sin desplegarse y se valida con `bicep build` y Trivy config en CI. Las piezas de la fase 2 viven en plantillas opt-in separadas y con runbook: API Management en `infra/apim.bicep`, AKS/ACR en `infra/aks.bicep` y Sentinel en `infra/sentinel.bicep`; ninguna se importa desde `main.bicep` ni se ha desplegado. El detalle está en [`infra/README.md`](infra/README.md). El despliegue manual de la red sin coste por OIDC desde GitHub Actions está en `.github/workflows/deploy-oidc.yml` y [`docs/runbooks/despliegue-oidc.md`](docs/runbooks/despliegue-oidc.md); no guarda secretos, fija `desplegarServiciosDePago=false`, valida la red y borra el grupo temporal. Está preparado pero no validado: Runbook preparado (validación estática), sin identidad federada creada ni ejecución en Azure.

## Documentación

**Referencia y evidencia**

| Documento | Qué aporta |
|---|---|
| [Referencia de la API](docs/api.md) | Endpoints, contratos, errores, límites y pruebas manuales. Parcial (contrato HTTP validado; SSE y MCP con pruebas locales) |
| [MCP frente a API](docs/mcp-vs-api.md) | Qué aporta MCP, qué sigue siendo API HTTP y por qué el servidor MCP no sustituye a la API. Parcial (servidor MCP y SSE con pruebas locales; operación en Azure Container Apps y cliente MAUI en diseño) |
| [Capacidades y evidencia](docs/capacidades.md) | Qué puede afirmarse, con qué prueba y qué queda fuera. Parcial |
| [Patrones de diseño en el flujo de pedidos](docs/patrones-diseno.md) | Cuatro patrones aplicados con su prueba y cuándo no usarlos. Validado (local) |
| [Persistencia y consultas](docs/persistence.md) | Esquema, paginación por cursor y planes de consulta. Validado |
| [Entra ID](docs/entra-id.md) | Registro, configuración, scopes y errores comunes. Validado |
| [Pruebas con tokens](docs/azure-ad-tests.md) | Token real, BOLA con dos identidades y checklist |
| [Threat model](docs/threat-model-appsec.md) | STRIDE, OWASP API Top 10 y riesgos residuales |
| [Dependencias](docs/dependencias.md) | Dueño, plazos por severidad y evidencia del lote |
| [Credenciales del feed](docs/credenciales.md) | Credencial de solo lectura, rotación y límite de Dependabot. Parcial |
| [Emulador de Service Bus](docs/servicebus-emulator.md) | Arranque, humo y límites del emulador local. Validado (local y CI) |
| [Gobernanza del repositorio](docs/repo-governance.md) | PR, checks obligatorios y por qué no hay bypass |
| [Capas gratuitas y de pago](docs/plataforma-gratis-y-pago.md) | Qué valida la capa gratuita, qué servicio de pago hace cada función y cómo se enciende. Diseño |
| [Despliegue y vuelta atrás](docs/despliegue-y-rollback.md) | Revisiones de Container Apps, slots de App Service y criterios de rollback. Validado (Container Apps); Runbook preparado (slots) |
| [Runbook de API Management](docs/runbooks/apim.md) | Puerta de APIs opt-in con APIM Developer, JWT, límite de peticiones, coste medido y limpieza. Runbook preparado (validación estática; sin desplegar) |
| [Runbook de Defender for APIs](docs/runbooks/defender-for-apis.md) | Onboarding del plan, alertas, coste y limpieza de la detección sobre APIM. Runbook preparado (validación estática; sin desplegar) |
| [Runbook de AKS y ACR](docs/runbooks/aks-acr.md) | Clúster AKS y registro ACR opt-in, coste de nodos y registro, y limpieza. Runbook preparado (validación estática; sin desplegar) |
| [Runbook de Defender for Containers](docs/runbooks/defender-for-containers.md) | Plan de detección, componentes sobre AKS/ACR, alertas, coste y retirada. Runbook preparado (validación documental; sin desplegar) |
| [Runbook de Sentinel](docs/runbooks/sentinel.md) | Workspace, ingesta, reglas KQL, coste y limpieza de la capa SIEM opt-in. Runbook preparado (validación estática; sin desplegar) |
| [Runbook de despliegue OIDC](docs/runbooks/despliegue-oidc.md) | Identidad federada, rol mínimo, workflow manual de red sin coste con `desplegarServiciosDePago=false`, validación posterior y borrado del grupo temporal. Runbook preparado (validación estática; sin ejecutar en Azure) |
| [Runbook de tokens de Entra ID](docs/runbooks/tokens-entra-id.md) | App registration, permisos, tokens reales, BOLA y limpieza para el módulo 11. Runbook preparado (validación documental; sin tenant) |

**Diseño**

| Documento | Qué aporta |
|---|---|
| [App Service](docs/app-service.md) | Plataforma de ejecución, Bicep frente al pipeline, red, identidad y coste. Diseño |
| [Azure Functions](docs/functions.md) | Cómputo asíncrono, idempotencia y hosting. Parcial (local, sin despliegue) |
| [Integración de IA](docs/ai-integration.md) | Gateway, controles de seguridad y evaluación. Diseño |
| [Operación de SSE y MCP](docs/operacion-sse-mcp.md) | Timeout de 240 s en ACA, MCP stateless, reconexión y `SseParser` en MAUI. Diseño |
| [Registro de ADR](docs/adr/README.md) | Decisiones, alternativas, patrones y evidencia |

## Relación con el portfolio

| Módulo | Relación |
|---|---|
| [07 — DevSecOps](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/tree/main/07-devsecops) | Pipeline, SAST, SCA, secretos e IaC |
| [08 — Redes Azure](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/tree/main/08-seguridad-red-azure) | VNet, NSG, Private Endpoints |
| [09 — Sentinel](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/tree/main/09-microsoft-sentinel) | Diagnóstico y analítica KQL |
| [11 — Hacking ético de APIs](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/tree/main/11-hacking-etico-api) | BOLA/BFLA, JWT y validación ofensiva |
| [12 — Forense cloud](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/tree/main/12-forense-cloud-respuesta) | Evidencia y respuesta en Azure |

## Limitaciones conocidas

- SQLite de laboratorio: un solo escritor, sin backups ni alta disponibilidad, y esquema con `CREATE TABLE IF NOT EXISTS`, sin migraciones versionadas.
- Service Bus y la Function no están desplegados: el publicador por defecto registra el mensaje en lugar de entregarlo a un broker.
- El outbox es *at-least-once*: la garantía efectiva depende de la idempotencia del consumidor, que sí está probada.
- Sin microservicios, sin WAF/API Management desplegado (APIM tiene plantilla y runbook opt-in, todavía sin desplegar) y sin validación contra un tenant real de Entra ID: la matriz de scopes/roles y la allowlist RS256 están probadas en local con claves y emisores de prueba.
- Con una prueba puntual de carga, sin caos ni prueba de resistencia; la capa de pago de la plantilla Bicep no se ha desplegado y su validación es estática.
- La gobernanza de `main` se apoya en PR y ocho checks, sin revisor humano; el detalle está en [`docs/repo-governance.md`](docs/repo-governance.md).

Estas limitaciones son deliberadas y se declaran para no confundir un laboratorio con un sistema productivo.

## Licencia

Distribuido bajo licencia [MIT](LICENSE).
