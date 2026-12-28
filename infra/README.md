# Infraestructura de referencia — EcommerceApi

Levantar la infraestructura a mano en un portal es como amueblar una casa sin plano: sale, pero nadie sabe reproducirla igual mañana. Este directorio contiene el plano en Bicep (el lenguaje con el que Azure describe su infraestructura como texto) para desplegar la API: red, identidad, secretos y registros. **La capa sin coste de `main.bicep` (VNet, NSG y subredes) se desplegó el 2026-11-26 y se retiró el 2026-11-28**; la API se desplegó aparte en Container Apps por CLI en la capa gratuita y se retiró en la misma ventana. La capa de servicios no se ha desplegado y se valida con `bicep build`, con Trivy config y con la comprobación de nombres en el pipeline. API Management tiene una plantilla opt-in separada, `infra/apim.bicep`, que no importa la principal y se documenta en [`docs/runbooks/apim.md`](../docs/runbooks/apim.md). No contiene secretos ni identificadores reales.

## Arquitectura

```mermaid
flowchart TB
    Internet[Internet] -.->|Bloqueado por NSG / sin acceso público| VNET
    subgraph VNET[VNet 10.20.0.0/16]
        APP[snet-app 10.20.1.0/24<br/>App Service VNet integration]
        PE[snet-pe 10.20.2.0/24<br/>Private Endpoints]
    end
    APP --> KV[Key Vault<br/>RBAC + Private Endpoint]
    APP --> LAW[Log Analytics]
    APP --> AI[Application Insights]
    PE --> KV
    PE --> APP
    GH[GitHub Actions] -.->|OIDC, runbook preparado| AZ[Azure]
```

## Recursos

| Recurso | Configuración de seguridad |
|---|---|
| VNet | Segmentación `snet-app` / `snet-pe` |
| NSG | Solo 443 desde la VNet; denegación por defecto |
| Key Vault | RBAC, purge protection, 90 días de retención, acceso público deshabilitado |
| App Service | HTTPS only, TLS 1.2, FTPS deshabilitado, HTTP/2, identidad gestionada |
| Private Endpoints | Key Vault (`vault`) y App Service (`sites`) |
| Private DNS | `privatelink.vaultcore.azure.net`, `privatelink.azurewebsites.net` |
| Log Analytics | Diagnóstico de App Service y Key Vault |
| Application Insights | Telemetría de la API |
| RBAC | La identidad de la API recibe *Key Vault Secrets User* |

## Nombres de recurso

Ningún nombre se escribe a mano en la plantilla. La función `resourceName` recibe el
tipo, la carga, el entorno, la región y una instancia, y devuelve
`<tipo>-<carga>-<entorno>-<región>-<instancia>`, con las abreviaturas del Cloud
Adoption Framework: `vnet`, `snet`, `nsg`, `log`, `kv`, `plan`, `app`, `appi`, `diag`,
`pe`, `pec`, `pdnszg`, `vnetlink`, `apim`, `api` y `op`.

| Segmento | Origen | Valores |
|---|---|---|
| Tipo | Función `resourceName` | Abreviatura CAF del tipo de recurso |
| Carga | Parámetro `workload` | 3–7 caracteres, minúsculas y dígitos, sin separadores; por defecto `ecomlab` |
| Entorno | Parámetro `environmentName` | `dev`, `test` o `prod` |
| Región | Parámetro `location` traducido por `regionCodes` | `weu`, `neu`, `esc`, `eus` |
| Instancia | `uniqueString(resourceGroup().id)` o el papel del recurso | Cuatro caracteres, o `app`/`pe`/`kv` |

El tope de siete caracteres en `workload` y las regiones de tres letras mantienen el
nombre del Key Vault en su máximo de 24 con cualquier entorno. Las zonas DNS privadas, el
nombre `logs` de la configuración del App Service y el nombre `policy` de las políticas
de API Management los fija Azure y no pasan por la función. El tipo `cr` omite los
guiones porque Azure Container Registry solo admite caracteres alfanuméricos; el nombre
sigue saliendo de `resourceName`. Las plantillas opt-in `infra/apim.bicep`,
`infra/aks.bicep` e `infra/sentinel.bicep` aplican la misma función y el mismo objeto
`names`. El job de IaC
ejecuta `scripts/check-infra-names.py`, que rechaza cualquier nombre de recurso escrito a
mano. La decisión completa está en
[ADR-0011](../docs/adr/0011-nombres-de-recurso-caf.md).

