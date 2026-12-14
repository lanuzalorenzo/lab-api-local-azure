# Runbook: Azure API Management como puerta de la API

> **Estado:** Runbook preparado (validación estática: Bicep, PSRule y Trivy; pendiente de despliegue). La plantilla [`infra/apim.bicep`](../../infra/apim.bicep) compila, pasa el linter, la comprobación de nombres, PSRule con tres exclusiones justificadas y Trivy config con 0 hallazgos `CRITICAL`/`HIGH`. **Sin ejecutar en Azure:** no se ha creado ningún recurso; los pasos de despliegue, prueba y limpieza de este documento quedan pendientes de presupuesto y autorización.
> **Ámbito:** [`infra/apim.bicep`](../../infra/apim.bicep), [`infra/apim.parameters.example.json`](../../infra/apim.parameters.example.json), [`infra/ps-rule.yaml`](../../infra/ps-rule.yaml) y [`scripts/check-infra-names.py`](../../scripts/check-infra-names.py).
> **Evidencia:** comandos y salidas resumidas de la validación local del 2026-12-14 en §6.
> **Relacionado con:** [ADR-0014](../adr/0014-apim-optin-sku-developer.md), [`infra/README.md`](../../infra/README.md), [Capas gratuitas y de pago](../plataforma-gratis-y-pago.md) y [Pruebas con Entra ID](../azure-ad-tests.md).

Una puerta de APIs no cambia la cerradura de la aplicación: decide quién llega hasta ella y con qué límites. Este runbook deja esa puerta delante de la API sin tocar la plantilla principal, mide lo que cuesta abrirla y fija cómo se comprueba y cómo se cierra. La plantilla de API Management es una capa **opt-in**: `infra/main.bicep` sigue desplegando por defecto solo la red, con coste cero, y no importa este archivo.

## 1. Qué se despliega

| Pieza | Configuración en `infra/apim.bicep` |
|---|---|
| API Management | SKU `Developer`, capacidad 1, identidad gestionada del sistema (reservada para diagnósticos o acceso autenticado al backend, sin roles asignados en esta plantilla), acceso público (`publicNetworkAccess: Enabled`) y sin integración VNet (`virtualNetworkType: None`) |
| TLS y protocolos | TLS 1.0, TLS 1.1 y SSL 3.0 deshabilitados en cliente y backend; cifrados heredados deshabilitados; HTTP/2 activado; versión mínima de API `2021-08-01` |
| API | `EcommerceApi`, ruta `/api`, protocolo `https`, sin clave de suscripción (`subscriptionRequired: false`) y backend `https://<apiBackendHost>/api` |
| Operaciones | `GET /products`, `GET /orders` y `POST /orders` |
| Política | `rate-limit-by-key` de 120 llamadas por minuto y clave IP **antes** de `validate-jwt` contra el documento OpenID Connect de Entra ID (`aud` = `apiAudience`), para limitar también el tráfico sin token; `<base />` en las cuatro secciones |
| Defender for APIs | Recurso `Microsoft.Security/apiCollections` que inscribe la API en Defender for APIs; el plan se activa a nivel de suscripción, fuera de esta plantilla y con coste aparte |

La puerta **no** incluye WAF, Front Door, dominio propio, CORS, cuotas de suscripción, portal de desarrolladores ni integración VNet. La validación JWT de APIM es una capa más: la API del repositorio también valida el token con `LL.Security`, así que el mismo emisor y la misma audiencia deben servir para ambas.

El backend debe ser un host HTTPS **públicamente alcanzable**. El App Service de `infra/main.bicep` tiene acceso público deshabilitado y solo se llega a él por Private Endpoint; esta plantilla, sin integración VNet, no puede alcanzarlo. Para una prueba con el backend público de Container Apps o con un App Service expuesto, usa ese hostname en `apiBackendHost`.

## 2. Requisitos previos

1. Suscripción de Azure con permisos para crear el grupo de recursos y el servicio de API Management (Contributor o superior sobre el grupo). `az login` activo.
2. Autorización explícita de gasto y fecha de destrucción. Crea el grupo de recursos con etiquetas `lab`, `owner` y `expires`, y configura una alerta de presupuesto antes de desplegar.
3. Un registro de aplicación en Entra ID con audiencia `api://<client-id>` y un cliente de laboratorio con el que obtener un token (ver [`docs/azure-ad-tests.md`](../azure-ad-tests.md) §2). El token debe ser válido para el backend si este mantiene activada la validación JWT.
4. Un backend HTTPS público que responda en `/api/products` y `/api/orders` y acepte la misma audiencia y emisor. No uses la capa de servicios privada de `main.bicep` sin exponerla antes por un endpoint público.
5. Si quieres que la inscripción de Defender for APIs tenga efecto, activa el plan de Defender for APIs en la suscripción antes de desplegar. El plan tiene coste propio, no está medido en este runbook y no se crea con la plantilla. Si no se va a activar, retira el recurso `defenderApiCollection` de la plantilla o confirma que tu suscripción acepta la colección sin plan.
6. Herramientas locales: `az`, `bicep` 0.48.1, `curl` y, para el humo con token, `jq`. Para la validación estática reproducible: Bicep 0.48.1, PowerShell 7 con `PSRule` 2.9.0, `PSRule.Rules.Azure` 1.47.0 y Trivy 0.77.0.

