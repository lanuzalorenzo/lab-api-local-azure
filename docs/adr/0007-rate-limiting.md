# ADR-0007 — Rate limiting global por IP: umbral de laboratorio, no barrera de producción

> **Estado:** Aceptada · 2026-11-05 · actualizada el 2026-12-23 (`Retry-After` y SLO local)
> **Ámbito:** middleware de rate limiting del paquete `LL.Security` (`AddRemoteIpRateLimiting`) y `OnRejected` configurados en [`EcommerceApi/Program.cs`](../../EcommerceApi/Program.cs), límites operativos de [`docs/api.md`](../api.md) y tabla de capacidades.
> **Evidencia:** medición del 2026-12-23 contra una imagen local construida desde `6d61462` más los cambios del 2026-12-23: ráfaga secuencial de 130 peticiones (120 `200`, `429` desde la 121 con `Retry-After: 60`), recuperación, `X-Forwarded-For` y carga con k6 a 1, 10 y 50 peticiones por segundo (0 `5xx`, todos los `429` con `Retry-After` de 1–60 s). Registrada en el portfolio: [`2026-12-23-11-api-rate-limit-slo`](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-rate-limit-slo/README.md). Mediciones previas del 2026-11-05: [`2026-11-05-11-api-rate-limit`](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-05-11-api-rate-limit/README.md) y [`2026-11-05-11-api-rate-limit-carga`](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-11-05-11-api-rate-limit-carga/README.md).
> **Relacionada con:** [ADR-0005](0005-observabilidad.md) y [ADR-0006](0006-imagen-de-contenedor.md).

Un límite de peticiones es como el aforo de una sala: fija cuántos caben y deja fuera al que insiste, sin prometer que la sala aguante un incendio. Este documento fija que el aforo es de 120 peticiones por minuto y por IP, dónde se aplica y qué NO se puede afirmar con él. Es un control de laboratorio: no sustituye a un gateway ni a un WAF.

## 1. Contexto

La API se expone sin API Management ni WAF delante. El middleware de rate limiting se registra con `AddRemoteIpRateLimiting` del paquete `LL.Security` y se configura en `Program.cs`, pero no tenía decisión escrita: `docs/api.md` lo mencionaba como límite operativo y `RateLimitTests` comprobaba el `429` a través de `WebApplicationFactory`, que valida el comportamiento del middleware y no su efecto sobre un cliente real.

OWASP API4 (Unrestricted Resource Consumption) y el threat model del repositorio lo clasifican como **Parcial**: hay un límite global, no cuotas por usuario ni por endpoint, y no hay calibración. Sin embargo, «existe un limiter» y «el límite corta donde dice» son afirmaciones distintas; hasta el 2026-11-05 solo la primera estaba probada contra un proceso en ejecución.

La medición del 2026-11-05 dejó dos huecos: el `429` no llevaba `Retry-After`, así que el cliente no sabía cuándo reintentar, y no había un SLO local escrito contra el que comparar las latencias y los estados. El 2026-12-23 se añadió `OnRejected` tras `AddRemoteIpRateLimiting` y se midió un SLO de laboratorio explícito.

El coste de la decisión es cero en infraestructura: el limiter vive en el proceso y no necesita servicios externos. Ese es justamente el motivo de que no deba confundirse con protección de producción: el estado se pierde al reiniciar el proceso, no se comparte entre instancias y no distingue usuarios.

## 2. Decisión

