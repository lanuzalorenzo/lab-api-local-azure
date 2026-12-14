# Runbook: Defender for APIs sobre Azure API Management

> **Estado:** Runbook preparado (validación estática; sin desplegar). La colección `Microsoft.Security/apiCollections` está declarada en [`infra/apim.bicep`](../../infra/apim.bicep) y la plantilla compila, pasa el linter y la comprobación de nombres. **No se ha activado ningún plan, no se ha creado ninguna colección y no se ha consultado ninguna alerta en Azure:** los pasos de despliegue, prueba y limpieza quedan pendientes de presupuesto y autorización.
> **Ámbito:** [`infra/apim.bicep`](../../infra/apim.bicep) y el procedimiento de [`apim.md`](apim.md); el plan de Defender for APIs se activa a nivel de suscripción, fuera de la plantilla.
> **Evidencia:** validación estática local del 2026-12-14 en §6; precios de la Azure Retail Prices API consultados el 2026-12-14 en §4.
> **Relacionado con:** [`apim.md`](apim.md), [`infra/apim.bicep`](../../infra/apim.bicep), [ADR-0014](../adr/0014-apim-optin-sku-developer.md), [Capas gratuitas y de pago](../plataforma-gratis-y-pago.md), [Pruebas con Entra ID](../azure-ad-tests.md) y [`defender-for-containers.md`](defender-for-containers.md).

Defender for APIs es una alarma sobre la puerta, no la puerta: avisa de patrones raros, pero no sustituye a la autenticación ni al límite de peticiones. Este runbook explica qué se activa, cuánto cuesta y cómo se apaga.

Defender for APIs no sustituye a la puerta de API Management: añade una capa de detección sobre el tráfico que ya pasa por ella. La puerta decide quién entra y con qué límites; Defender observa lo que ocurre dentro y avisa cuando el patrón se sale de lo normal. Este runbook deja claro qué se activa, qué se declara en la plantilla, cuánto cuesta, cómo se comprobaría y cómo se apaga. La capa de API Management sigue siendo opt-in y esta capa de detección también: ninguna de las dos se enciende con el despliegue por defecto, que mantiene coste cero.

## 1. Qué configura

Defender for APIs se compone de dos pasos que no hay que confundir:

1. **El plan de suscripción.** Se activa en Microsoft Defender for Cloud para toda la suscripción. Elige un plan de precio `P1` a `P5`; por defecto las suscripciones se activan en el plan `P1`, con una entitlement de 1 millón de llamadas API al mes y posible exceso. El plan se factura aparte y no se crea desde `infra/apim.bicep`.
2. **La incorporación de la API.** La API de API Management se inscribe como colección de Defender for APIs. En este repositorio esa inscripción sí está declarada en la plantilla, pero solo tiene efecto de protección cuando el plan anterior está activo.

| Pieza | Dónde vive | Qué hace | Estado |
|---|---|---|---|
| Plan Defender for APIs | Suscripción de Azure, fuera de la plantilla | Habilita detección, recomendaciones e insights para las APIs incorporadas de la suscripción | Diseño; no activado |
| Colección de API | `infra/apim.bicep`, recurso `defenderApiCollection` | Inscribe la API `EcommerceApi` en Defender for APIs | Runbook preparado; validación estática |
| API Management | [`apim.md`](apim.md), `infra/apim.bicep` | Publica `GET /api/products`, `GET /api/orders` y `POST /api/orders` con política JWT y límite de 120 llamadas por minuto | Runbook preparado; sin desplegar |
| Alertas | Defender for Cloud y portal de API Management | Detección de anomalías de tráfico y de indicadores de ataque | Diseño; sin alertas reales |

El recurso de colección se declara así:

```bicep
resource defenderApiCollection 'Microsoft.Security/apiCollections@2023-11-15' = {
  name: names.api
  scope: apimService
}
```