## Validación local

```bash
bicep build infra/main.bicep --outfile /tmp/main.json
bicep lint infra/main.bicep
python3 scripts/check-infra-names.py infra
```

## Alcance del despliegue

El parámetro `desplegarServiciosDePago` (por defecto `false`) decide qué se crea:

| Valor | Recursos | Coste |
|---|---|---|
| `false` | VNet con sus dos subredes y NSG | 0: Azure no les asigna medidor |
| `true` | Key Vault, dos Private Endpoints, DNS privado, App Service P1v3, Log Analytics, Application Insights y lo que depende de ellos | el plan, los Private Endpoints y las zonas DNS facturan desde que se crean; el resto, por uso |

Salvo la VNet y el NSG, todas las filas de la tabla de Recursos pertenecen a la capa de
servicios y solo se crean con `true`. Con `false` la plantilla se puede desplegar para
validar la red sin crear recursos que facturen; las salidas de host de la API, nombre de Key Vault, área de Log Analytics e
identidad de la API devuelven cadena vacía. La decisión está en
[ADR-0012](../docs/adr/0012-despliegue-por-capas-de-coste.md).

## Despliegue de la capa de pago

```bash
az group create --name rg-ecomlab --location westeurope

az deployment group create \
  --resource-group rg-ecomlab \
  --template-file infra/main.bicep \
  --parameters infra/main.parameters.example.json
```

Antes de desplegar, sustituye los placeholders de `main.parameters.example.json` por valores reales. No subas ese archivo con identificadores reales. El ejemplo trae `desplegarServiciosDePago: false`: cámbialo a `true` solo con presupuesto y autorización.

## Capa opt-in de API Management

`infra/apim.bicep` despliega API Management Developer, una API con tres operaciones, la política JWT y de límite de peticiones, y la colección de Defender for APIs. Es una plantilla separada de `main.bicep` para que el despliegue por defecto siga teniendo coste cero; sus parámetros de ejemplo están en `infra/apim.parameters.example.json` y las exclusiones justificadas de PSRule en `infra/ps-rule.yaml`.

El coste medido de la SKU Developer el 2026-12-14 es 0,0658 USD/hora, unos 48,03 USD/mes (730 h) en `westeurope`; el plan de Defender for APIs y el tráfico de salida se facturan aparte. El procedimiento completo de requisitos, despliegue, pruebas y limpieza está en [`docs/runbooks/apim.md`](../docs/runbooks/apim.md); la incorporación y las alertas de Defender for APIs, en [`docs/runbooks/defender-for-apis.md`](../docs/runbooks/defender-for-apis.md). **No se ha desplegado en Azure**; hoy solo tiene validación estática local: `bicep build`, `bicep lint`, `check-infra-names.py`, PSRule y Trivy config. La plantilla exige un backend HTTPS público, porque no integra VNet y no alcanza el App Service privado de `main.bicep`.

Validación local de esta plantilla:

```bash
bicep build infra/apim.bicep --outfile /tmp/apim.json
bicep lint infra/apim.bicep
python3 scripts/check-infra-names.py infra
```

## Capa opt-in de AKS y ACR

`infra/aks.bicep` despliega un Azure Container Registry Basic y un clúster AKS con tier `Free`, identidad gestionada, RBAC, emisor OIDC, Workload Identity y un nodo de sistema `Standard_B2s`. Es otra plantilla separada de `main.bicep`: no integra la VNet de la capa gratuita, no instala Ingress ni Azure Policy y no activa Defender for Containers. Sus parámetros de ejemplo están en `infra/aks.parameters.example.json`.

El coste de referencia medido el 2026-12-14 en `westeurope` es 0,1666 USD/día para el ACR Basic y 0,048 USD/hora para el nodo `Standard_B2s`; el plano de control AKS en tier `Free` no se cobra. Una ventana de siete días con un nodo ronda los 9,25 USD antes de disco, salida, balanceador e impuestos; el runbook deja abierta la posible facturación del medidor `FreeTierInfrastructureCost Uptime SLA` de 0,05 USD/hora, que subiría la estimación a unos 17,65 USD. El clúster y el registro se documentan en [`docs/runbooks/aks-acr.md`](../docs/runbooks/aks-acr.md) y la capa de detección en [`docs/runbooks/defender-for-containers.md`](../docs/runbooks/defender-for-containers.md). **No se ha desplegado en Azure**; solo tiene validación estática local: `bicep build`, `bicep lint`, `check-infra-names.py` y Trivy config.

