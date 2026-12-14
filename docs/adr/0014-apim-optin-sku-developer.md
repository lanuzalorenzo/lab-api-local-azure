# ADR-0014 — API Management opt-in: plantilla separada y SKU Developer

> **Estado:** Aceptada · 2026-12-14
> **Ámbito:** `infra/apim.bicep`, `infra/apim.parameters.example.json`, `infra/ps-rule.yaml`, `docs/runbooks/apim.md`, `scripts/check-infra-names.py` y `docs/adr/0011-nombres-de-recurso-caf.md`.
> **Evidencia:** validación estática local del 2026-12-14 (Bicep, linter, comprobación de nombres, PSRule y Trivy config); sin despliegue en Azure.
> **Relacionada con:** [ADR-0011](0011-nombres-de-recurso-caf.md), [ADR-0012](0012-despliegue-por-capas-de-coste.md).

## 1. Contexto

La API del repositorio todavía no tiene una puerta de APIs. API Management permite validar
el token JWT, limitar peticiones por IP y exponer las operaciones `GET /products`,
`GET /orders` y `POST /orders` delante del backend. Es un servicio con coste por hora desde
que se crea, por lo que no puede entrar en el despliegue por defecto de `infra/main.bicep`:
la capa de red debe seguir desplegándose sin coste y la capa de servicios ya está detrás de
un parámetro opt-in ([ADR-0012](0012-despliegue-por-capas-de-coste.md)).

Además, la SKU más barata no es siempre la adecuada para el laboratorio: Consumption no
admite las propiedades personalizadas de TLS/cifrados que se quieren fijar y no tiene
integración VNet; Developer es la opción más barata que permite esas propiedades y aplicar
la política con `validate-jwt` y límite de peticiones.

## 2. Decisión

1. **Plantilla separada y opt-in.** `infra/apim.bicep` no se importa desde `main.bicep`.
   Quien quiera la puerta de APIs despliega esa plantilla en un grupo de recursos temporal
   y con presupuesto; `main.bicep` conserva su despliegue por defecto de coste cero.
2. **SKU Developer, una unidad.** Se elige por coste y soporte de TLS/cifrados y políticas;
   se acepta que no tiene SLA y que no es una configuración de producción.
3. **Puerta pública con backend público.** La plantilla usa `publicNetworkAccess: Enabled` y
   `virtualNetworkType: None`. El parámetro `apiBackendHost` exige un hostname HTTPS público
   sin esquema ni ruta; el App Service privado de `main.bicep` no es alcanzable desde esta
   capa sin integrar VNet.
4. **Controles en la API.** La política de API limita a 120 llamadas por minuto por IP antes
   de validar el JWT contra Entra ID, para cortar también el tráfico sin autenticar; la API
   no exige clave de suscripción porque la autenticación la hace el token. Se declaran `GET /products`, `GET /orders` y `POST /orders`, y se
   inscribe la API en Defender for APIs con `Microsoft.Security/apiCollections`.
5. **Defender for APIs se activa fuera.** El plan de Defender for APIs es de suscripción y
   tiene coste propio; la plantilla solo crea la colección de API. El runbook indica que no
   debe activarse sin presupuesto y que el coste del plan no está incluido en la estimación.
6. **Exclusiones de PSRule justificadas.** `infra/ps-rule.yaml` excluye
   `Azure.APIM.AvailabilityZone` y `Azure.APIM.MultiRegion` (exigen Premium) y
   `Azure.APIM.DefenderCloud` (falso positivo de PSRule 1.47.0: compara el nombre de la API
   normalizado como `<servicio>/<api>` con el `name` de `apiCollections`, que según la API de
   Defender for APIs es el nombre corto de la API). La exclusión se revisa cuando se corrija
   el módulo o se valide el despliegue.
7. **Excepción de nombre documentada.** El nombre `policy` de las políticas de API Management
   lo fija el proveedor; se añade a la lista de excepciones de
   `scripts/check-infra-names.py` y de [ADR-0011](0011-nombres-de-recurso-caf.md). El resto
   de nombres de la plantilla salen de `resourceName` con las abreviaturas `apim`, `api` y
   `op`.

## 3. Alternativas descartadas

- **Añadir APIM a `main.bicep` con un parámetro booleano más.** Habría que multiplicar las
  condiciones de la plantilla principal y el grupo de recursos de la red pasaría a requerir
  permisos y cuota de APIM; separar la plantilla mantiene la capa base pequeña y de coste
  cero.
- **SKU Consumption.** Es gratuita hasta el tramo de llamadas, pero no admite las propiedades
  de TLS/cifrados ni la integración VNet que se quieren documentar; no permite la misma
  configuración de seguridad.
- **Exponer el backend privado sin integrar VNet.** No es posible con esta plantilla: el
  App Service de `main.bicep` no tiene acceso público. Se documenta como límite y se pide un
  backend público para la prueba.
- **Omitir la inscripción de Defender for APIs para pasar PSRule.** Se prefiere declarar el
  recurso correcto y excluir la regla con el motivo escrito, para que el día que PSRule lo
  evalúe bien no haya que cambiar la plantilla.

## 4. Consecuencias

- El coste de referencia de la capa APIM es 48,03 USD/mes con la SKU Developer (0,0658 USD/h,
  730 h), consultado el 2026-12-14 para `westeurope`. El plan de Defender for APIs y la
  salida al backend no están incluidos.
- La puerta queda expuesta a Internet y sin WAF ni red privada; para producción habría que
  valorar Standard o Premium, integración VNet, dominio propio y CORS.
- `scripts/check-infra-names.py` admite una excepción más, limitada al tipo
  `Microsoft.ApiManagement/service/apis/policies` y al literal `'policy'`.
- La validación local cubre Bicep, linter, nombres, PSRule y Trivy; no sustituye a un
  despliegue real, que queda pendiente de presupuesto y autorización.

## 5. Criterio para revisarla

Se revisa si se despliega APIM y se miden coste real o tiempos de aprovisionamiento, si el
backend debe ser privado (integración VNet o SKU superior), si se necesita SLA o WAF, si
PSRule corrige el falso positivo de Defender o si cambia la lista de excepciones de nombres.
