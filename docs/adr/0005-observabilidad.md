# ADR-0005 — Observabilidad: logs de plataforma y telemetría de aplicación

> **Estado:** Aceptada · actualizada el 2026-12-24
> **Ámbito:** host HTTP `EcommerceApi` y Function `OrderProcessor`.
> **Evidencia:** [`EcommerceApi/Program.cs`](../../EcommerceApi/Program.cs), [`EcommerceApi/appsettings.json`](../../EcommerceApi/appsettings.json), [`infra/main.bicep`](../../infra/main.bicep), [`tests/EcommerceApi.Tests/ObservabilityTests.cs`](../../tests/EcommerceApi.Tests/ObservabilityTests.cs), [`EcommerceApi.Infrastructure/Outbox/OutboxPublisher.cs`](../../EcommerceApi.Infrastructure/Outbox/OutboxPublisher.cs) y [`tests/EcommerceApi.Infrastructure.Tests/OutboxObservabilityTests.cs`](../../tests/EcommerceApi.Infrastructure.Tests/OutboxObservabilityTests.cs), [`EcommerceApi/Logging/AuditLogMiddleware.cs`](../../EcommerceApi/Logging/AuditLogMiddleware.cs) y [`tests/EcommerceApi.Tests/AuditLogTests.cs`](../../tests/EcommerceApi.Tests/AuditLogTests.cs).
> **Relacionada con:** [ADR-0001](0001-monolito-modular-vs-microservicios.md).

Cuando algo falla, la pregunta útil no es qué ha pasado, sino dónde quedó el rastro
que lo cuenta. Este documento decide qué rastro guarda la API, dónde se guarda,
cuánto tiempo, a qué coste y qué se puede deducir de él cuando alguien llama
diciendo que su pedido no aparece.

## 1. Contexto

El host registra por los proveedores por defecto de ASP.NET Core (consola, Debug y
EventSource). Los niveles están definidos por el código:

- `Warning` para una `DomainException` (`EcommerceApi/ErrorHandling/DomainExceptionHandler.cs`).
- `Error` para una excepción no controlada, con la categoría
  `Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware`.
- `Information` para el flujo normal y el publicador de eventos local.

El contrato de errores está cerrado y probado: `400`, `404` y `500` responden
`application/problem+json`; el `500` incluye un `traceId` W3C y no expone mensaje
ni traza ([docs/api.md](../api.md)).

Antes de esta decisión, la infraestructura y el código no coincidían:
`infra/main.bicep` creaba Application Insights e inyectaba la cadena de conexión,
pero `Program.cs` no registraba el SDK y el sitio no declaraba captura de logs. El
resultado era una cadena sin consumidor y una respuesta con `traceId` que no tenía
destino garantizado.

## 2. Decisión

1. **Dos capas de persistencia.** App Service envía la consola y las peticiones
   HTTP a Log Analytics mediante las categorías de diagnóstico; `applicationLogs`
   mantiene además una copia en el sistema de ficheros para Kudu y streaming.
   Application Insights recibe peticiones, excepciones y dependencias. En un sitio
   Linux, el bloque `httpLogs` no aplica (es de Windows); la categoría
   `AppServiceHTTPLogs` sí está soportada y los logs de .NET llegan a
   `AppServiceConsoleLogs`.
2. **El SDK se registra solo si existe la cadena de conexión.** El exportador de
   Azure Monitor lanza al arrancar cuando falta, así que la ausencia de
   `APPLICATIONINSIGHTS_CONNECTION_STRING` deja la aplicación sin SDK en lugar de
   romperla.
3. **Niveles estables:** `Error` para `500`, para el *dead-letter* de un mensaje y
   para el fallo del despachador; `Warning` para violación de invariante de
   dominio y para un intento fallido que aún no es *dead-letter*; `Information`
   para el flujo normal.
4. **Correlación:** el `traceId` W3C de la respuesta contiene el `TraceId` de la
   operación en Application Insights. La configuración de logging añade `TraceId`
   y `SpanId` a los scopes y el logger de consola imprime scopes; el `RequestId`
   (`TraceIdentifier`) sigue disponible. La correlación se hace por el `TraceId`,
   no por el `traceId` completo de la respuesta.
5. **Sin fichero propio ni colector OTLP.** No se añade Serilog ni un *collector*
   externo; la retención la fija el *workspace* de Log Analytics.
6. **Disparador de revisión:** el primer despliegue real o la primera alerta `5xx`.
7. **Registro por el paquete.** `LL.Observabilidad` 0.1.1 aporta la fuente y el
   medidor —con el nombre `EcommerceApi`, para no mezclarse con la del consumidor
   de eventos— y `RegistroDeEventos`, que escribe identificador, tipo, intento y
   tipo de error y no tiene parámetro para la carga. Las transiciones «publicado»
   y «fallido» se escriben por ahí, dentro de un alcance con el identificador del
   mensaje; el apartado en muerto sube a `Error` con el logger de la API y sin
   objeto excepción, para que pueda disparar una alerta. La correlación por
   mensaje es `evento.id`, que va en el alcance y en cada línea: el despachador en
   segundo plano no abre una traza propia. El `TraceId`/`SpanId` del alcance sigue
   correlacionando el flujo HTTP, pero no se promete para el outbox. El registro
   no se copia en la API: la regla de qué se puede escribir vive en el paquete y
   se prueba una vez.