## 3. Coste medido

Los precios se consultaron en la Azure Retail Prices API el **2026-12-14** para la región `westeurope`, en USD y sin impuestos. Son precios minoristas de referencia, no una factura.

| SKU | Precio por hora | Equivalente a 730 h/mes | Uso en este runbook |
|---|---:|---:|---|
| **Developer (1 unidad)** | 0,0658 USD | **48,03 USD/mes**; unos 11,05 USD por 7 días | La plantilla validada. Es la opción más barata que admite las propiedades personalizadas de TLS/cifrados y la política de laboratorio; no tiene SLA. |
| Basic v2 | 0,20548 USD | 150,00 USD/mes | Alternativa con SLA, fuera del alcance de esta prueba. |
| Standard v2 | 0,95890 USD | 700,00 USD/mes | Alternativa de producción, fuera del alcance. |
| Consumption | 0 USD por 10 000 llamadas hasta 1 M/mes; 0,035 USD por 10 000 después | Variable según tráfico | No admite las propiedades personalizadas de TLS/cifrados que fija la plantilla ni integración VNet; no es la SKU validada. |

La facturación de API Management empieza al crearse el servicio y se detiene cuando termina de eliminarse; el grupo temporal debe borrarse el día anotado, no dejarse «por si acaso». El plan de Defender for APIs, si se activa, es un coste adicional de suscripción que hay que presupuestar aparte. El tráfico de salida hacia el backend también puede facturarse según la suscripción.

## 4. Despliegue y prueba

Sustituye `<...>` por valores reales y no subas el archivo de parámetros con identificadores o correo reales al repositorio. Copia el ejemplo fuera del repo:

```bash
az login
az group create \
  --name rg-ecomlab-apim --location westeurope \
  --tags lab=ecomlab owner=<owner> expires=<aaaa-mm-dd>

cp infra/apim.parameters.example.json /tmp/apim.parameters.json
# Edita /tmp/apim.parameters.json:
#   tenantId, apiAudience, apiBackendHost, publisherEmail
```

Parámetros que importan:

| Parámetro | Valor esperado |
|---|---|
| `workload`, `environmentName`, `location` | Los mismos que use el resto de `infra/`; por defecto `ecomlab`, `dev`, `westeurope`. |
| `tenantId` | ID del tenant de Entra ID que emite el token. |
| `apiAudience` | URI de audiencia del token, por ejemplo `api://<client-id>`. |
| `apiBackendHost` | Hostname público sin esquema ni ruta, por ejemplo `<app>.azurewebsites.net` o el FQDN de Container Apps. |
| `publisherEmail`, `publisherName` | Correo y nombre del editor que exige API Management. El correo no es un secreto, pero es un dato personal: no se commitea. |

Valida primero el despliegue sin crear nada y revisa el plan:

```bash
az deployment group validate \
  --resource-group rg-ecomlab-apim \
  --template-file infra/apim.bicep \
  --parameters /tmp/apim.parameters.json

az deployment group what-if \
  --resource-group rg-ecomlab-apim \
  --template-file infra/apim.bicep \
  --parameters /tmp/apim.parameters.json
```

Después despliega. El aprovisionamiento de API Management tarda bastante más que la red o un App Service; no lo interrumpas ni repitas el comando mientras esté en curso:

```bash
az deployment group create \
  --name apim-ecomlab \
  --resource-group rg-ecomlab-apim \
  --template-file infra/apim.bicep \
  --parameters /tmp/apim.parameters.json

az deployment group show \
  --name apim-ecomlab \
  --resource-group rg-ecomlab-apim \
  --query properties.outputs --output json
```

Las salidas son `apimName`, `apimGatewayUrl` y `apiBasePath`. Confirma el estado antes de probar:

```bash
az apim show \
  --name <apimName> --resource-group rg-ecomlab-apim \
  --query '{state:provisioningState, sku:sku.name, gateway:gatewayUrl}' \
  --output json
```

