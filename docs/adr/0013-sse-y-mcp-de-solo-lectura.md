# ADR-0013 — SSE nativo y MCP de solo lectura para pedidos

> **Estado:** Aceptada · 2026-12-12
> **Ámbito:** contrato HTTP de eventos de pedido y superficie MCP del host.
> **Evidencia:** `EcommerceApi/Controllers/OrderEventsController.cs`, `EcommerceApi/Events`, `EcommerceApi/Mcp` y [`tests/EcommerceApi.Tests`](../../tests/EcommerceApi.Tests).
> **Relacionada con:** [ADR-0003](0003-cqrs-ligero-en-pedidos.md) y [Operación de SSE y MCP](../operacion-sse-mcp.md).

## 1. Contexto

El caso de uso necesita dos formas de lectura que no encajan en una respuesta
JSON corta:

- **Eventos de un pedido:** un cliente quiere ver el estado del pedido sin
  sondear `GET /api/orders/{id}` en bucle. La plataforma de destino es Azure
  Container Apps, cuya entrada HTTP corta las peticiones a los 240 segundos.
- **Consumo por agentes:** un cliente MCP necesita consultar catálogo y pedidos
  con la misma identidad y las mismas reglas de propiedad que la API REST.

Las dos piezas comparten una restricción: no deben abrir una segunda fuente de
verdad ni un camino de escritura paralelo. La autorización por objeto vive en los
puertos de aplicación (`IOrderReadModel`), así que el transporte solo puede
reutilizarla.

## 2. Decisión

**SSE nativo para el flujo de un pedido y MCP stateless de solo lectura.**

| Pieza | Decisión |
|---|---|
| Transporte SSE | `GET /api/pedidos/{id}/eventos` con `TypedResults.ServerSentEvents` y `SseItem<OrderEvent>` |
| Contenido | Evento `pedido` (snapshot), evento `estado` y `heartbeat` cada 15 s |
| Corte | El cliente reconecta antes de los 240 s de ACA; no se promete reanudación con `Last-Event-ID` |
| MCP | `MapMcp("/mcp").RequireAuthorization()` con `ModelContextProtocol.AspNetCore` 2.4.1 |
| Sesión MCP | `WithHttpTransport(options => options.Stateless = true)`; sin estado entre peticiones |
| Tools | `listar_productos` y `consultar_pedido`, ambas de lectura |
| Identidad | `ClaimsPrincipal` en cada petición; `consultar_pedido` filtra por el usuario del token |

Decisiones concretas:

- **El endpoint SSE reutiliza `IGetOrderByIdHandler`.** Un pedido ajeno responde
  `404` antes de abrir el flujo, igual que `GET /api/orders/{id}`.
- **No hay tools de escritura.** No se registra ningún `ICreate*Handler` en el
  servidor MCP; el catálogo de tools se limita a las dos lecturas.
- **El repo elige MCP stateless de forma explícita** (`WithHttpTransport(options => options.Stateless = true)`). Es el modo que escala con varias réplicas sin *sticky sessions* ni almacén de sesiones. La contrapartida —sin `sampling`/`elicitation` ni notificaciones espontáneas— es aceptable porque las tools son peticiones cortas.
- **La versión del SDK queda fijada en el centro de paquetes.** La transitiva
  `Microsoft.Bcl.Cryptography` se fija en `10.0.16` para no arrastrar la versión
  con `GHSA-jhxf-6qff-p2jg`.

## 3. Alternativas consideradas

| Opción | Motivo para descartarla |
|---|---|
| SignalR o WebSocket | Añade un protocolo y un hub para un flujo de solo servidor → cliente; SSE es texto plano sobre HTTP |
| Sondeo periódico del cliente | Gasta cuota y añade latencia sin mejorar el contrato |
| SSE con reanudación por `Last-Event-ID` | Exige almacenar historial de eventos por pedido; el snapshot actual es barato e idempotente |
| MCP con sesiones | Obliga a afinidad de réplica o a un almacén de sesiones compartido; no hay necesidad de mensajes servidor → cliente |
| Servicio MCP separado | Duplica autenticación, despliegue y observabilidad para dos tools de lectura |
| Tools MCP de escritura | Amplía la superficie de ataque sin un caso de uso aprobado |

## 4. Consecuencias

### Positivas

- Un solo contrato de autorización por objeto para REST, SSE y MCP.
- El flujo SSE no necesita infraestructura adicional: usa el *runtime* de .NET 10.
- El servidor MCP escala horizontalmente sin sesiones ni almacén compartido.
- Las pruebas de integración cubren contenido, eventos, heartbeat, cancelación,
  autenticación y las dos tools.

### Negativas y límites

- Sin historial de eventos, una reconexión reinicia el snapshot; el cliente debe
  tratar los eventos como idempotentes.
- El flujo no puede durar más de 240 s por conexión en ACA; la reconexión es
  parte del contrato operativo, no un extra.
- MCP stateless no puede iniciar peticiones hacia el cliente.
- La nota de operación queda en estado **Diseño** hasta validar ACA y un cliente
  MAUI real.

## 5. Cuándo revisar esta decisión

- Si el flujo necesita reanudación exacta o varios consumidores por pedido.
- Si aparece una tool MCP de escritura con caso de uso y controles aprobados.
- Si el cliente MCP necesita `sampling`, `elicitation` o notificaciones
  espontáneas.
- Si ACA deja de imponer el corte de 240 s o se elige otro alojamiento.