El nombre de la colección es el identificador de revisión de la API, no el nombre completo del servicio. En la plantilla, `names.api` se forma con el mismo patrón que el resto de nombres y, con los valores por defecto, es `api-ecomlab-dev-weu-ecom`. La plantilla no declara el plan de suscripción ni crea asignaciones de rol.

Defender for APIs descubre y analiza APIs REST. No incorpora APIs expuestas por el gateway autohospedado de API Management ni APIs gestionadas con *workspaces*. La API de este laboratorio es REST y usa el gateway gestionado, así que entra en el alcance previsto.

## 2. Requisitos previos

1. Suscripción de Azure con `az login` activo y permisos suficientes. Para activar el plan hacen falta permisos de propietario, colaborador o administrador de seguridad sobre la suscripción; para incorporar la colección, además, un rol con acceso de API Management Service Contributor sobre el servicio o el grupo de recursos.
2. La capa de API Management desplegada y en estado `Succeeded`, siguiendo [`apim.md`](apim.md) §4. Este runbook no repite la creación del servicio; la da por hecha.
3. Un backend HTTPS público que responda en `/api/products` y `/api/orders`, tal como exige `apim.md`. La plantilla de APIM no integra VNet y no alcanza el App Service privado de `main.bicep`.
4. Autorización explícita de gasto del propietario de la suscripción, presupuesto con alerta y fecha de destrucción anotada. El plan se factura por suscripción y no desaparece al borrar el grupo de recursos.
5. Decisión escrita sobre el plan `P1` a `P5`. El plan por defecto es `P1`, con 1 millón de llamadas al mes; los límites de los demás planes y el precio de exceso hay que confirmarlos en la página de precios antes de elegir. Si no hay autorización para el coste del plan, no se activa: la colección declarada no protege por sí sola.
6. Un token válido para la prueba de humo, obtenido según [`azure-ad-tests.md`](../azure-ad-tests.md) §2, y `curl`/`jq` disponibles. El mismo emisor y la misma audiencia deben servir para APIM y para el backend.
7. Saber si el plan ya estaba activo en la suscripción antes de esta prueba. Si lo estaba, no se desactiva al final; si lo activa este runbook, se desactiva al cerrar la ventana. El plan es de suscripción y afecta a todas las APIs incorporadas, no solo a `rg-ecomlab-apim`.

## 3. Qué alertas ofrece y cómo se consultan

Defender for APIs genera alertas de distinto tipo. Las detecciones basadas en comportamiento comparan el tráfico con un histórico de hasta 30 días; por eso un laboratorio recién creado puede tardar en tener una línea base y no debe esperarse una alerta inmediata de cualquier tipo.

| Alerta documentada (identificador) | Qué indica | Gravedad |
|---|---|---|
| `API_PopulationSpikeInAPITraffic` | Pico anómalo de tráfico a un endpoint para el conjunto de IPs | Informativa |
| `API_SpikeInAPITraffic` | Pico anómalo desde una sola IP | Informativa |
| `API_SpikeInPayload` | Cuerpo o respuesta anormalmente grande entre una IP y un endpoint | Informativa |
| `API_SpikeInLatency` | Latencia anómala para una IP y un endpoint (vista previa) | Informativa |
| `API_SprayInRequests` | Una IP llama a muchas APIs o endpoints distintos | Informativa |
| `API_ParameterEnumeration` | Una IP enumera parámetros de un endpoint | Informativa |
| `API_DistributedParameterEnumeration` | Varias IPs en conjunto enumeran parámetros | Informativa |
| `API_UnseenParamType` | Parámetro con un tipo de dato poco probable | Informativa |
| `API_UnseenParam` | Parámetro no visto antes en las llamadas al endpoint | Informativa |
| `API_AccessFromTorExitNode` | Acceso desde un nodo de salida de Tor | Media |
| `API_AccessFromSuspiciousIP` | IP marcada por inteligencia de amenazas | Alta |
| `API_AccessFromSuspiciousUserAgent` | *User-Agent* anómalo compatible con un intento de ejecución remota | Media |

