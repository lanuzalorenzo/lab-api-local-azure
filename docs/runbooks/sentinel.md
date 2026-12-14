# Runbook: Microsoft Sentinel sobre Log Analytics para EcommerceApi

> **Estado:** Runbook preparado (validación estática: Bicep, linter, nombres y Trivy; pendiente de despliegue). La plantilla [`infra/sentinel.bicep`](../../infra/sentinel.bicep) crea el workspace de Log Analytics, compila, pasa el linter, la comprobación de nombres y Trivy config con 0 hallazgos `CRITICAL`/`HIGH`. La inscripción de Sentinel, la ingesta, las reglas KQL, las pruebas y la limpieza de este documento **no se han ejecutado en Azure**: el workspace no está desplegado, no hay datos ingeridos y no existe ninguna regla analítica creada.
> **Ámbito:** [`infra/sentinel.bicep`](../../infra/sentinel.bicep), [`infra/sentinel.parameters.example.json`](../../infra/sentinel.parameters.example.json), [`scripts/check-infra-names.py`](../../scripts/check-infra-names.py) y este runbook.
> **Evidencia:** comandos y salidas resumidas de la validación local del 2026-12-14 en §9.
> **Relacionado con:** [`infra/README.md`](../../infra/README.md), [Capas gratuitas y de pago](../plataforma-gratis-y-pago.md), [Threat model y AppSec](../threat-model-appsec.md), [Capacidades y evidencia](../capacidades.md), [ADR-0011](../adr/0011-nombres-de-recurso-caf.md), [ADR-0016](../adr/0016-sentinel-optin-y-tope-de-ingesta.md), [runbook de API Management](apim.md) y [runbook de AKS y ACR](aks-acr.md).

Sentinel es el cuaderno de guardia del laboratorio: recoge los registros, los consulta y avisa cuando algo se sale de lo normal. Este runbook prepara el workspace, la ingesta, las reglas KQL, el coste y la limpieza.

Microsoft Sentinel es el SIEM de Azure: recibe los registros en un workspace de Log Analytics, ejecuta consultas KQL de forma programada y crea alertas e incidentes cuando se cumple una regla. Este runbook prepara esa capa como una plantilla **opt-in separada**: `infra/main.bicep` no importa `infra/sentinel.bicep`, de modo que la capa gratuita y el despliegue por defecto conservan su coste cero. La plantilla solo crea el workspace; Sentinel, las fuentes de ingesta y las reglas se explican aquí como procedimiento pendiente de ejecutar.

## 1. Qué se despliega

| Pieza | En la plantilla (`infra/sentinel.bicep`) | En este runbook (no desplegado) |
|---|---|---|
| Log Analytics workspace | Sí. `Microsoft.OperationalInsights/workspaces@2023-09-01`, SKU `PerGB2018`, retención por defecto 30 días, tope diario de ingesta `dailyQuotaGb` por defecto 1 GB y acceso a los datos restringido a permisos del recurso (`enableLogAccessUsingOnlyResourcePermissions: true`) | — |
| Sentinel | No. La inscripción (`Microsoft.SecurityInsights/onboardingStates`) se hace tras crear el workspace | Inscripción desde el portal o CLI con el nombre `default` que fija el proveedor; coste de Sentinel desde ese momento |
| Fuentes de ingesta | No | Configuración de diagnostic settings para APIM, App Service, Container Apps, AKS o AzureActivity según §3 |
| Reglas analíticas KQL | No | Consultas, umbrales y creación de reglas programadas según §4 |
| Respuesta automática | No | Sin *playbooks* ni automatización; fuera de alcance |

El workspace usa la misma convención de nombres que el resto de `infra/`: la función `resourceName` y el objeto `names` producen `log-<carga>-<entorno>-<región>-<instancia>`, con la abreviatura CAF `log` y el sufijo de cuatro caracteres de `uniqueString(resourceGroup().id)`. La plantilla devuelve el ID, el nombre y el `customerId` del workspace, además del tope diario y la retención.

**Por qué Sentinel no está en la plantilla:** el nombre del recurso de inscripción (`onboardingStates`) lo fija Azure como `default`, no se puede derivar de `names` y `scripts/check-infra-names.py` rechaza un nombre literal. Añadirlo exigiría una excepción nueva en el comprobador y en un ADR. Hasta entonces, el workspace queda en Bicep y la inscripción se hace con el procedimiento de §6. Tampoco se incluyen reglas porque sus consultas y umbrales deben calibrarse contra datos reales y no se han probado.

## 2. Requisitos previos

1. Suscripción de Azure y `az login` activo. La plantilla se despliega en un grupo de recursos nuevo y temporal.
2. Permisos:
   - Para el workspace y el grupo: `Contributor` (o propietario) sobre el grupo de recursos, que incluye `Microsoft.OperationalInsights/workspaces/write`.
   - Para inscribir Sentinel: `Microsoft Sentinel Contributor` o un rol con `Microsoft.SecurityInsights/onboardingStates/write` sobre el workspace.
   - Para los diagnostic settings de §3: permiso para escribir diagnostic settings en cada recurso; el de `AzureActivity` es un diagnostic setting de **suscripción**, no del grupo, y requiere permiso en ese ámbito.
