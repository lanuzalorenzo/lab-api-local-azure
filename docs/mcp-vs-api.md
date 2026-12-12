# MCP y API: dos superficies, un mismo contrato

> **Estado:** Parcial (2026-12-12): el servidor MCP y el flujo SSE tienen pruebas de integración locales; la operación en Azure Container Apps y el cliente MAUI siguen en diseño.
> **Ámbito:** qué aporta MCP, qué sigue siendo API HTTP y por qué el servidor MCP no sustituye a la API en `EcommerceApi`.
> **Relacionada con:** [Integración de IA](ai-integration.md), [Operación de SSE y MCP](operacion-sse-mcp.md) y [ADR-0013](adr/0013-sse-y-mcp-de-solo-lectura.md).

MCP es un protocolo abierto para que las aplicaciones de IA descubran y usen herramientas, recursos y prompts de servidores MCP. Una API es una interfaz de programación entre aplicaciones. No compiten: un servidor MCP puede apoyarse en una API. En este repositorio esa complementariedad es literal.

## Qué es una tool MCP aquí

El [PR #101](https://github.com/lanuzalorenzo/lab-api-local-azure/pull/101) añadió un servidor MCP de solo lectura. `CatalogTools` declara dos tools, `listar_productos` y `consultar_pedido` (`EcommerceApi/Mcp/CatalogTools.cs:9-42`), que reutilizan los puertos de aplicación `IGetProductsHandler` e `IGetOrderByIdHandler`; no hay ningún `ICreate*Handler` registrado en el servidor MCP. El host lo monta con `AddMcpServer()`, transporte HTTP en modo `Stateless` y `MapMcp("/mcp").RequireAuthorization()` (`EcommerceApi/Program.cs:114-118` y `:151`). Una tool MCP es, por tanto, una operación que un cliente de IA puede descubrir y llamar por JSON-RPC; no es una ruta REST nueva ni una segunda lógica de negocio.

## Qué sigue siendo API HTTP

El contrato HTTP de negocio está en [`docs/api.md`](api.md): la tabla de endpoints (líneas 75-85), la validación (117-160), el rate limit (103-104), la paginación (162-198) y los errores `ProblemDetails` (200 y siguientes). Ahí viven las escrituras (`POST /api/products`, `POST /api/orders`), la validación, los errores, el límite de cuerpo, el rate limit y la paginación. El flujo SSE de un pedido es otro contrato HTTP aparte: `GET /api/pedidos/{id}/eventos` con `text/event-stream` (`EcommerceApi/Controllers/OrderEventsController.cs:44-64`), heartbeat y el corte de 240 s de Azure Container Apps documentado en [`operacion-sse-mcp.md`](operacion-sse-mcp.md), líneas 22-39. La autenticación es la misma para todo: token Bearer en `/api/*` y en `/mcp` (`docs/api.md:33`).

## Por qué el servidor MCP no sustituye a la API

Porque su superficie es deliberadamente mínima: dos lecturas y ninguna escritura. El flujo SSE, por su parte, tampoco guarda historial de eventos, y el transporte MCP no mantiene sesión. La API sigue siendo la fuente de verdad y el contrato que usan los clientes que no son de IA; el servidor MCP es un adaptador para agentes.

En este repo el servidor MCP ni siquiera llama a la API por HTTP: comparte los handlers de aplicación, así que no hay dos implementaciones que puedan divergir. Añadir una tool de escritura ampliaría la superficie de ataque y obligaría a decidir qué contrato manda; por eso el [ADR-0013](adr/0013-sse-y-mcp-de-solo-lectura.md), líneas 26-58, la deja fuera. En el caso general, un servidor MCP puede usar una API por debajo; aquí usa los mismos puertos, pero la conclusión es la misma: MCP acerca la API a un cliente de IA, no la reemplaza.

