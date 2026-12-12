# Operación de SSE y MCP en ACA y MAUI

> **Estado:** Diseño (2026-12-12). El endpoint SSE y el servidor MCP existen y tienen pruebas de integración; no hay despliegue en Azure Container Apps ni cliente MAUI validado. Lo que sigue describe las restricciones que debe cumplir la operación, no un resultado medido.
> **Ámbito:** `GET /api/pedidos/{id}/eventos` y `/mcp` en Azure Container Apps, y su consumo desde una app .NET MAUI.
> **Relacionada con:** [Referencia de la API](api.md), [Integración de IA](ai-integration.md) y [Despliegue y rollback](despliegue-y-rollback.md).

Un flujo de eventos es una conversación abierta, no una petición que empieza y
acaba. Esa diferencia choca con cuatro piezas de la infraestructura: el proxy que
corta las conexiones largas, el servidor que no guarda sesión, el cliente que
pierde la red y el formato que hay que leer sin romperlo. Esta nota fija cómo se
comporta cada una antes de desplegar. No afirma que ya esté desplegado.

## 1. Las cuatro restricciones

| # | Restricción | Qué obliga | Decisión |
|---|---|---|---|
| 1 | La entrada HTTP de ACA corta toda petición a los **240 s** | Ninguna conexión SSE puede considerarse eterna; una tool MCP tampoco puede tardar más que una petición HTTP normal | Heartbeat cada 15 s y reconexión del cliente antes del corte; tools de solo lectura y acotadas |
| 2 | MCP en modo **stateless** | No hay `Mcp-Session-Id`, ni estado en memoria, ni mensajes espontáneos del servidor al cliente; cualquier réplica debe poder atender cualquier petición | `WithHttpTransport(options => options.Stateless = true)`; identidad y autorización en cada petición; sin fan-out |
| 3 | **Reconexión** del cliente | Una red móvil o un reinicio de réplica corta el flujo; el servidor no guarda un historial de eventos | El snapshot es idempotente: al reconectar se vuelve a pedir el pedido completo; backoff con jitter y sin promesa de reanudar por `Last-Event-ID` |
| 4 | Lectura con **`SseParser`** en el cliente | Partir líneas a mano pierde eventos partidos entre lecturas y no respeta comentarios, `id` ni `retry` | `SseParser.Create(stream)` con `EnumerateAsync(ct)`; `ResponseHeadersRead`; cancelar y liberar al salir de la pantalla |

### 1.1. El corte de 240 segundos

Azure Container Apps documenta un *request timeout* de 240 segundos en la entrada
HTTP. No es un valor que la aplicación pueda ampliar desde el contenedor: el
proxy de la plataforma cierra la petición. Por eso el diseño no depende de una
conexión indefinida:

- El endpoint emite dos eventos y después un `heartbeat` cada 15 segundos. El
  heartbeat no es un dato de negocio: mantiene viva la conexión y permite al
  cliente distinguir «sigo conectado» de «el proxy la cortó».
- El cliente **no** espera a que la plataforma corte. Cierra y reabre el flujo
  antes de los 240 s, o cuando detecta un heartbeat ausente durante un margen
  mayor que dos intervalos.
- Una tool MCP es una petición HTTP normal: debe terminar muy por debajo de los
  240 s. Las dos tools actuales solo leen SQLite y no justifican trabajos largos.
- Si en el futuro hiciera falta un flujo de más de 240 s, la respuesta no es
  subir el timeout: es separar el trabajo en una operación asíncrona y consultar
  su estado por una ruta corta.

### 1.2. MCP sin sesión

El servidor registra `MapMcp("/mcp")` con `RequireAuthorization()` y el
transporte en modo `Stateless`. En este modo cada petición se autentica y se
atiende por separado, así que escala horizontalmente sin *sticky sessions* ni un
almacén de sesiones compartido. La contrapartida es explícita:

- No se usan peticiones servidor → cliente (`sampling`, `elicitation`) ni
  notificaciones espontáneas. No hay sesión viva donde enviarlas.
- La identidad del llamante viaja en el token de cada petición. Las tools
  reciben `ClaimsPrincipal` y filtran por propietario; no hay identidad de
  sesión que reutilizar.
- Un cliente no puede asumir que dos llamadas consecutivas caen en la misma
  réplica. No hay estado en memoria entre ellas.
- El modo stateless desactiva las rutas heredadas de SSE de MCP (`/sse` y
  `/message`); el endpoint SSE de negocio (`/api/pedidos/{id}/eventos`) es otro
  contrato y no depende de MCP.

### 1.3. Reconexión

El contrato actual del endpoint SSE no envía `id` en los eventos. Sin
`Last-Event-ID`, una reconexión no puede reanudar «desde el último evento»: el
cliente debe volver a pedir el pedido completo y tratar el snapshot como
idempotente. Es una decisión consciente para el alcance actual:

1. Al abrir o reabrir, el cliente pide `GET /api/pedidos/{id}/eventos`.
2. Descarta el estado visual anterior y aplica el snapshot recibido.
3. Si el flujo se corta, reintenta con backoff exponencial y jitter (por
   ejemplo, 1, 2, 4 y 8 segundos, con un máximo), no en bucle inmediato.
4. Si recibe `401`, detiene los reintentos y renueva la credencial; reintentar
   sin token solo gasta cuota y llena los logs.
5. Si el pedido ya no existe o no pertenece al usuario, la respuesta es `404` y
   no se reintenta.

El cliente MCP sigue la misma regla: como no hay sesión, reintentar una tool es
volver a enviar la petición con su token. La reconexión de transporte del SDK no
sustituye a la autorización; cada nuevo intento vuelve a pasar por el esquema de
autenticación.

### 1.4. `SseParser` en MAUI

El cliente .NET MAUI usa `HttpClient` y el parser del *runtime*
(`System.Net.ServerSentEvents`) en lugar de leer líneas con `ReadLineAsync`:

```csharp
using System.Net.ServerSentEvents;

using var request = new HttpRequestMessage(HttpMethod.Get, uri);
request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

using var response = await httpClient.SendAsync(
    request,
    HttpCompletionOption.ResponseHeadersRead,
    cancellationToken);

response.EnsureSuccessStatusCode();

await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
{
    switch (item.EventType)
    {
        case "pedido":
        case "estado":
            ApplyEvent(item.Data);
            break;
        case "heartbeat":
            MarkConnectionAlive();
            break;
    }
}
```

Reglas de cliente:

- **`ResponseHeadersRead`**: sin él, `HttpClient` intenta leer todo el cuerpo
  antes de devolver el control y el flujo se convierte en una espera sin fin.
- **Un `CancellationToken` por pantalla o por suscripción**: al salir de la
  vista, cancelar y liberar respuesta y stream. Un flujo abandonado mantiene una
  conexión y un hilo de lectura.
- **No usar el `Timeout` de `HttpClient` como temporizador del flujo**: el flujo
  es largo por diseño. El corte se controla con el token de la vista y con la
  detección de heartbeat ausente; para el cliente de streaming se configura
  `Timeout = Timeout.InfiniteTimeSpan` y se envuelve la llamada en un token con
  el límite que corresponda.
- **No interpretar el heartbeat como negocio**: no se muestra ni se guarda; solo
  actualiza la marca de «conexión viva».
- **Renovar el token fuera del bucle de eventos**: si expira, se corta el flujo,
  se renueva y se vuelve a abrir; no se reutiliza un token caducado.
- **Procesar en el hilo de UI con cuidado**: `await foreach` ya vuelve al
  contexto capturado en MAUI; si el parseo es pesado, se hace fuera y se publica
  el resultado con el dispatcher.

## 2. Qué está implementado y qué no

| Pieza | Estado | Evidencia |
|---|---|---|
| `GET /api/pedidos/{id}/eventos` con `TypedResults.ServerSentEvents` | Validado (local) | `OrderEventsEndpointsTests` |
| Heartbeat y cancelación del flujo | Validado (local) | `OrderEventsEndpointsTests` |
| `/mcp` con autenticación y dos tools de lectura | Validado (local) | `McpToolsTests` |
| Despliegue en ACA con estas restricciones | Diseño | Esta nota; sin despliegue |
| Cliente MAUI con `SseParser` | Diseño | Esta nota; sin integración validada |

«Validado (local)» significa que los comandos de verificación del repositorio
pasan en este equipo, no que se hayan medido en ACA ni en un dispositivo MAUI.
La evidencia de este lote son, ejecutados el 2026-12-12 sobre la rama
`feat/sse-mcp`:

```bash
dotnet restore EcommerceApi.sln
dotnet build EcommerceApi.sln -c Release --no-restore
dotnet test EcommerceApi.sln -c Release --no-build --no-restore
dotnet format EcommerceApi.sln --verify-no-changes --no-restore
```

## 3. Referencias

- [Ingress en Azure Container Apps](https://learn.microsoft.com/en-us/azure/container-apps/ingress-overview): timeout de 240 s y cabeceras del proxy.
- [`TypedResults.ServerSentEvents`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.http.typedresults.serversentevents?view=aspnetcore-10.0): resultado tipado para `text/event-stream`.
- [`SseParser`](https://learn.microsoft.com/en-us/dotnet/api/system.net.serversentevents.sseparser?view=net-10.0): parser de eventos del *runtime*.
- [Transportes del SDK de MCP para C#](https://csharp.sdk.modelcontextprotocol.io/v1/concepts/transports/transports.html): Streamable HTTP y SSE heredado.
- [`HttpServerTransportOptions`](https://csharp.sdk.modelcontextprotocol.io/v2/api/ModelContextProtocol.AspNetCore.HttpServerTransportOptions.html): modo de sesión y `Stateless`.
- [Modo stateless del SDK](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/stateless/stateless.md): qué se pierde y qué se gana.
- [`HttpClient.SendAsync` con `HttpCompletionOption`](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.sendasync?view=net-10.0): lectura en streaming.