Validación local de esta plantilla:

```bash
bicep build infra/aks.bicep --outfile /tmp/aks.json
bicep lint infra/aks.bicep
python3 scripts/check-infra-names.py infra
```

## Capa opt-in de Sentinel

`infra/sentinel.bicep` crea el workspace de Log Analytics de laboratorio con SKU `PerGB2018`, retención de 30 días, tope diario de ingesta de 1 GB y permisos de datos por recurso. La inscripción de Microsoft Sentinel no está en la plantilla: su recurso tiene el nombre fijo `default` y hoy choca con `check-infra-names.py`; el runbook la documenta con portal o CLI. Sus parámetros de ejemplo están en `infra/sentinel.parameters.example.json`.

El coste de referencia medido el 2026-12-14 en `westeurope` es 2,99 USD/GB de ingesta de Log Analytics y 5,59 USD/GB de análisis de Sentinel, más 0,13 USD/GB/mes de retención adicional; la fórmula conservadora es 8,58 USD por GB ingerido y analizado, antes de impuestos. El tope de 1 GB/día acota el volumen diario, no el gasto mensual. El procedimiento completo, las fuentes de ingesta, las reglas KQL y la limpieza están en [`docs/runbooks/sentinel.md`](../docs/runbooks/sentinel.md). **No se ha desplegado en Azure**; solo tiene validación estática local: `bicep build`, `bicep lint`, `check-infra-names.py` y Trivy config.

Validación local de esta plantilla:

```bash
bicep build infra/sentinel.bicep --outfile /tmp/sentinel.json
bicep lint infra/sentinel.bicep
python3 scripts/check-infra-names.py infra
```

## Despliegue por OIDC desde GitHub Actions (runbook preparado)

`.github/workflows/deploy-oidc.yml` es un workflow manual, solo desde `main`, que
despliega la red de la capa sin coste con `desplegarServiciosDePago=false`:

1. Entra en Azure con `azure/login` fijada por SHA y una identidad federada de
   Entra ID; no guarda contraseñas ni secretos de cliente. Los identificadores
   salen de las variables del repositorio `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`,
   `AZURE_SUBSCRIPTION_ID`, `API_CLIENT_ID` y `API_AUDIENCE`.
2. Crea el grupo temporal `rg-ecomlab-oidc-<run-id>` con etiquetas `lab`,
   `owner` y `expires`.
3. Despliega `infra/main.bicep` con `desplegarServiciosDePago=false`, solo VNet,
   subredes y NSG.
4. Valida el estado `Succeeded`, las salidas de pago vacías, que no haya otros
   tipos de recurso y las reglas de red y subredes esperadas.
5. Borra el grupo temporal en `always()` tras un login correcto.

El procedimiento completo —credencial federada, rol mínimo, variables, ejecución,
validación posterior y limpieza— está en
[`docs/runbooks/despliegue-oidc.md`](../docs/runbooks/despliegue-oidc.md). **No se
ha ejecutado en Azure**: el workflow y el runbook solo tienen validación estática
local y quedan pendientes de la ventana Azure. El despacho del workflow se
comprueba además con `scripts/check-workflow-pins.py`.

## Limitaciones

- La plantilla usa una SKU `P1v3` (el tamaño del plan de App Service); el coste no se ha estimado.
- No incluye WAF, base de datos ni backup. API Management, AKS/ACR y Sentinel no están en `main.bicep`: viven en plantillas opt-in separadas (`infra/apim.bicep`, `infra/aks.bicep` e `infra/sentinel.bicep`), con runbook y coste medido, todavía sin desplegar.
- La integración VNet de App Service requiere que la subred esté delegada (reservada para ese servicio) y que el plan sea compatible (PremiumV3).
- El Private Endpoint de App Service y el acceso público deshabilitado deben probarse en un despliegue real.