Cuando el estado sea `Succeeded`, define la URL y ejecuta las pruebas negativas y positivas:

```bash
export APIM_URL="https://<apimName>.azure-api.net"

# Sin token e inválido: deben devolver 401
curl -sS -o /dev/null -w 'sin token: %{http_code}\n' "${APIM_URL}/api/products"
curl -sS -o /dev/null -w 'token invalido: %{http_code}\n' \
  -H "Authorization: Bearer invalid-token" "${APIM_URL}/api/products"

# Obtén TOKEN con el flujo de docs/azure-ad-tests.md §2:
#   export TENANT_ID=... CLIENT_ID=... CLIENT_SECRET=... AUDIENCE=...
#   TOKEN=$(curl -s -X POST \
#     "https://login.microsoftonline.com/${TENANT_ID}/oauth2/v2.0/token" \
#     -H "Content-Type: application/x-www-form-urlencoded" \
#     -d "client_id=${CLIENT_ID}" -d "scope=${AUDIENCE}/.default" \
#     -d "client_secret=${CLIENT_SECRET}" -d "grant_type=client_credentials" \
#     | jq -r '.access_token')

# Con token válido: 200, 200 y 201
curl -sS -o /dev/null -w 'products: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN}" "${APIM_URL}/api/products"
curl -sS -o /dev/null -w 'orders: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN}" "${APIM_URL}/api/orders"
curl -sS -o /dev/null -w 'crear pedido: %{http_code}\n' \
  -H "Authorization: Bearer ${TOKEN}" -H "Content-Type: application/json" \
  -d '{"productIds":[1]}' "${APIM_URL}/api/orders"
```

Comprueba también el límite de 120 llamadas por minuto por IP; las 120 primeras sin token llegan a `validate-jwt` (`401`) y la llamada 121 se corta en el límite (`429`). Deja pasar un minuto antes de la prueba con token, porque ambas comparten el contador por IP:

```bash
for i in $(seq 1 121); do
  curl -sS -o /dev/null -w '%{http_code}\n' "${APIM_URL}/api/products"
done | sort | uniq -c

# Tras cambiar de minuto:
for i in $(seq 1 121); do
  curl -sS -o /dev/null -w '%{http_code}\n' \
    -H "Authorization: Bearer ${TOKEN}" "${APIM_URL}/api/products"
done | sort | uniq -c
```

El backend del repositorio aplica además su propio límite de 120 peticiones por minuto por IP. Si pruebas contra él, el `429` puede venir de APIM o del backend; para aislar la política usa un backend de prueba o compara marcas de tiempo y códigos en las métricas del gateway (`API Management > Métricas` o Analytics en el portal). La plantilla no configura `diagnosticSettings` ni reenvía logs de APIM a Log Analytics; el log del backend solo estará disponible si ese backend lo publica.

### Criterios de aceptación

- El despliegue termina en `Succeeded` y las salidas muestran el nombre y la URL del gateway.
- `GET /api/products` sin token y con token inválido devuelve `401`.
- Con token válido, `GET /api/products`, `GET /api/orders` y `POST /api/orders` devuelven `200`, `200` y `201` respectivamente.
- La llamada 121 dentro del mismo minuto devuelve `429`, también sin token: las 120 primeras sin token devuelven `401` y la 121 se corta en el límite antes de validar el JWT.
- Una conexión TLS 1.1 o inferior no completa el handshake (`openssl s_client -connect <apimName>.azure-api.net:443 -tls1_1 </dev/null` debe fallar) y una conexión TLS 1.2+ funciona.
- La limpieza de §5 elimina el grupo de recursos y, si se pidió, purga el servicio en borrado lógico.

## 5. Limpieza y vuelta atrás

No hay datos persistentes en esta capa: la vuelta atrás es eliminar el grupo de recursos temporal. El APIM queda en **borrado lógico durante 48 horas**; durante ese plazo su nombre no se puede reutilizar. Púrgalo si necesitas liberar el nombre o quieres que la eliminación sea definitiva:

```bash
az group delete --name rg-ecomlab-apim --yes

# Si el nombre debe quedar libre ya (borrado lógico de 48 h):
az apim deletedservice list --output table
az apim deletedservice purge \
  --service-name <apimName> --location westeurope
```

`az apim deletedservice purge` es irreversible. Si no lo ejecutas, Azure elimina el servicio permanentemente tras las 48 horas de retención.

Limpia los archivos y variables locales que contengan datos de la prueba:

```bash
rm -f /tmp/apim.parameters.json
unset TOKEN CLIENT_SECRET CLIENT_ID TENANT_ID AUDIENCE APIM_URL
```

## 6. Validación estática ejecutada el 2026-12-14