3. **Autorización explícita de gasto** del propietario de la suscripción, presupuesto con alerta configurado en la suscripción y fecha de destrucción anotada. Sentinel y la ingesta facturan por uso; el tope diario acota el volumen, no el precio unitario.
4. Grupo de recursos con etiquetas `lab`, `owner` y `expires=<aaaa-mm-dd>`. No se deja el grupo abierto «por si acaso».
5. Herramientas locales: `az` con las extensiones de Log Analytics y Sentinel cuando se usen sus comandos, `bicep` 0.48.1, `curl` y, si se automatiza, `jq`. Para las consultas en el portal, acceso a **Logs** del workspace con permisos de lectura.
6. Un destino de ingesta real para probar. Si se va a usar APIM, disponer de un APIM desplegado (ver [runbook de API Management](apim.md)); si se va a usar App Service, de la capa de servicios de `infra/main.bicep`; si no hay recursos, `AzureActivity` basta para validar la tubería de diagnostic setting de suscripción.

No se ejecutan comandos de este runbook en el repositorio. Sustituye todos los `<...>` por valores reales en una copia temporal fuera del repo y no guardes identificadores, correos ni secretos en archivos versionados.

## 3. Ingesta

Las fuentes se configuran con **diagnostic settings** de Azure Monitor que envían logs de plataforma al workspace. Los diagnostic settings de esta sección no están en `infra/sentinel.bicep`: se crean a mano después de desplegar el workspace y se borran en la limpieza. Las tablas y campos exactos dependen de la categoría y de la versión del proveedor; antes de crear una regla, confirma la tabla y el esquema en el workspace con `getschema` (ver §4).

### 3.1. Variables comunes

**Orden de ejecución:** este apartado supone que el workspace de §6 ya existe. Ejecuta primero el despliegue de §6 o crea el workspace y exporta su `id`; sin `WS_ID`, los diagnostic settings de §3.2–§3.6 fallan.

Los diagnostic settings de APIM, App Service y Container Apps usan `--export-to-resource-specific true` para escribir en las tablas de §4 (`ApiManagementGatewayLogs`, `AppServiceHTTPLogs`, `ContainerApp*_CL`) y no en la tabla genérica `AzureDiagnostics`. Comprueba el flag con `az monitor diagnostic-settings create --help` en tu versión de la CLI antes de ejecutarlo.

```bash
export RG_SENTINEL="rg-ecomlab-sentinel"
export RG_API="rg-ecomlab-apim"
export RG_APP="rg-ecomlab"

WS_ID=$(az monitor log-analytics workspace show \
  --name <workspaceName> --resource-group "$RG_SENTINEL" \
  --query id --output tsv)
```

### 3.2. APIM: `ApiManagementGatewayLogs`

Fuente principal para las reglas de la API. Envía la categoría `GatewayLogs` del APIM; la tabla esperada es `ApiManagementGatewayLogs`.

```bash
APIM_ID=$(az apim show \
  --name <apimName> --resource-group "$RG_API" \
  --query id --output tsv)

az monitor diagnostic-settings create \
  --name diag-apim-sentinel \
  --resource "$APIM_ID" \
  --workspace "$WS_ID" \
  --export-to-resource-specific true \
  --logs '[{"category":"GatewayLogs","enabled":true}]' \
  --metrics '[{"category":"AllMetrics","enabled":true}]'
```

Si el APIM ya tuviera un diagnostic setting hacia otro workspace, este es un segundo setting con otro nombre; no lo sobrescribe, pero **duplica la ingesta** y se factura dos veces. Para el laboratorio conviene elegir un solo workspace de destino.

### 3.3. App Service: `AppServiceHTTPLogs` y `AppServiceConsoleLogs`

La plantilla `infra/main.bicep` ya declara diagnostic settings del App Service hacia su propio workspace cuando `desplegarServiciosDePago` es `true`; esa capa no está desplegada hoy. Para enviar HTTP y consola al workspace de Sentinel, añade un diagnostic setting al App Service. La tabla esperada de HTTP es `AppServiceHTTPLogs`; las de consola y aplicación son `AppServiceConsoleLogs` y `AppServiceAppLogs`.

```bash
APP_ID=$(az webapp show \
  --name <appName> --resource-group "$RG_APP" \
  --query id --output tsv)

az monitor diagnostic-settings create \
  --name diag-app-sentinel \
  --resource "$APP_ID" \
  --workspace "$WS_ID" \
  --export-to-resource-specific true \
  --logs '[{"category":"AppServiceHTTPLogs","enabled":true},{"category":"AppServiceConsoleLogs","enabled":true},{"category":"AppServiceAppLogs","enabled":true}]'
```

### 3.4. Container Apps: `ContainerAppConsoleLogs_CL` y `ContainerAppSystemLogs_CL`

El diagnostic setting se aplica al entorno gestionado de Container Apps (`Microsoft.App/managedEnvironments`), no a cada aplicación. Las tablas esperadas de las categorías de consola y sistema llevan el sufijo `_CL`; confirma el nombre real en el workspace antes de usarlas en KQL.