1. **Middleware global, no por endpoint.** `AddRateLimiter` define un `GlobalLimiter` y `UseRateLimiter()` se registra **antes** de autenticación y autorización. Las peticiones anónimas consumen cuota igual que las autenticadas, y `GET /health` también cuenta; los preflight CORS quedan fuera porque `UseCors` los responde antes de llegar al limiter.
2. **Partición por IP de conexión.** La clave es `context.Connection.RemoteIpAddress`, con `unknown` como respaldo. No se configura `UseForwardedHeaders`: las cabeceras del cliente no crean particiones nuevas.
3. **Ventana fija de un minuto, 120 peticiones, sin cola.** `FixedWindowRateLimiterOptions` con `PermitLimit = 120`, `Window = 1 min` y `QueueLimit = 0`. La petición 121 se rechaza en el acto; no espera turno.
4. **Rechazo con `429`, cuerpo vacío y `Retry-After`.** El paquete `LL.Security` fija `RejectionStatusCode = 429`. Un `PostConfigure<RateLimiterOptions>` añade `OnRejected`, lee `MetadataName.RetryAfter` del lease (tiempo restante de la ventana fija), escribe `Retry-After` en segundos con `Math.Ceiling` acotado a 1–60 y no escribe cuerpo: la respuesta conserva `Content-Length: 0` y las cabeceras de seguridad globales. El valor es un entero decimal en formato invariante, como pide la cabecera HTTP.
5. **Etiqueta de laboratorio explícita.** El código y la documentación declaran que el límite no sustituye a un gateway o un WAF. Un valor por defecto de 120/min no se presenta como calibrado.
6. **SLO local escrito, no contrato de producción.** Bajo una sola instancia local y `GET /health`, con carga de 10 y 50 peticiones por segundo durante 50 s: 0 respuestas `5xx` y 0 estados fuera de `200`/`429`; 100 % de los `429` con `Retry-After` entero entre 1 y 60 s; p95 de `200` ≤ 25 ms y p95 de `429` ≤ 10 ms. La línea base de 1 petición/s durante 20 s debe ser todo `200`. El SLO no fija que 120/min sea el umbral adecuado para producción.

## 3. Alternativas descartadas

| Alternativa | Por qué no |
|---|---|
| Token bucket o ventana deslizante | Reparte mejor las ráfagas, pero exige más estado y afinar parámetros; en un laboratorio sin carga real el beneficio no es medible. |
| Cuota por usuario o por endpoint | Necesita identidad resuelta antes del middleware y un mapa de costes por ruta que hoy no existe; daría una apariencia de control más fina sin datos que la sostengan. |
| Cola mayor que cero | Convierte el exceso en latencia: el cliente cree que va bien mientras el sistema acumula trabajo. Ocultar saturación no es protegerla. |
| APIM o WAF desde el primer día | Coste y dependencia de despliegue para un laboratorio que corre en un portátil; entrará cuando exista un entorno desplegado. |
| Límites ponderados por coste de endpoint | Requiere medir el coste de cada operación; hoy 120/min es una cifra única para todas. |
| `Retry-After` fijo de 60 s | Es más simple, pero sobrestima la espera cuando queda poco para cerrar la ventana; se prefiere el tiempo restante redondeado hacia arriba. |

## 4. Consecuencias

Medido el 2026-12-23 contra un contenedor local propio de la medición (commit `6d61462` más los cambios del 2026-12-23), con `GET /health`, una ráfaga secuencial, una línea base y dos escenarios de carga k6 de 50 s:

| Hecho | Observación |
|---|---|
| Cuota exacta | 120 respuestas `200`; la primera `429` en la petición 121 y 10 `429` en la ráfaga de 130 |
| Reinicio de la ventana | 3 de 3 `200` tras 62 s |
| Cuerpo y cabeceras del `429` | `Content-Length: 0`, cuerpo de 0 bytes, `Retry-After: 60` en el primer rechazo y cabeceras de seguridad globales |
| Línea base (1 petición/s, 20 s) | 20 `200`, sin `429` ni `5xx`; p95 de `200` 9,51 ms (máximo 57,29 ms) |
| Carga a 10 peticiones/s (50 s) | 501 peticiones: 120 `200` y 381 `429`, 0 de otros estados o `5xx`; 381/381 `429` con `Retry-After` válido; p95 de `200` 2,30 ms y de `429` 1,46 ms |
| Carga a 50 peticiones/s (50 s) | 2 501 peticiones: 120 `200` y 2 381 `429`, 0 de otros estados o `5xx`; 2 381/2 381 `429` con `Retry-After` válido; p95 de `200` 2,65 ms y de `429` 1,28 ms |
| Clave de partición | Tres `X-Forwarded-For` inventadas siguieron recibiendo `429` |
| SLO local | Cumplido en los dos escenarios de carga; k6 marca los `429` como `http_req_failed` porque su estado esperado por defecto es `200`, y el script comprueba aparte que solo haya `200`/`429` |

