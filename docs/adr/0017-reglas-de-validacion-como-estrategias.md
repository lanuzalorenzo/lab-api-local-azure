# ADR-0017 — Reglas de validación como estrategias

> **Estado:** Aceptada · 2026-12-19
> **Ámbito:** validación del contrato `OrderCreatedV1` en `ProcessOrderHandler`.
> **Evidencia:** [`OrderMessageRules.cs`](../../EcommerceApi.Application/OrderProcessing/OrderMessageRules.cs), [`OrderProcessingServiceCollectionExtensions.cs`](../../EcommerceApi.Infrastructure/Processing/OrderProcessingServiceCollectionExtensions.cs) y [`OrderMessageRulesTests.cs`](../../tests/EcommerceApi.UnitTests/Application/OrderMessageRulesTests.cs).
> **Relacionada con:** [ADR-0002](0002-capas-y-regla-de-dependencias.md), [ADR-0009](0009-como-se-prueba-la-mensajeria-en-local.md) y [Patrones de diseño](../patrones-diseno.md).

## 1. Contexto

El consumidor de `OrderCreatedV1` debe rechazar un mensaje inválido informando de
todos sus errores, no solo del primero. La validación cubre cuatro bloques
independientes: identidad del mensaje frente al `messageId` del broker, cabecera
del pedido, líneas y total.

Si los bloques viven en un único método condicional, el handler mezcla el
recorrido de consumo con cada regla, las pruebas necesitan mensajes compuestos y
añadir una comprobación obliga a editar el flujo principal. El orden de las
comprobaciones no forma parte del contrato: lo que importa es reunir todas.

## 2. Decisión

**Extraer cada bloque a `IOrderMessageRule` y ejecutar todas las estrategias desde
`ProcessOrderHandler`.**

| Pieza | Decisión |
|---|---|
| Contrato | `IOrderMessageRule.Validate(OrderCreatedV1, string)` devuelve los errores como cadenas |
| Reglas | `MessageIdentityRule`, `OrderHeaderRule`, `OrderItemsRule` y `OrderTotalRule` |
| Composición | `OrderMessageRules.Default` es la lista única y `AddOrderProcessing` registra el handler y esas reglas en ambos hosts |
| Consumo | `ProcessOrderHandler` recibe `IEnumerable<IOrderMessageRule>`, las ejecuta todas y acumula los errores antes de continuar |

Decisiones concretas:

- **Las reglas son puras y sin estado.** No dependen de SQLite, del reloj ni del
  logger; cada una se prueba con su mensaje.
- **Un mensaje con varios fallos devuelve todos.** El handler no corta en el
  primer error ni usa excepciones para el rechazo esperado.
- **La lista de reglas tiene una sola fuente.** La API y la Function llaman a
  `AddOrderProcessing`; ninguna enumera las reglas concretas por su cuenta.
- **El handler exige al menos una regla.** Sin estrategias no hay validación que
  ejecutar, así que falla al construirse en lugar de aceptar cualquier mensaje.

## 3. Alternativas consideradas

| Opción | Motivo para descartarla |
|---|---|
| Método único con condicionales | Acopla cada bloque al handler y las pruebas a mensajes compuestos; añadir una regla modifica el flujo principal |
| Chain of Responsibility | El requisito es informar de todos los errores; una cadena que corta en el primer fallo deja errores ocultos y el orden no debe decidir el resultado |
| Mediator o pipeline de validadores | Añade una capa de despacho y convenciones para cuatro bloques sin comportamiento transversal que lo justifique |
| Librería externa de validación | No aporta nada que estos cuatro contratos no cubran y suma una dependencia al arranque |

## 4. Consecuencias

### Positivas

- Cada regla se aísla y se prueba sin montar el consumidor ni la base de datos.
- El handler acumula los resultados y mantiene el contrato de rechazo con todos
  los errores.
- Los hosts comparten la misma composición y no pueden registrar reglas distintas
  por descuido.

### Negativas y límites

- Hay más tipos y un registro que mantener; con una única comprobación trivial
  sería indirección innecesaria.
- Las reglas no se ejecutan en un orden contractual ni comparten estado: si una
  validación futura necesitara el resultado de otra o acceso a infraestructura,
  esta forma dejaría de encajar.

## 5. Cuándo revisar esta decisión

- Si una regla necesita orden, cancelar las siguientes o consultar un servicio
  externo: el contrato síncrono y sin estado ya no alcanza.
- Si la validación vuelve a ser una comprobación trivial, valorar eliminarla y
  dejar el handler sin la colección.
- Si aparece un comportamiento transversal para todas las reglas, como métricas
  o trazas por regla, revisar si basta un decorador o si conviene otra composición.