```bash
CA_ENV_ID=$(az containerapp env show \
  --name <containerAppsEnvironment> --resource-group <rgContainerApps> \
  --query id --output tsv)

az monitor diagnostic-settings create \
  --name diag-ca-sentinel \
  --resource "$CA_ENV_ID" \
  --workspace "$WS_ID" \
  --export-to-resource-specific true \
  --logs '[{"category":"ContainerAppConsoleLogs","enabled":true},{"category":"ContainerAppSystemLogs","enabled":true}]'
```

### 3.5. AKS (opcional y fuera de la estimación)

El plano de control de AKS puede enviar categorías de auditoría como `kube-audit-admin` mediante un diagnostic setting del clúster; el clúster se describe en el [runbook de AKS y ACR](aks-acr.md). El nombre de tabla resultante y su esquema deben comprobarse antes de escribir reglas; el volumen de auditoría puede llenar el tope diario en poco tiempo, así que no forma parte de la línea base del laboratorio. Si se activa, hazlo con presupuesto y con el tope diario puesto:

```bash
AKS_ID=$(az aks show \
  --name <aksName> --resource-group <rgAks> \
  --query id --output tsv)

az monitor diagnostic-settings create \
  --name diag-aks-sentinel \
  --resource "$AKS_ID" \
  --workspace "$WS_ID" \
  --logs '[{"category":"kube-audit-admin","enabled":true}]'
```

### 3.6. AzureActivity: imprescindible para cambios de red y RBAC

`AzureActivity` no se alimenta con un diagnostic setting del grupo de recursos, sino de la **suscripción**. Envía al menos la categoría `Administrative`, que contiene las escrituras y borrados de NSG y asignaciones de RBAC. Es un cambio de ámbito de suscripción: afecta a toda la suscripción y puede aumentar la ingesta; actívalo solo durante la prueba y bórralo en la limpieza.

```bash
az monitor diagnostic-settings subscription create \
  --name diag-sub-sentinel \
  --location westeurope \
  --workspace "$WS_ID" \
  --logs '[{"category":"Administrative","enabled":true},{"category":"Security","enabled":true}]'
```

El comando actúa sobre la suscripción activa de `az account show`; comprueba con `az account show` que es la del laboratorio y no otra. La CLI de diagnostic settings de suscripción es un subgrupo distinto del de recursos, y su sintaxis puede variar entre versiones: si falla, revisa `az monitor diagnostic-settings subscription create --help` antes de adaptarlo.

### 3.7. Entra ID (opcional, no incluido en la capa gratuita)

Los fallos de inicio de sesión de Entra ID llegan a la tabla `SigninLogs` mediante un diagnostic setting de Entra ID hacia el workspace. Esa función requiere una licencia de Entra ID P1 o P2 y permisos de administrador del tenant; no está en la capa gratuita y no se configura en este runbook. La regla de §4.7 queda marcada como opcional y **por medir** su coste y disponibilidad.

### 3.8. Volumen estimado y control con `dailyQuotaGb`

No hay mediciones: las cifras siguientes son un escenario de diseño para dimensionar el tope, no una observación.

| Fuente | Tabla esperada | Orden de magnitud estimado | Observación |
|---|---|---|---|
| `AzureActivity` (`Administrative`, `Security`) | `AzureActivity` | KB a pocos MB al día | Depende de la actividad de la suscripción |
| APIM `GatewayLogs` | `ApiManagementGatewayLogs` | Unos 1–2 KB por petición; 10 000 peticiones/día ≈ 10–20 MB/día | La estimación por petición es orientativa; hay que medirla |
| App Service HTTP | `AppServiceHTTPLogs` | Unos 1 KB por petición | Varía con cabeceras, URL y agente |
| App Service consola y aplicación | `AppServiceConsoleLogs`, `AppServiceAppLogs` | Muy variable; puede dominar la ingesta | Depende del nivel de log de la aplicación |
| Container Apps | `ContainerAppConsoleLogs_CL`, `ContainerAppSystemLogs_CL` | Muy variable; puede crecer rápido | Aplicaciones muy habladoras llenan el tope |
| AKS (`kube-audit-admin`) | Por confirmar | Alto | Excluido de la línea base |

Con el ejemplo de 10 000 peticiones diarias de APIM, la línea base rondaría unas decenas de MB al día, muy por debajo de 1 GB/día. La consola detallada de una aplicación o la auditoría de AKS pueden cambiar ese orden. El parámetro `dailyQuotaGb` (por defecto `1`) se traduce en `workspaceCapping.dailyQuotaGb`: cuando el workspace alcanza el tope diario, **deja de ingerir** hasta el siguiente día UTC. Eso protege el coste, pero también significa que se pierden logs y que una regla puede quedarse ciega; si se alcanza el tope, hay que revisar la fuente y subir el presupuesto antes de subir el tope.

Para saber cuánto se está ingeriendo de verdad, consulta en el workspace:

```kusto
Usage
| where TimeGenerated > ago(1d)
| summarize Cantidad = sum(Quantity) by DataType, Unit
| order by Cantidad desc
```

El resultado indica la unidad (`Unit`) que devuelve la plataforma; no la conviertas a GB sin comprobarla. Revisa también el estado del tope en el portal del workspace (**Uso y costes estimados**).

## 4. Reglas KQL