Sin desplegar en Azure y sin credenciales de suscripción. Comandos ejecutados en la raíz del repositorio con Bicep 0.48.1:

```bash
bicep build infra/apim.bicep --outfile /tmp/apim.json
bicep lint infra/apim.bicep
python3 scripts/check-infra-names.py infra
trivy config --ignorefile /dev/null --severity CRITICAL,HIGH --exit-code 1 /tmp/apim.json

pwsh -NoLogo -NoProfile -Command '
  Import-Module PSRule, PSRule.Rules.Azure
  $data = Export-AzRuleTemplateData -TemplateFile /tmp/apim.json `
    -ParameterFile infra/apim.parameters.example.json -PassThru
  $data | Assert-PSRule -Module PSRule.Rules.Azure `
    -Option infra/ps-rule.yaml -Outcome Fail
'
```

| Comprobación | Resultado observado |
|---|---|
| `bicep build` | Correcto, sin avisos ni errores; ARM generado en `/tmp/apim.json`. |
| `bicep lint` | Correcto, sin avisos. |
| `scripts/check-infra-names.py infra` | Correcto: `infra/apim.bicep, infra/main.bicep: todos los nombres salen de resourceName o de una excepción de la plataforma.` |
| Trivy config 0.77.0 | 0 misconfiguraciones `CRITICAL`/`HIGH` en el ARM compilado; el comando usa `--ignorefile /dev/null` y omite el `.trivyignore` del repositorio, cuyas supresiones son para `main.bicep`. |
| PSRule 2.9.0 + PSRule.Rules.Azure 1.47.0 | 24 reglas procesadas, 0 fallos, con las tres exclusiones de `infra/ps-rule.yaml`. |

Exclusiones de PSRule, justificadas en `infra/ps-rule.yaml`:

- `Azure.APIM.AvailabilityZone` y `Azure.APIM.MultiRegion`: la SKU Developer no ofrece zona de disponibilidad ni despliegue multirregión; ambas exigen Premium.
- `Azure.APIM.DefenderCloud`: falso positivo de PSRule 1.47.0. La regla compara el nombre del recurso hijo de API normalizado por PSRule (`<servicio>/<api>`) con el `name` de `Microsoft.Security/apiCollections`. La API de Defender for APIs define `apiId` como el identificador de revisión de la API (su nombre corto; el ejemplo oficial usa `echo-api`) y la plantilla declara la colección con `names.api`; el desajuste está en la comparación de PSRule. La regla se excluye hasta que se corrija el módulo o se valide en un despliegue real.

No se ejecutó `az deployment group validate`, `what-if`, `create` ni ninguna llamada a Azure. Los pasos de §4 y §5 quedan como procedimiento a ejecutar con presupuesto y autorización. El job de IaC de CI compila y escanea las cuatro plantillas Bicep; PSRule sobre `apim.bicep` sigue siendo una comprobación local documentada aquí.

## 7. Riesgos y límites conocidos

- **No está probado en Azure.** El aprovisionamiento, la política JWT, el límite de peticiones, TLS y la inscripción en Defender for APIs solo se han validado estáticamente. El tiempo de creación de APIM y los posibles errores de cuota o nombre global no se han medido.
- **Exposición pública.** La plantilla no integra VNet ni WAF. El backend debe ser público y la API queda accesible por Internet a través del gateway; no sustituye a una arquitectura privada.
- **Backend privado no alcanzable.** El App Service de `infra/main.bicep` está detrás de Private Endpoint; esta capa opt-in no lo alcanza sin integrar red.
- **Defender for APIs.** La colección no activa el plan; el coste y la cobertura de Defender for APIs dependen de la suscripción y no están incluidos en la estimación.
- **Nombre global.** El nombre de APIM deriva de `uniqueString(resourceGroup().id)` y acaba en `.azure-api.net`; dos grupos con la misma carga, entorno y región podrían colisionar. Si el despliegue falla por nombre ocupado, cambia `workload` o usa un nombre global explícito.
- **Rate limit y proxy.** La política cuenta por `context.Request.IpAddress`; si algún día se pone un proxy delante, la clave debe ajustarse.
- **CORS y scopes.** APIM no añade CORS ni comprueba scopes o roles; el backend sigue siendo responsable de la autorización por objeto y de CORS si hay frontend web.
- **SKU Developer.** Sin SLA y pensada para evaluación; no es una decisión de producción. Para producción habría que valorar Standard/Premium, VNet y presupuesto.
- **AGENTS y nombres.** El nombre `policy` de `Microsoft.ApiManagement/service/apis/policies` lo fija el proveedor; `scripts/check-infra-names.py` lo admite como excepción documentada en ADR-0011.