8. **Línea de auditoría por petición.** `AuditLogMiddleware`, entre
   `UseAuthentication` y `UseAuthorization`, registra la línea al completarse la
   respuesta con el estado final después de los manejadores de excepciones
   (`400`/`413` tratados, `401`, `403`, negocio o `500`):
   `AUDIT method=<método> path=<ruta> status=<código> user=<identidad> traceId=<id>`
   con la identidad estable compartida (`NameIdentifier`, `oid`, `sub`),
   `anonimo` sin autenticar y `desconocido` sin identificador. Los campos se sanean
   y limitan a 128 caracteres; no se registran cabeceras, query string, cuerpo ni
   token. Un `429` del *rate limiter* no se audita porque `UseRateLimiter` se
   ejecuta antes de autenticar y de este middleware. `AuditLogTests` lo verifica
   con el esquema de test y con el pipeline real de `JwtBearer`;
   `ClaimsPrincipalExtensionsTests` fija la precedencia de identidad.

## 3. Alternativas descartadas

| Alternativa | Por qué no |
|---|---|
| Serilog con sink a fichero | En App Service el sistema de ficheros es efímero; añade dependencia, rotación y un volumen que hay que montar |
| Solo consola sin captura de plataforma | El log se pierde al reciclar la instancia; el `traceId` no es accionable |
| OpenTelemetry con colector propio | Proporcionado a un laboratorio sin backend ni presupuesto |
| Confiar en la auto-instrumentación de App Service | Es implícita, no está declarada en Bicep y no se puede verificar sin desplegar |
| Registrar el SDK siempre | El exportador lanza si no hay cadena; rompería el arranque local y las pruebas |
| Registro propio en cada consumidor | Cada aplicación acabaría con su idea de qué es redactar; el paquete lo fija una vez y la carga queda fuera por construcción |

## 4. Consecuencias

### Positivas

- La consola deja de ser un sumidero: queda retenida en Log Analytics.
- El SDK aporta peticiones, excepciones y dependencias sin código propio.
- La configuración de correlación está cubierta por prueba: el `500` lleva
  `traceId` W3C, el log de error se registra a nivel `Error` con la excepción y
  las opciones de logging incluyen `TraceId`/`SpanId` y scopes de consola.
- El arranque local y las pruebas no dependen de Azure.
- Cada petición que supera el *rate limiter* deja una línea `AUDIT` parseable con
  estado final, identidad y `traceId`, sin datos sensibles; controladores, MCP y
  auditoría comparten la misma resolución de identidad.
- Las transiciones del outbox se prueban con la carga como canario: ni el éxito
  ni el error la escriben —tampoco por la excepción o los alcances—, y el
  identificador va en el alcance.

### Negativas y límites

- Nueva dependencia: `Microsoft.ApplicationInsights.AspNetCore` 3.x, basado en
  OpenTelemetry, y `LL.Observabilidad` 0.1.1 para el registro; una versión nueva
  entra por su PR y pasa por el mismo CI.
- La exportación a Azure no se puede validar sin un recurso real: el código se
  prueba, el destino no.
- La correlación en Log Analytics no se puede validar sin un recurso real: el
  formato de consola y la consulta por `TraceId` quedan para el primer despliegue.
- La misma excepción viaja a dos destinos (log y telemetría); el volumen debe
  revisarse con el primer tráfico.
- Los logs de la Function dependen del host de Functions, fuera de este control.
- La línea `AUDIT` es un log de aplicación: no es un almacén inmutable ni tiene
  retención propia; firma, centralización y consulta quedan para el despliegue.

**Riesgo aceptado:** la primera validación de extremo a extremo ocurre en el
primer despliegue, no antes. El contrato de respuesta y la configuración de
logging están cubiertos por pruebas locales; la correlación en Log Analytics no.

## 5. Cuándo revisar esta decisión

- Tras el primer despliegue: localizar un `500` por su `traceId` en Log Analytics
  y en `AppExceptions`, sin acceso al contenedor.
- Ante la primera alerta `5xx` o un volumen de telemetría que encarezca el
  *workspace*.
- Si se añade la Function a un plan con Application Insights propio.

**Criterio de cierre:** un `500` provocado en un entorno desplegado se localiza
por su `traceId` en Log Analytics.

## 6. Referencias

- [Referencia de la API](../api.md) — sección 6, contrato de errores.
- [`tests/EcommerceApi.Tests/ObservabilityTests.cs`](../../tests/EcommerceApi.Tests/ObservabilityTests.cs) — traza, log y configuración del SDK.
- [`tests/EcommerceApi.Tests/AuditLogTests.cs`](../../tests/EcommerceApi.Tests/AuditLogTests.cs) — línea de auditoría, identidad y ausencia de datos sensibles.
- [App Service](../app-service.md) — sección 9, observabilidad.
- [`infra/README.md`](../../infra/README.md) — estado real de la plantilla.
- [Diagnóstico de App Service](https://learn.microsoft.com/azure/app-service/troubleshoot-diagnostic-logs) — tipos de log y soporte por plataforma.
- [Categorías de Microsoft.Web/sites](https://learn.microsoft.com/azure/app-service/monitor-app-service-reference#supported-resource-logs-for-microsoftweb) — soporte Linux de `AppServiceHTTPLogs`.
- [ActivityTrackingOptions](https://learn.microsoft.com/dotnet/api/microsoft.extensions.logging.activitytrackingoptions) — `TraceId` y `SpanId` en los scopes.