Las reglas siguientes son **propuestas de laboratorio**, no reglas creadas ni consultas ejecutadas contra datos reales. Los umbrales son puntos de partida para calibrar; no hay medición de falsos positivos. Cada regla indica tabla esperada, severidad, frecuencia, periodo de consulta y umbral. Si la fuente no está configurada o la tabla no existe, la regla no devuelve resultados: no es un fallo de Sentinel, es falta de ingesta.

Antes de activar una regla, comprueba que la tabla y los campos existen en tu workspace:

```kusto
ApiManagementGatewayLogs | getschema
AppServiceHTTPLogs | getschema
AzureActivity | getschema
search "*" | summarize Registros = count() by $table
```

### 4.1. Picos de 401/403 en APIM

- **Tabla esperada:** `ApiManagementGatewayLogs` (categoría `GatewayLogs`).
- **Severidad:** Media. **Frecuencia:** 5 min. **Periodo:** 5 min. **Umbral:** 20 o más respuestas 401/403 por IP cliente.

```kusto
ApiManagementGatewayLogs
| where TimeGenerated > ago(5m)
| where tostring(ResponseCode) in ("401", "403")
| summarize Fallos = count(), API = make_set(ApiId, 5) by ClientIpAddress
| where Fallos >= 20
```

Detecta intentos repetidos de token ausente, inválido o caducado y fuerza bruta de credenciales contra la puerta. El mismo tráfico llega también al backend; si se usa App Service, se puede contrastar con `AppServiceHTTPLogs`. Ajusta el umbral si hay clientes legítimos que reintentan.

### 4.2. Respuestas 429 por límite de tasa en APIM

- **Tabla esperada:** `ApiManagementGatewayLogs`.
- **Severidad:** Baja. **Frecuencia:** 5 min. **Periodo:** 5 min. **Umbral:** 60 o más respuestas 429 por IP y API.

```kusto
ApiManagementGatewayLogs
| where TimeGenerated > ago(5m)
| where tostring(ResponseCode) == "429"
| summarize Limitadas = count(), Metodos = make_set(Method, 5) by ClientIpAddress, ApiId
| where Limitadas >= 60
```

Indica abuso, scraping o un cliente mal configurado que choca con el límite de 120 llamadas por minuto de la política de APIM. Un `429` también puede ser legítimo bajo carga; por eso la severidad empieza baja.

### 4.3. Errores 5xx en App Service

- **Tabla esperada:** `AppServiceHTTPLogs` (categoría `AppServiceHTTPLogs`).
- **Severidad:** Media. **Frecuencia:** 5 min. **Periodo:** 5 min. **Umbral:** 10 o más respuestas 5xx por ruta y código.

```kusto
AppServiceHTTPLogs
| where TimeGenerated > ago(5m)
| where toint(ScStatus) >= 500
| summarize Errores = count() by CsUriStem, ScStatus
| where Errores >= 10
```

Si el App Service no está desplegado y solo hay APIM, se puede sustituir la tabla por `ApiManagementGatewayLogs` y filtrar `BackendResponseCode` si esa columna está presente en el esquema; confírmalo con `getschema`. No se presenta como equivalente sin comprobarlo.

### 4.4. Cambios en reglas de NSG

- **Tabla esperada:** `AzureActivity` (categoría `Administrative` de la suscripción).
- **Severidad:** Alta. **Frecuencia:** 15 min. **Periodo:** 15 min. **Umbral:** cualquier operación exitosa.

```kusto
AzureActivity
| where TimeGenerated > ago(15m)
| where OperationNameValue in (
    "MICROSOFT.NETWORK/NETWORKSECURITYGROUPS/SECURITYRULES/WRITE",
    "MICROSOFT.NETWORK/NETWORKSECURITYGROUPS/SECURITYRULES/DELETE",
    "MICROSOFT.NETWORK/NETWORKSECURITYGROUPS/WRITE"
  )
| where ActivityStatusValue =~ "Success"
| project TimeGenerated, OperationNameValue, ActivityStatusValue, Caller,
          CallerIpAddress, ResourceGroup, _ResourceId, CorrelationId
```

Abrir un puerto o modificar una regla de NSG es un cambio de superficie de red. En el laboratorio se espera que cualquier cambio lo haga una persona conocida; fuera de una ventana de mantenimiento, es una alerta que merece revisión.

### 4.5. Cambios de RBAC o de definiciones de rol

- **Tabla esperada:** `AzureActivity` (categoría `Administrative`).
- **Severidad:** Alta. **Frecuencia:** 15 min. **Periodo:** 15 min. **Umbral:** cualquier operación exitosa.

```kusto
AzureActivity
| where TimeGenerated > ago(15m)
| where OperationNameValue in (
    "MICROSOFT.AUTHORIZATION/ROLEASSIGNMENTS/WRITE",
    "MICROSOFT.AUTHORIZATION/ROLEASSIGNMENTS/DELETE",
    "MICROSOFT.AUTHORIZATION/ROLEDEFINITIONS/WRITE"
  )
| where ActivityStatusValue =~ "Success"
| project TimeGenerated, OperationNameValue, ActivityStatusValue, Caller,
          CallerIpAddress, ResourceGroup, _ResourceId, CorrelationId
```

Una asignación de rol nueva puede ser una elevación de privilegios o un paso legítimo de despliegue. La regla no distingue intención: avisa para que una persona compare con el cambio autorizado.

### 4.6. Enumeración de rutas por exceso de 404 en la API