Las alertas de API no son las mismas que las recomendaciones de postura. Una API externa, sin autenticación o sin tráfico aparece en recomendaciones e inventario, no necesariamente como alerta. Defender for APIs tarda hasta 30, 40 o 50 minutos en mostrar insights, recomendaciones e inventario según la vista consultada; no prometas una ventana más corta.

### Consulta con CLI

Los comandos siguientes están documentados para Azure CLI y son de solo lectura. En este repositorio **no se han ejecutado**:

```bash
# Alertas del grupo de recursos del laboratorio
az security alert list \
  --resource-group rg-ecomlab-apim \
  --output table

# Salida completa para revisar el identificador y los detalles
az security alert list \
  --resource-group rg-ecomlab-apim \
  --output json

# Detalle de una alerta concreta
az security alert show \
  --resource-group rg-ecomlab-apim \
  --location westeurope \
  --name <alertName>
```

`az security alert show` exige `--location`. Revisa la salida JSON y filtra por los identificadores `API_` de la tabla; el nombre exacto del campo que los contiene puede variar entre versiones de la CLI. En el portal, las alertas están en **Microsoft Defender for Cloud > Security alerts** y también en **API Management > Security > Defender for Cloud**, en la sección de incidentes y alertas.

### Qué hacer ante una alerta

1. Anota la hora, el endpoint, el método, el código de respuesta, la IP, el *User-Agent* y el identificador de la alerta. No cambies el estado antes de tener esa foto.
2. Comprueba si el tráfico es de la prueba, del backend o de un cliente legítimo. Cruza la alerta con las métricas del gateway. La plantilla no configura diagnósticos ni reenvía logs a Log Analytics, así que la correlación es manual salvo que el backend publique sus propios logs.
3. Distingue un falso positivo de una detección real. Un pico de latencia o un cuerpo grande puede ser una prueba; una IP sospechosa o un *User-Agent* de ejecución remota exige mirar el endpoint y el backend antes de descartarlo.
4. Contén sin destruir evidencia. Si el patrón es real, valora revocar el secreto del cliente, ajustar la política de APIM, despublicar la operación afectada o cerrar el acceso del cliente. La plantilla no tiene WAF ni reglas de bloqueo por IP, así que bloquear una IP no es una acción disponible en esta capa.
5. Registra la decisión y actualiza el estado de la alerta. Los estados documentados para `az security alert update` son `dismiss`, `activate`, `resolve` e `inProgress`; usa el que corresponda después del triaje:

```bash
az security alert update \
  --resource-group rg-ecomlab-apim \
  --location westeurope \
  --name <alertName> \
  --status inProgress

# Cuando esté investigada y cerrada:
az security alert update \
  --resource-group rg-ecomlab-apim \
  --location westeurope \
  --name <alertName> \
  --status resolve
```

No se ha probado ninguna alerta real. Las alertas de este runbook son Diseño hasta que se ejecute una prueba con autorización y se registre la salida.

## 4. Coste

### 4.1. API Management ya medido

El coste de la SKU Developer de API Management está medido en `apim.md` y en la validación de esa plantilla:

| Concepto | Precio | Equivalente |
|---|---:|---:|
| API Management Developer, 1 unidad | 0,0658 USD/h | 48,03 USD por 730 h |

Para una ventana de 7 días son 168 horas: `0,0658 × 168 = 11,05 USD`, antes de tráfico de salida e impuestos.

### 4.2. Plan de Defender for APIs

La Azure Retail Prices API se consultó el **2026-12-14** para `productName eq 'Defender for APIs'` y `armRegionName eq 'Global'`. Son precios minoristas en USD, sin impuestos; no son una factura. La consulta reproducible es:

```bash
curl -sG 'https://prices.azure.com/api/retail/prices' \
  --data-urlencode "\$filter=productName eq 'Defender for APIs' and armRegionName eq 'Global'" \
  --data-urlencode '$top=200'
```

Los medidores de suscripción devueltos son:

| Plan | USD/hora | 730 h (mes) | 168 h (7 días) | Exceso por transacción |
|---|---:|---:|---:|---:|
| `P1` | 0,274 | 200,02 | 46,03 | 0,0002 USD |
| `P2` | 0,9589 | 700,00 | 161,10 | 0,00014 USD |
| `P3` | 6,8493 | 5.000,00 | 1.150,68 | 0,0001 USD |
| `P4` | 9,589 | 7.000,00 | 1.610,95 | 0,00007 USD |
| `P5` | 68,4932 | 50.000,04 | 11.506,86 | 0,00005 USD |

La entitlement verificada en la documentación es la del plan `P1`: 1 millón de llamadas al mes. Los límites de `P2` a `P5` no se han confirmado aquí y no se inventan; hay que leerlos en la página de precios antes de elegir. El precio de exceso se aplica a las transacciones que superan la entitlement del plan elegido.

Fórmula de estimación:

```text
coste_ventana = 0,0658 * horas_APIM
              + precio_hora_plan * horas_plan_activo
              + max(0, llamadas_mes - entitlement_plan) * precio_exceso
```

Ejemplo con la ventana de 7 días y el plan `P1`, sin exceso:

```text
0,0658 * 168 + 0,274 * 168 = 57,09 USD
```

El plan se factura a nivel de suscripción y se aplica a todas las APIs incorporadas de esa suscripción. Si la suscripción ya protege APIs de producción, activar el plan para este laboratorio cambia la cobertura y la factura de esas APIs también. La calculadora de costes puede desactivar el plan para su estimación si no ve llamadas en 30 días, pero eso no lo desactiva en la suscripción. El plan sigue activo hasta que se apaga o se cambia.

**Aviso de presupuesto:** el plan `P1` son unos 200 USD al mes aunque el laboratorio tenga poco tráfico. No lo dejes activo «por si acaso» después de la prueba. Si el propietario no autoriza ese gasto, la prueba queda en Diseño y la colección de la plantilla no se considera protección real.

## 5. Despliegue, prueba y limpieza

Nada de esta sección se ha ejecutado. Sustituye `<...>` por valores reales, no subas parámetros con identificadores o correo reales y mantén el grupo de recursos temporal con etiquetas `lab`, `owner` y `expires`.

### 5.1. Antes de activar el plan

1. Despliega API Management siguiendo [`apim.md`](apim.md) §4, con el backend público y el token de Entra ID preparados.
2. Anota el estado inicial del plan y el de la colección. No cambies un plan que ya estaba activo sin autorización:

```bash
export RG=rg-ecomlab-apim
export APIM_NAME=<apimName>
export API_ID=api-ecomlab-dev-weu-ecom

az security pricing show --name Api --output json
az security api-collection apim list \
  --resource-group "$RG" \
  --service-name "$APIM_NAME" \
  --output table
```

3. Confirma la fecha de destrucción y que existe una alerta de presupuesto. La colección puede aparecer sin plan; eso no significa que esté protegida.

### 5.2. Activar el plan y verificar la colección

El plan se puede activar en el portal: **Microsoft Defender for Cloud > Environment settings > suscripción > plan APIs > On > elegir P1 > Save**. La CLI documentada para el plan es:

```bash
az security pricing create \
  --name Api \
  --tier Standard \
  --subplan P1

az security pricing show --name Api --output json
```

En la salida de `show` deben aparecer el tier `Standard` y el subplan `P1`; revisa los nombres exactos de los campos en la versión de CLI instalada. Si el plan ya estaba activo, este paso solo se usa para comprobar, no para cambiar el subplan.

La colección la crea el despliegue de `infra/apim.bicep`. Si el despliegue se hizo sin ella, o si se quiere incorporar la API a mano, la CLI de colecciones está en **preview** y no se ha ejecutado aquí:

```bash
az security api-collection apim show \
  --resource-group "$RG" \
  --service-name "$APIM_NAME" \
  --api-id "$API_ID" \
  --output json

# Solo si falta la colección; el despliegue normal ya la declara:
az security api-collection apim onboard \
  --resource-group "$RG" \
  --service-name "$APIM_NAME" \
  --api-id "$API_ID"
```

El `api-id` es el identificador de revisión de la API. Con los valores por defecto del repositorio, `API_ID=api-ecomlab-dev-weu-ecom`; si cambian `workload`, `environmentName` o `location`, cambia también el nombre. La comprobación alternativa es el portal: **API Management > Security > Defender for Cloud** o **Defender for Cloud > Workload protections > API security**. Una colección visible no demuestra que el plan esté activo: hay que comprobar las dos cosas.

### 5.3. Prueba de humo y alerta simulada

Primero repite las pruebas negativas y positivas de `apim.md`: sin token `401`, con token inválido `401`, con token válido `200`/`200`/`201`. Después, si hay autorización y presupuesto, se puede simular una alerta con un *User-Agent* sospechoso. Es una cabecera, no un exploit, y la documentación de validación de Defender for APIs usa `javascript:` como valor:

```bash
export APIM_URL="https://${APIM_NAME}.azure-api.net"

curl -sS -o /dev/null -w '%{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN}" \
  -H 'User-Agent: javascript:' \
  "${APIM_URL}/api/products"
```

Con un token válido se espera `200`; sin token o con la política JWT fallando se espera `401`, y el límite de 120 llamadas por minuto puede devolver `429`. La alerta puede tardar en aparecer y no está garantizada en un laboratorio sin histórico. Si no aparece, el resultado se registra como «sin alerta observada», no como PASS.

Criterios de aceptación:

- El plan muestra `Standard` y el subplan elegido; el estado inicial quedó registrado.
- La colección existe con el `api-id` correcto, o el portal muestra la API como incorporada.
- Las pruebas de `apim.md` siguen dando `401`, `401`, `200`, `200` y `201`.
- La consulta de alertas responde sin error. Si se simula, se registra fecha, endpoint, *User-Agent*, salida HTTP y si la alerta apareció o no.
- La limpieza desactiva el plan solo si lo activó este runbook y elimina la colección con el grupo de recursos.

### 5.4. Limpieza y vuelta atrás

El plan es de suscripción y no se borra con el grupo de recursos. Si este runbook lo activó, se desactiva al cerrar la ventana:

```bash
# Desactivar solo si el plan no estaba activo antes de esta prueba.
az security pricing create --name Api --tier Free
az security pricing show --name Api --output json
```

La alternativa de portal es **Defender for Cloud > Environment settings > suscripción > plan APIs > Off > Save**. Confirma que el plan queda en `Free` o desactivado antes de dar la prueba por cerrada.

Después elimina la capa de API Management como en [`apim.md`](apim.md) §5:

```bash
az security api-collection apim offboard \
  --resource-group "$RG" \
  --service-name "$APIM_NAME" \
  --api-id "$API_ID" || true

az group delete --name "$RG" --yes

# APIM queda en borrado lógico 48 h; purga si hace falta liberar el nombre:
az apim deletedservice list --output table
az apim deletedservice purge \
  --service-name "$APIM_NAME" --location westeurope
```

`az security api-collection apim offboard` es preview y no se ha ejecutado; si se borra el grupo de recursos, la colección desaparece con el recurso. La purga de APIM es irreversible. Comprueba que el grupo ya no existe y limpia variables y archivos temporales:

```bash
az group exists --name "$RG"
rm -f /tmp/apim.parameters.json
unset RG APIM_NAME API_ID APIM_URL TOKEN CLIENT_SECRET CLIENT_ID TENANT_ID AUDIENCE
```

No hay datos persistentes en esta capa. La vuelta atrás es el borrado del grupo y la desactivación del plan si se activó.

## 6. Validación estática ejecutada el 2026-12-14

Sin desplegar en Azure y sin consultar suscripción, plan ni alertas. Comandos ejecutados en la raíz del repositorio:

```bash
bicep build infra/apim.bicep --outfile /tmp/apim-p29.json
bicep lint infra/apim.bicep
python3 scripts/check-infra-names.py infra/apim.bicep
grep -n "Microsoft.Security/apiCollections" infra/apim.bicep
```

| Comprobación | Resultado observado |
|---|---|
| `bicep build` | Correcto, código de salida 0, sin errores; ARM generado en `/tmp/apim-p29.json`. |
| `bicep lint` | Correcto, código de salida 0, sin avisos. |
| `scripts/check-infra-names.py infra/apim.bicep` | Correcto: «infra/apim.bicep: todos los nombres salen de `resourceName` o de una excepción de la plataforma.» |
| `grep` de `Microsoft.Security/apiCollections` | Presente en `infra/apim.bicep`; el recurso `defenderApiCollection` se declara en la línea 235 con `apiVersion` `2023-11-15`. |
| ARM compilado | Contiene una referencia a `apiCollections`; no se desplegó ni se validó contra Azure. |

No se ejecutó PSRule, Trivy, `az deployment group validate`, `what-if`, `create`, `az security pricing`, `az security api-collection` ni ninguna llamada a Azure. La sintaxis de los comandos de plan y de alertas se contrastó con Microsoft Learn, pero no se probó contra una suscripción. El estado real de este runbook es **Runbook preparado**; el plan y las alertas son **Diseño** hasta que se ejecute una ventana autorizada.

## 7. Riesgos y límites conocidos

- **Sin prueba en Azure.** La colección solo está validada estáticamente. No se ha comprobado que el plan la trate como API incorporada, que el `api-id` sea aceptado por el proveedor en una suscripción real ni que las alertas lleguen.
- **El plan es de suscripción.** Cambia la cobertura y la factura de todas las APIs incorporadas de la suscripción, no solo de este laboratorio. El plan `P1` por defecto puede costar unos 200 USD/mes aunque el tráfico sea mínimo.
- **Precio de referencia, no factura.** Los importes salen de la Retail Prices API del 2026-12-14, en USD y sin impuestos. No incluyen descuentos, reservas, impuestos ni el tráfico de salida de APIM. La factura manda.
- **Entitlement incompleta.** Solo está verificada la entitlement de 1 millón de llamadas del plan `P1`. Los límites de `P2` a `P5` y el redondeo del exceso deben confirmarse antes de elegir un plan.
- **Latencia de insights.** Las vistas consultadas hablan de 30, 40 y 50 minutos para distintas partes del producto. Un laboratorio nuevo puede no tener línea base de 30 días y muchas detecciones tardarán o no se activarán.
- **Cobertura limitada.** Defender for APIs analiza APIs REST incorporadas; no cubre el gateway autohospedado ni APIs de *workspaces*. Tampoco sustituye a WAF, autenticación, autorización por objeto ni límites de tasa.
- **La colección no es el plan.** Declarar `Microsoft.Security/apiCollections` sin activar el plan no aporta detección. Al revés, activar el plan sin incorporar la API no protege la API. Hay que comprobar las dos capas.
- **CLI en preview.** El grupo `az security api-collection apim` está marcado como preview; su sintaxis y disponibilidad pueden cambiar. La plantilla Bicep es la vía reproducible para la colección.
- **Sin observabilidad configurada.** La plantilla no crea diagnostic settings ni envía logs de APIM a Log Analytics. La investigación de una alerta depende de las vistas de Defender, las métricas del gateway y los logs del backend.
- **Exposición pública y backend.** La capa APIM de este repositorio no integra VNet ni WAF y exige un backend público. Una alerta de tráfico anómalo no convierte esa exposición en una arquitectura privada.
- **Prueba potencialmente no concluyente.** El *User-Agent* `javascript:` es una prueba documentada y segura, pero puede devolver `401` si falta el token o `429` si se agota el límite, y la alerta puede no aparecer. No se presenta como validación realizada.
