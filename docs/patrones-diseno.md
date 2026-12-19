# Patrones de diseño en el flujo de pedidos

> **Estado:** Validado (local, 2026-12-19). Las cuatro piezas están implementadas y la suite de [`EcommerceApi.sln`](../EcommerceApi.sln) pasa en local; el broker real de Azure Service Bus y el despliegue quedan fuera de esta validación.
> **Ámbito:** patrones aplicados al flujo `OrderCreatedV1` y cuándo no usarlos.
> **Evidencia:** [`OrderMessageRulesTests`](../tests/EcommerceApi.UnitTests/Application/OrderMessageRulesTests.cs), [`ProcessOrderHandlerTests`](../tests/EcommerceApi.UnitTests/Application/ProcessOrderHandlerTests.cs), [`OrderProcessingCompositionTests`](../tests/EcommerceApi.Tests/OrderProcessingCompositionTests.cs) y [ADR-0017](adr/0017-reglas-de-validacion-como-estrategias.md).
> **Relacionada con:** [Registro de ADR](adr/README.md), [Capacidades](capacidades.md) y [Referencia de la API](api.md).

Un pedido recorre varias piezas: se crea, se guarda junto a un mensaje de salida, se publica y se consume sin repetir efectos. En ese recorrido hay cuatro patrones aplicados a problemas concretos. No son una colección de ejemplos: cada uno sustituye una variación real o una dependencia que conviene aislar, y el resto se queda fuera hasta que aparezca la necesidad.

## Strategy: reglas de validación

**Problema.** El consumidor valida el contrato `OrderCreatedV1` con reglas que crecen por bloques —identidad del mensaje, cabecera del pedido, líneas y total— y necesita devolver todos los errores de una vez.

**Aplicación.** `EcommerceApi.Application/OrderProcessing/OrderMessageRules.cs` define `IOrderMessageRule` y cuatro reglas independientes. `ProcessOrderHandler` recibe la colección, ejecuta todas y acumula sus resultados antes de rechazar el mensaje. `OrderProcessingServiceCollectionExtensions.AddOrderProcessing` registra el handler y las reglas desde `OrderMessageRules.Default`; los dos hosts llaman a ese método para no enumerar las reglas por separado ([ADR-0017](adr/0017-reglas-de-validacion-como-estrategias.md)).

**Prueba.** `OrderMessageRulesTests` comprueba cada regla y el mensaje válido; `ProcessOrderHandlerTests.HandleAsync_WithSeveralInvalidFields_ReportsEveryError` comprueba que un mensaje con varios fallos devuelve todos; `OrderProcessingCompositionTests.ApiHost_ComposesTheHandlerWithTheDefaultRules` resuelve el handler y las reglas desde la composición del host.

**Cuándo no usarlo.** Una sola comprobación o un flujo que debe cortar en el primer fallo no necesita estrategias: añaden clases y indirección sin mejorar la lectura. Si las reglas dependen del orden, tampoco encajan como estrategias independientes.

## Repository: persistencia de idempotencia

**Problema.** El handler necesita saber si un `messageId` ya se procesó sin acoplarse a SQLite ni a su esquema.

**Aplicación.** `IProcessedMessageStore` vive en `Application`; `SqliteProcessedMessageStore` es el adaptador de persistencia en `Infrastructure`. El handler depende de la interfaz y las pruebas unitarias usan `FakeProcessedMessageStore`.

**Prueba.** `SqliteOutboxTests.ProcessedMessageStore_IsIdempotent` ejecuta el repositorio real sobre SQLite; `ProcessOrderHandlerTests` cubre el consumo duplicado con el doble.

**Cuándo no usarlo.** Un acceso trivial sin variación ni necesidad de prueba aislada no justifica una interfaz. Un repositorio genérico esconde operaciones con significado y suele sobrar.

## Adapter: transporte y publicación

**Problema.** El caso de uso no debe conocer Service Bus ni el formato de sus mensajes, pero el sistema sí necesita hablar con ese transporte.

**Aplicación.** `ProcessOrderFunction` deserializa el trigger y delega en `IProcessOrderHandler`. En la salida, `IEventPublisher` separa el outbox de sus destinos: `LoggingEventPublisher` registra en local y `ServiceBusEventPublisher` construye el mensaje de Azure Service Bus.

**Prueba.** `PublisherCompositionTests` comprueba qué publicador resuelve cada modo y publica contra el emulador de Service Bus. El camino con broker real queda fuera de la suite normal, como declara su ADR.

**Cuándo no usarlo.** Si solo hay una implementación y el contrato externo no va a cambiar, el adaptador puede ser una capa vacía. Tampoco conviene mezclar en él reglas de negocio.

## Mapper explícito: dominio y contrato versionado

**Problema.** El evento de dominio no debe conocer el contrato de integración ni contaminarse con su versión.

**Aplicación.** `OrderCreatedMapping` traduce `OrderPlacedDomainEvent` a `OrderCreatedV1` en `EcommerceApi.Application/Orders/OrderCreatedMapping.cs`, con el identificador de mensaje y las líneas ya calculadas.

**Prueba.** `CreateOrderHandlerTests.HandleAsync_WritesTheOutboxMessageInTheSameTransaction` deserializa el payload y comprueba los campos del contrato.

**Cuándo no usarlo.** Copiar un objeto a otro sin transformación ni frontera de versión no pide un mapper: añade código duplicado y un lugar más que mantener.

## Decisiones que no se aplicaron

- **Chain of Responsibility:** la validación debe agregar errores, no cortar en el primero; no hay middleware propio que lo justifique.
- **CQRS, Mediator, bus interno y factorías:** no hay un problema actual que pague su indirección. Los handlers explícitos y el outbox ya separan escritura, lectura y entrega.
- **Facade:** el flujo no oculta varios subsistemas; `IProcessOrderHandler` ya es una frontera pequeña.

La suite completa se ejecutó en local el 2026-12-19 con `dotnet test EcommerceApi.sln -c Release`: sin fallos. Las pruebas de mensajería contra el emulador viven fuera de la suite normal y no se presentan como ejecutadas aquí.