- **Tabla esperada:** `ApiManagementGatewayLogs`.
- **Severidad:** Media. **Frecuencia:** 10 min. **Periodo:** 10 min. **Umbral:** 30 o más 404 de una IP y al menos 10 URLs distintas.

```kusto
ApiManagementGatewayLogs
| where TimeGenerated > ago(10m)
| where tostring(ResponseCode) == "404"
| summarize NoEncontradas = count(), Rutas = dcount(Url) by ClientIpAddress
| where NoEncontradas >= 30 and Rutas >= 10
```

Busca sondeos de rutas inexistentes o intentos de descubrir identificadores ajenos; encaja con la superficie descrita en el [threat model](../threat-model-appsec.md) (API1 BOLA/IDOR y API9 inventario). Si el cliente legítimo navega por rutas inexistentes, el umbral habrá que subirlo.

### 4.7. Fallos de autenticación en Entra ID (opcional)

- **Tabla esperada:** `SigninLogs`. Requiere licencia de Entra ID P1/P2 y diagnostic setting de Entra ID hacia el workspace; no viene activada por la capa gratuita.
- **Severidad:** Media. **Frecuencia:** 15 min. **Periodo:** 15 min. **Umbral:** 10 o más fallos por IP y aplicación.

```kusto
SigninLogs
| where TimeGenerated > ago(15m)
| where ResultType != "0"
| summarize Fallos = count(), Usuarios = dcount(UserPrincipalName) by IPAddress, AppDisplayName
| where Fallos >= 10
```

Complementa a la regla de 401 de APIM, pero solo está disponible si se paga Entra ID P1/P2 y se configura la ingesta; queda fuera de la línea base gratuita.

### 4.8. Cómo convertirlas en reglas analíticas de Sentinel

Ninguna de estas reglas está creada. Para convertir una consulta en una regla programada, entra en el workspace inscrito en Sentinel y sigue estos pasos en el portal:

1. Abre **Microsoft Sentinel > Análisis > Crear > Regla de consulta programada**.
2. En **General**, pon un nombre y una descripción que digan qué se detecta y qué fuente espera; elige la severidad de la tabla.
3. En **Programación de reglas**, pega la consulta KQL en **Consulta de regla** y fija **Ejecutar cada** y **Periodo de búsqueda** según la tabla (por ejemplo, 5 minutos y 5 minutos). Deja la alerta basada en el número de resultados: la consulta ya agrega y filtra por umbral, así que basta con «mayor que 0».
4. En **Asignación de entidades**, mapea `ClientIpAddress`/`IPAddress` a **IP**, `Caller` a **Cuenta** y `_ResourceId` a **Recurso de Azure** cuando la consulta los devuelva. Esto permite que el incidente relacione entidades.
5. En **Configuración de incidentes**, activa la creación de incidentes y revisa la agrupación por entidad. No actives respuesta automática ni *playbook*: no hay ninguno en este laboratorio.
6. Revisa y crea la regla. Si quieres probar antes sin esperar a la programación, ejecuta la consulta en **Logs** y comprueba que devuelve filas; después crea la regla desactivada o con un umbral alto, verifica un incidente de prueba y ajústala.

La CLI equivalente está en la extensión `az sentinel` (recurso `Microsoft.SecurityInsights/alertRules`), pero no se ha ejecutado aquí y su sintaxis exacta depende de la versión instalada; consulta `az sentinel alert-rule create --help` antes de usarla. La plantilla `infra/sentinel.bicep` no declara reglas: si más adelante se quieren versionar, habría que añadirlas como recursos con nombre derivado de `names` y validarlas con los mismos comandos estáticos.

## 5. Coste

Los precios se consultaron en la Azure Retail Prices API pública el **2026-12-14**, con `currencyCode=USD`, para la región `westeurope` y sin impuestos. Son precios minoristas de referencia, no una factura. La consulta reproducible es:

```bash
curl -sS -G 'https://prices.azure.com/api/retail/prices' \
  --data-urlencode "\$filter=serviceName eq 'Log Analytics' and armRegionName eq 'westeurope'" \
  --data-urlencode 'currencyCode=USD'

curl -sS -G 'https://prices.azure.com/api/retail/prices' \
  --data-urlencode "\$filter=contains(productName,'Sentinel') and armRegionName eq 'westeurope'" \
  --data-urlencode 'currencyCode=USD'
```

| Servicio o medidor | Precio observado | Unidad | Uso en este runbook |
|---|---:|---|---|
| Log Analytics, `Analytics Logs`, `Analytics Logs Data Ingestion` | **2,99 USD** | 1 GB | Ingesta de los datos de análisis que recoge el workspace |
| Log Analytics, `Analytics Logs`, `Analytics Logs Data Retention` | **0,13 USD** | 1 GB/mes | Retención adicional por encima de la incluida; la plantilla fija 30 días como línea base |
| Sentinel, `Pay-as-you-go`, `Pay-as-you-go Analysis` | **5,59 USD** | 1 GB | Análisis de Sentinel en modalidad de pago por uso |
| Sentinel, `Data processing`, `Data processing Data Processed` | **0,13 USD** | 1 GB | Medidor distinto; su aplicabilidad a una ingesta estándar está por medir, se deja fuera de la fórmula |
| Sentinel, `Basic Logs` | **1,15 USD** | 1 GB | No se usa en este runbook |