Las peticiones de carga ya no incluyen una sonda previa de salud que consuma cupo; por eso las aceptadas son 120 y no 119 como en la medición del 2026-11-05. Los totales de 501 y 2 501 incluyen la deriva normal de k6 durante 50 s.

Lo anterior confirma el umbral, la clave, la cabecera de reintento y el SLO local, no la robustez en producción. Consecuencias asumidas:

- **NAT e IP compartida.** Varios usuarios detrás de la misma salida consumen la misma cuota. Es el precio de no tener identidad antes del limiter.
- **Ventana fija en el borde.** Hasta 120 peticiones al final de un minuto y 120 al principio del siguiente. Es una propiedad de `FixedWindowRateLimiter`, no un fallo; no se midió.
- **`Retry-After` sin jitter.** Todos los clientes rechazados en la misma ventana reciben el mismo valor, el techo del tiempo restante de la ventana fija, y pueden reintentar a la vez al abrirse. No hay backoff coordinado ni distribución aleatoria.
- **Estado local.** Cada instancia tendría su propia cuota; escalar horizontalmente multiplica el límite efectivo.
- **Sin cuotas por usuario.** Un token válido puede consumir la cuota de todos.
- **Umbral no calibrado.** El SLO local cubre 10 y 50 peticiones/s sobre `/health` en una sola instancia: no mide coste por endpoint ni latencia de un entorno desplegado, así que 120/min sigue sin ser una cifra de producción.
- **`/health` incluido.** Un monitor que sondea demasiado rápido también puede recibir `429`.

## 5. Criterio para revisarla

Esta ADR se revisa cuando ocurra cualquiera de estas condiciones:

1. **Hay un proxy inverso o balanceador delante.** Entonces `RemoteIpAddress` deja de ser la IP del cliente: o se configura `UseForwardedHeaders` con orígenes conocidos, o el límite pasa al gateway. Sin ese paso, la decisión deja de ser válida.
2. **Hay tokens reales de Entra ID.** Con identidad disponible antes del limiter, se evalúa cuota por usuario además de por IP.
3. **Aparece un SLO de producción o cambia el coste por endpoint.** Ya hay un SLO local medido; si el SLO desplegado o el coste muestran que 120/min no es adecuado, se recalibra el umbral o se cambia a ventana deslizante/token bucket.
4. **Se despliega en más de una instancia.** El estado local deja de ser suficiente; el límite se mueve a un componente compartido.
5. **Aparece tráfico legítimo rechazado o reintentos sincronizados.** Se revisa el valor de 120/min y, si el `Retry-After` sin jitter provoca ráfagas, se acuerda con el cliente un reintento con espera aleatoria o se cambia a una ventana deslizante/token bucket.
6. **Los costes por endpoint divergen.** Si una operación cuesta órdenes de magnitud más que otra, se pondera por ruta en lugar de aplicar un global.

## 6. Referencias

- [`EcommerceApi/Program.cs`](../../EcommerceApi/Program.cs) — `AddRemoteIpRateLimiting`, `OnRejected` con `Retry-After` y `UseRateLimiter`.
- [`docs/api.md`](../api.md) — límites operativos y comportamiento del `429`.
- [`docs/threat-model-appsec.md`](../threat-model-appsec.md) — API4 y denegación de servicio.
- [`RateLimitTests`](../../tests/EcommerceApi.Tests/RateLimitTests.cs) — `429`, `Retry-After` entero de 1–60 s y cuerpo vacío.
- [Evidencia del SLO local, 2026-12-23](https://github.com/lanuzalorenzo/portfolio-ciberseguridad-lorenzo/blob/main/laboratorio-final/evidencias/2026-12-23-11-api-rate-limit-slo/README.md).
- [OWASP API Security Top 10 (2023), API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/)