La API devuelve además un tramo de `Analytics Logs Data Ingestion` a **0 USD** con `tierMinimumUnits` 0 y el tramo de 2,99 USD desde `tierMinimumUnits` 5 GB. No se asume ese tramo gratuito en la estimación conservadora: su aplicabilidad a esta suscripción está por medir. No se incluyen los niveles de compromiso, los descuentos ni otros medidores.

**Fórmula conservadora** para datos ingeridos en modalidad de pago por uso, sin tramo gratuito ni compromiso:

```text
coste_ingesta_y_analisis(USD) = GB_ingeridos * (2,99 + 5,59) = GB_ingeridos * 8,58
retencion_extra(USD/mes)      = GB_retenidos_por_encima_de_lo_incluido * 0,13
```

El medidor `Data processing` (0,13 USD/GB) no se suma: es otro concepto, su aplicabilidad a esta ingesta está por medir y mezclarlo duplicaría el cálculo. Si se contrata o se usa una función que lo active, hay que consultarlo aparte y medirlo.

**Escenario de 7 días con 1 GB/día (no es una medición):** 7 GB ingeridos.

- Ingesta de Log Analytics: `7 * 2,99 = 20,93 USD`.
- Análisis de Sentinel: `7 * 5,59 = 39,13 USD`.
- Total de ingesta y análisis: `7 * 8,58 = 60,06 USD`.
- Retención: si los 7 GB quedan por encima de la retención incluida, el medidor de 0,13 USD/GB/mes daría `7 * 0,13 = 0,91 USD/mes`; si están dentro de la retención incluida, no se suma. Está por medir en la suscripción.

El tope de 1 GB/día **no es un presupuesto mensual**: en un mes de 30 días, si se alcanza todos los días, el escenario sería de 30 GB y unos `30 * 8,58 = 257,40 USD` de ingesta y análisis, más la retención que corresponda. Por eso el presupuesto con alerta y la fecha de destrucción son requisitos previos y no una recomendación. El consumo real depende de las fuentes de §3 y hay que medirlo con la tabla `Usage`.

## 6. Despliegue

No se ha ejecutado ningún comando de esta sección. Sustituye `<owner>`, `<aaaa-mm-dd>` y los nombres de recursos por valores reales; trabaja con una copia temporal de los parámetros fuera del repositorio.

```bash
az login

az group create \
  --name rg-ecomlab-sentinel --location westeurope \
  --tags lab=ecomlab owner=<owner> expires=<aaaa-mm-dd>

cp infra/sentinel.parameters.example.json /tmp/sentinel.parameters.json
# Edita /tmp/sentinel.parameters.json si cambias workload, entorno, región,
# retención o tope diario. No subas valores reales al repositorio.
```

Parámetros que importan:

| Parámetro | Valor por defecto | Notas |
|---|---|---|
| `workload`, `environmentName`, `location` | `ecomlab`, `dev`, `westeurope` | Los mismos que el resto de `infra/`; la región debe estar en `regionCodes` |
| `logRetentionDays` | `30` | Entre 30 y 90 días; la retención adicional se factura según §5 |
| `dailyQuotaGb` | `1` | Entre 1 y 10 GB/día; cuando se alcanza, la ingesta se detiene hasta el siguiente día UTC |

Valida y revisa el plan antes de crear nada:

```bash
az deployment group validate \
  --resource-group rg-ecomlab-sentinel \
  --template-file infra/sentinel.bicep \
  --parameters /tmp/sentinel.parameters.json

az deployment group what-if \
  --resource-group rg-ecomlab-sentinel \
  --template-file infra/sentinel.bicep \
  --parameters /tmp/sentinel.parameters.json
```

Después despliega:

```bash
az deployment group create \
  --name sentinel-ecomlab \
  --resource-group rg-ecomlab-sentinel \
  --template-file infra/sentinel.bicep \
  --parameters /tmp/sentinel.parameters.json

az deployment group show \
  --name sentinel-ecomlab \
  --resource-group rg-ecomlab-sentinel \
  --query properties.outputs --output json
```

Las salidas son `logAnalyticsWorkspaceId`, `logAnalyticsWorkspaceName`, `logAnalyticsWorkspaceCustomerId`, `dailyQuotaGb` y `logRetentionDays`. Guarda el nombre y el `customerId` en variables de la sesión; no los commitees.

### 6.1. Inscribir Sentinel en el workspace

La plantilla no inscribe Sentinel. Hazlo después de comprobar que el workspace está creado y con autorización de gasto:

- **Portal:** entra en **Microsoft Sentinel > Crear > Agregar Microsoft Sentinel a un área de trabajo existente**, selecciona el workspace `log-<carga>-<entorno>-<región>-<instancia>` y confirma. El recurso de inscripción se llama `default`.
- **CLI (orientativa, no ejecutada):** con la extensión `sentinel` instalada, el comando equivalente es `az sentinel onboarding-state create --resource-group rg-ecomlab-sentinel --workspace-name <workspaceName> --name default`. Comprueba la sintaxis con `az sentinel onboarding-state create --help` antes de usarlo; la inscripción consume el recurso `Microsoft.SecurityInsights/onboardingStates/default`.

La inscripción no crea fuentes de ingesta ni reglas: son los pasos de §3 y §4. Tampoco crea *playbooks* ni activa Defender for Cloud.

## 7. Prueba

Sin despliegue no hay prueba en Azure. Cuando exista autorización y presupuesto, este es el orden mínimo para dar la capa por probada:

1. **Comprobar el workspace:**

   ```bash
   az monitor log-analytics workspace show \
     --name <workspaceName> --resource-group rg-ecomlab-sentinel \
     --query '{sku:sku.name, retention:retentionInDays, cap:workspaceCapping.dailyQuotaGb, state:provisioningState}' \
     --output json
   ```

   Debe mostrar `PerGB2018`, la retención indicada, el tope diario y estado `Succeeded`.

2. **Comprobar la inscripción de Sentinel:**

   ```bash
   az sentinel onboarding-state show \
     --resource-group rg-ecomlab-sentinel \
     --workspace-name <workspaceName> --name default \
     --output json
   ```

   Si el comando no está disponible en tu versión de la CLI, comprueba en el portal que **Microsoft Sentinel** aparece en el workspace. El comando no se ha ejecutado aquí.

3. **Ingerir una señal conocida:** configura un diagnostic setting de §3 (por ejemplo `AzureActivity` o `GatewayLogs` de APIM), genera tráfico de laboratorio con `curl` contra la API (`401` sin token, `404` en una ruta inexistente) o crea y borra una regla NSG inocua, y espera la latencia de ingesta (normalmente minutos, variable). No se ha medido esa latencia.

4. **Consultar los datos:** con el `customerId` de la salida y `az monitor log-analytics query` (o en **Logs** del portal):

   ```bash
   az monitor log-analytics query \
     --workspace <logAnalyticsWorkspaceCustomerId> \
     --analytics-query "AzureActivity | take 5"
   ```

   Y verifica la tabla y el esquema de la fuente que hayas activado con `getschema` (§4). Si no hay filas, revisa el diagnostic setting, la categoría y el tope diario antes de tocar la regla.

5. **Probar la consulta y la regla:** ejecuta cada consulta de §4 en **Logs** con datos reales; ajusta el umbral si no hay resultados esperados o si el volumen de prueba no lo alcanza. Crea una regla de prueba desactivada o con umbral alto, dispara la condición de forma controlada y comprueba que aparece un incidente en **Sentinel > Incidentes**. Una regla que nunca se ha disparado no está probada.

6. **Criterios de aceptación:**
   - El workspace tiene la SKU, la retención y el tope esperados y la inscripción de Sentinel aparece en el portal.
   - La fuente elegida llega a su tabla esperada y `Usage` refleja consumo.
   - Al menos una regla KQL se ejecuta en **Logs** con el esquema real y genera un incidente cuando se provoca la condición.
   - La limpieza de §8 elimina el grupo, los diagnostic settings de suscripción y los archivos temporales.

## 8. Limpieza

No hay datos persistentes que conservar en este laboratorio; la vuelta atrás es retirar los recursos y los diagnostic settings añadidos fuera de la plantilla.

```bash
# 1. Diagnostic settings creados a mano (solo si existen y su ID está exportado).
if [ -n "${APIM_ID:-}" ]; then
  az monitor diagnostic-settings delete --name diag-apim-sentinel --resource "$APIM_ID"
fi
if [ -n "${APP_ID:-}" ]; then
  az monitor diagnostic-settings delete --name diag-app-sentinel --resource "$APP_ID"
fi
if [ -n "${CA_ENV_ID:-}" ]; then
  az monitor diagnostic-settings delete --name diag-ca-sentinel --resource "$CA_ENV_ID"
fi
if [ -n "${AKS_ID:-}" ]; then
  az monitor diagnostic-settings delete --name diag-aks-sentinel --resource "$AKS_ID"
fi
az monitor diagnostic-settings subscription delete \
  --name diag-sub-sentinel 2>/dev/null || true

# 2. Grupo temporal con el workspace y la inscripción de Sentinel.
az group delete --name rg-ecomlab-sentinel --yes
```

Si solo quieres retirar Sentinel y conservar el workspace, desinscribe Sentinel desde el portal (configuración del workspace en Microsoft Sentinel) o con `az sentinel onboarding-state delete` si tu extensión lo soporta; comprueba antes el estado. Después borra el workspace o deja que la retención de 30 días purgue los datos. El borrado del workspace entra en un periodo de recuperación de 14 días; si necesitas el borrado definitivo, confirma en el portal que el workspace ya no aparece y no lo recuperes. No se inventa aquí un comando de purga inmediata que no se haya verificado.

El `diagnostic setting` de suscripción (`diag-sub-sentinel`) es el que más fácilmente se olvida: si no se borra, sigue enviando `AzureActivity` a un workspace que ya no existe o, si se reutiliza el nombre, a uno nuevo. Limpia también los archivos y variables locales:

```bash
rm -f /tmp/sentinel.parameters.json
unset RG_SENTINEL RG_API RG_APP WS_ID APIM_ID APP_ID CA_ENV_ID AKS_ID SUB_ID
```

Comprueba que no quedan avisos de coste inesperados en el presupuesto de la suscripción durante los días siguientes al borrado.

## 9. Validación estática ejecutada el 2026-12-14

Sin desplegar en Azure, sin credenciales de suscripción y sin ejecutar `az`. Comandos ejecutados en la raíz del repositorio con Bicep 0.48.1 y Trivy 0.77.0:

```bash
bicep build infra/sentinel.bicep --outfile /tmp/sentinel.json
bicep lint infra/sentinel.bicep
python3 scripts/check-infra-names.py infra/sentinel.bicep
trivy config --ignorefile /dev/null --severity CRITICAL,HIGH --exit-code 1 /tmp/sentinel.json
```

| Comprobación | Resultado observado |
|---|---|
| `bicep build` | Código de salida 0, sin errores ni avisos; ARM generado en `/tmp/sentinel.json`. |
| `bicep lint` | Código de salida 0, sin avisos. |
| `scripts/check-infra-names.py infra/sentinel.bicep` | Código de salida 0: `infra/sentinel.bicep: todos los nombres salen de resourceName o de una excepción de la plataforma.` |
| Trivy config 0.77.0 | Código de salida 0: 1 archivo detectado, 0 misconfiguraciones `CRITICAL`/`HIGH`; el comando usa `--ignorefile /dev/null` y omite el `.trivyignore` del repositorio. La salida de esta ejecución local etiquetó el ARM compilado como `cloudformation`; conviene que el job de CI confirme el tipo ARM con el escáner que use. |

En los estados del repositorio, esta capa es **Runbook preparado**: la plantilla está validada estáticamente, pero no hay nada **Validado** en Azure ni evidencia **Parcial** de ingesta o detección. La inscripción, las fuentes, las reglas y la limpieza quedan **Pendiente** de ejecución; el diseño de las reglas es **Diseño**, no una detección probada.

No se ejecutó `az deployment group validate`, `what-if`, `create`, la inscripción de Sentinel ni ninguna llamada a Azure. Las pruebas de §7 y la limpieza de §8 quedan pendientes de presupuesto y autorización.

## 10. Riesgos y límites conocidos

- **Sin desplegar ni probar.** El workspace, la inscripción de Sentinel, los diagnostic settings, las consultas KQL, los umbrales y los incidentes solo están diseñados y validados estáticamente. No hay evidencia de despliegue ni de detección real.
- **Coste de ingesta.** Sentinel no es una capa gratuita: cada GB ingerido y analizado cuesta, según §5, 2,99 USD de Log Analytics y 5,59 USD de Sentinel en pago por uso. El tope de 1 GB/día no limita el gasto mensual a 1 GB: puede llegar a unos 30 GB y unos 257 USD de ingesta y análisis en 30 días si se llena todos los días, sin contar retención adicional. El presupuesto con alerta es obligatorio.
- **Tope diario y pérdida de datos.** Al alcanzar `dailyQuotaGb`, el workspace deja de ingerir hasta el día siguiente UTC; las reglas pueden quedarse sin datos y los incidentes perderse. No hay alerta configurada sobre el tope.
- **Retención.** Los 30 días son una línea base de laboratorio; los datos más antiguos se purgan. El medidor de retención adicional es 0,13 USD/GB/mes según la API, pero si la suscripción incluye un tramo de retención y cuánto se facturaría en este workspace está por medir. La retención de 90 días que añade Sentinel no se ha verificado en un despliegue.
- **Reglas no probadas.** Las consultas y los umbrales son propuestas; los nombres de tabla y de campo dependen de las categorías de diagnóstico y de la versión del proveedor. Deben validarse con `getschema` y con tráfico real. Los falsos positivos y los falsos negativos no se han medido.
- **Inscripción fuera de la plantilla.** Sentinel se inscribe a mano; no hay Bicep para `onboardingStates` porque su nombre `default` no sale de `names`. Cualquier cambio futuro en la plantilla debe mantener la comprobación de nombres y la validación estática.
- **Ingesta duplicada.** Si un recurso ya envía logs a otro workspace (por ejemplo el de `infra/main.bicep`) y se añade este, la ingesta se duplica y se paga dos veces. Elige un solo destino o asume el doble coste.
- **`AzureActivity` es de suscripción.** Su diagnostic setting afecta a toda la suscripción y requiere permisos de ese ámbito; es fácil olvidarlo en la limpieza. Aumenta la ingesta con la actividad de toda la suscripción, no solo del laboratorio.
- **Entra ID y `SigninLogs`.** Requieren licencia P1/P2 y permisos de tenant; fuera de la capa gratuita y no incluidos en el coste estimado.
- **Medidor `Data processing`.** La API devuelve 0,13 USD/GB para `Data processing`; su aplicabilidad a la ingesta estándar de este runbook está por medir, así que no se suma a la fórmula. Si se usa una función que lo active, hay que medirlo y presupuestarlo aparte.
- **Trivy local.** La ejecución de Trivy sobre `/tmp/sentinel.json` terminó con 0 hallazgos, pero etiquetó el archivo como `cloudformation`; es una limitación de la comprobación local que hay que tener en cuenta hasta que el CI escanee la plantilla con el tipo ARM correcto.
- **Sin respuesta automática.** No hay *playbooks*, notificaciones ni aislamiento automático. Las reglas solo proponen alertas e incidentes para revisión humana.
