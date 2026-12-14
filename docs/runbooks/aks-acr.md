# Runbook: AKS y Azure Container Registry para la API

> **Estado:** Runbook preparado (validación estática: Bicep, linter, nombres y Trivy; pendiente de despliegue). La plantilla [`infra/aks.bicep`](../../infra/aks.bicep) compila, pasa el linter, la comprobación de nombres y Trivy config con 0 hallazgos `CRITICAL`/`HIGH`. **Sin ejecutar en Azure:** no se ha creado ningún recurso; los pasos de despliegue, prueba y limpieza de este documento quedan pendientes de presupuesto y autorización.
> **Ámbito:** [`infra/aks.bicep`](../../infra/aks.bicep), [`infra/aks.parameters.example.json`](../../infra/aks.parameters.example.json), este runbook y la documentación relacionada de [`infra/README.md`](../../infra/README.md).
> **Evidencia:** comandos y salidas resumidas de la validación estática local del 2026-12-14 en §7.
> **Relacionado con:** [ADR-0011](../adr/0011-nombres-de-recurso-caf.md), [ADR-0012](../adr/0012-despliegue-por-capas-de-coste.md), [ADR-0015](../adr/0015-aks-acr-optin-y-nombre-de-acr.md), [`infra/README.md`](../../infra/README.md), [Capas gratuitas y de pago](../plataforma-gratis-y-pago.md) y [`defender-for-containers.md`](defender-for-containers.md).

Piensa en AKS como el motor y en ACR como el depósito de piezas: uno ejecuta los contenedores y el otro guarda las imágenes que hay que ejecutar. Este runbook los enciende juntos, mide lo que cuesta mantenerlos y fija cómo se apagan.

Un clúster de Kubernetes no es solo el orquestador: arrastra un registro de imágenes, nodos que se facturan como máquinas virtuales, una red que crea AKS por su cuenta y un plano de control con su propio coste. Este runbook deja esa pieza fuera de la plantilla principal, con una plantilla opt-in separada, mide lo que cuesta encenderla, fija cómo se comprueba y cómo se cierra. `infra/main.bicep` sigue desplegando por defecto solo la red, con coste cero, y no importa este archivo.

## 1. Qué se despliega

| Pieza | Configuración en `infra/aks.bicep` |
|---|---|
| Azure Container Registry | `Microsoft.ContainerRegistry/registries`, SKU `Basic`, identidad gestionada del sistema, cuenta de administrador deshabilitada (`adminUserEnabled: false`), `dataEndpointEnabled: false` y acceso público de red habilitado para hacer push y pull desde el laboratorio |
| Azure Kubernetes Service | `Microsoft.ContainerService/managedClusters`, SKU `Base` con tier `Free`, identidad gestionada del sistema, RBAC de Kubernetes activado y `dnsPrefix` derivado del nombre del clúster |
| Nodo de sistema | Un único nodo inline en `agentPoolProfiles`: modo `System`, 1 nodo `Standard_B2s` (parámetro `nodeVmSize`), Linux, `VirtualMachineScaleSets`, disco de sistema de 32 GB, sin autoescalado |
| Identidad de carga | Emisor OIDC del clúster activado (`oidcIssuerProfile.enabled: true`) y Workload Identity habilitado (`securityProfile.workloadIdentity.enabled: true`); no se declaran identidades federadas ni asignaciones de rol en esta plantilla |
| Red del clúster | `networkPlugin: kubenet`, `loadBalancerSku: standard` y `outboundType: loadBalancer`; AKS crea su propia red virtual y su grupo de recursos de nodos `MC_*` |
| Nombres | Función `resourceName` y objeto `names` con las abreviaturas CAF `cr` y `aks`. El nombre de ACR se forma sin guiones porque el registro no los admite; el de AKS conserva los guiones |
| TLS y transporte | El API server de AKS se expone por HTTPS con el certificado que gestiona Azure y el registro sirve por HTTPS; la plantilla no abre puertos de aplicación ni publica servicios propios |
| Etiquetas | `workload`, `environment` y `managedBy: bicep` en ACR y AKS |

La plantilla **no** incluye integración con la VNet de `infra/main.bicep`, clúster privado, Ingress, certificados, Azure Policy, supervisión con Log Analytics, AcrPull asignado a la identidad del clúster ni el plan de Defender for Containers. El registro y el cluster quedan accesibles por Internet para el laboratorio; el API server de AKS es público y la salida a Internet usa un balanceador estándar que AKS aprovisiona por su cuenta. Defender for Containers se trata aparte en [`defender-for-containers.md`](defender-for-containers.md).

## 2. Requisitos previos

1. Suscripción de Azure con permisos para crear el grupo de recursos, el registro y el clúster (Contributor o superior sobre el grupo y la suscripción para registrar proveedores si hace falta). `az login` activo sobre la suscripción correcta.
2. Autorización explícita de gasto, ventana de prueba y fecha de destrucción. Crea el grupo de recursos con etiquetas `lab`, `owner` y `expires`, y configura una alerta de presupuesto antes de desplegar.
3. Cuota suficiente en la región elegida para un nodo `Standard_B2s` y para crear el clúster. Si la suscripción no admite ese tamaño o no tiene cuota de vCPU, el despliegue fallará al crear el pool de nodos.
4. Herramientas locales: `az` con la extensión `aks` (incluida en la CLI moderna), `kubectl`, Docker para construir y subir la imagen, `bicep` 0.48.1, `python3` y Trivy 0.77.0 para repetir la validación estática.
5. Proveedores de recursos `Microsoft.ContainerRegistry` y `Microsoft.ContainerService` registrados en la suscripción. Puedes comprobarlo con `az provider show --namespace Microsoft.ContainerService --query registrationState` y registrarlos con `az provider register --namespace ...` si aparecen como `NotRegistered`.

## 3. Coste medido

Los precios se consultaron en la Azure Retail Prices API el **2026-12-14** para la región `westeurope`, en USD y sin impuestos. Son precios minoristas de referencia, no una factura. La ventana de prueba se calcula con 7 días = 168 horas y, para el almacenamiento mensual, con un mes de 30 días.

```text
# Filtros usados en https://prices.azure.com/api/retail/prices (api-version=2023-01-01-preview)
serviceName eq 'Azure Kubernetes Service' and armRegionName eq 'westeurope'
contains(serviceName,'Container Registry') and armRegionName eq 'westeurope'
serviceName eq 'Virtual Machines' and armRegionName eq 'westeurope' and armSkuName eq 'Standard_B2s' and priceType eq 'Consumption'
```

| Recurso | Medidor consultado | Precio | Ventana de 7 días |
|---|---|---:|---:|
| ACR Basic | `Basic Registry Unit` (1/día) | 0,1666 USD/día; unos 5,00 USD por 30 días | 1,1662 USD por el registro |
| ACR Basic, almacenamiento | `Data Stored` (1 GB/mes) | 0,10 USD/GB/mes | 0,10 × GB × 7/30 USD; por ejemplo, unos 0,02 USD por 1 GB |
| AKS, plano de control Standard | `Standard Uptime SLA` (1/hora) | 0,10 USD/h; unos 73,00 USD por 730 h | 16,80 USD |
| AKS, medidor `FreeTierInfrastructureCost Uptime SLA` | 1/hora | 0,05 USD/h; unos 36,50 USD por 730 h | 8,40 USD si se facturara |
| Nodo `Standard_B2s` Linux | Virtual Machines BS Series, `B2s` (1/hora) | 0,048 USD/h; unos 35,04 USD por 730 h | 8,064 USD por 1 nodo |

Sobre el plano de control de AKS: [`docs/plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md) describe el tier Free como «AKS sin coste de plano de control». La API de precios lista además un medidor `FreeTierInfrastructureCost Uptime SLA` de 0,05 USD/h con fecha de efecto 2026-10-01, pero su significado exacto de facturación no está confirmado en la documentación consultada. La plantilla usa el tier `Free`, así que la previsión base es 0 USD de plano de control; si ese medidor se factura, añade 0,05 USD/h (8,40 USD en 7 días) y compruébalo en la factura antes de ampliar la ventana.

Fórmula de la ventana de 7 días, sin disco de sistema, direcciones públicas, salida a Internet ni impuestos (todos ellos **por medir**):

```text
coste_7d = 0,1666 * 7
         + 0,10 * GB_almacenados * 7 / 30
         + 0,048 * 168 * nodeCount
         + 0,10 * 168 * (1 si se usara plano Standard)
         + (0,05 * 168 si se factura el medidor FreeTierInfrastructureCost)
```

Con 1 nodo, 1 GB de imagen y tier Free sin ese medidor, la estimación es **≈ 9,25 USD por 7 días**; si el medidor de 0,05 USD/h se factura, **≈ 17,65 USD**. El disco gestionado del nodo, el balanceador y la IP pública que crea AKS para la salida, el tráfico de salida y el almacenamiento real de imágenes quedan **por medir** en la factura. La facturación empieza al crear los recursos y el grupo temporal debe borrarse el día anotado, no dejarse «por si acaso». El plan de Defender for Containers, si se activa, se factura aparte.

## 4. Despliegue

Sustituye `<...>` por valores reales y no subas el archivo de parámetros con identificadores o correo reales al repositorio. Copia el ejemplo fuera del repo:

```bash
az login
az account set --subscription <subscription-id>

az group create \
  --name rg-ecomlab-aks --location westeurope \
  --tags lab=ecomlab owner=<owner> expires=<aaaa-mm-dd>

cp infra/aks.parameters.example.json /tmp/aks.parameters.json
# Revisa /tmp/aks.parameters.json: workload, environmentName, location,
# nodeVmSize y nodeCount. El ejemplo usa los valores por defecto del laboratorio.
```

Parámetros que importan:

| Parámetro | Valor esperado |
|---|---|
| `workload`, `environmentName`, `location` | Los mismos que use el resto de `infra/`; por defecto `ecomlab`, `dev`, `westeurope`. Las regiones admitidas son `westeurope`, `northeurope`, `spaincentral` y `eastus`, con los códigos `weu`, `neu`, `esc` y `eus`. |
| `nodeVmSize` | Tamaño del nodo; por defecto `Standard_B2s`. Comprueba disponibilidad y cuota en la región antes de cambiarlo. |
| `nodeCount` | Número de nodos del pool de sistema entre 1 y 3; por defecto 1. Cada nodo se factura como máquina virtual. |

Valida primero el despliegue sin crear nada y revisa el plan:

```bash
az deployment group validate \
  --resource-group rg-ecomlab-aks \
  --template-file infra/aks.bicep \
  --parameters /tmp/aks.parameters.json

az deployment group what-if \
  --resource-group rg-ecomlab-aks \
  --template-file infra/aks.bicep \
  --parameters /tmp/aks.parameters.json
```

Después despliega. La creación del clúster y del primer nodo tarda varios minutos; no lo interrumpas ni repitas el comando mientras esté en curso:

```bash
az deployment group create \
  --name aks-ecomlab \
  --resource-group rg-ecomlab-aks \
  --template-file infra/aks.bicep \
  --parameters /tmp/aks.parameters.json

az deployment group show \
  --name aks-ecomlab \
  --resource-group rg-ecomlab-aks \
  --query properties.outputs --output json
```

Las salidas son `acrName`, `acrLoginServer`, `aksName` y `aksResourceGroup`. Este procedimiento **no se ha ejecutado** en este repositorio.

## 5. Prueba

Define las variables con las salidas del despliegue y confirma el estado de los dos recursos antes de probar:

```bash
export RG=rg-ecomlab-aks
export ACR_NAME=<acrName>
export ACR_LOGIN_SERVER=<acrLoginServer>
export AKS_NAME=<aksName>

az acr show \
  --name "$ACR_NAME" --resource-group "$RG" \
  --query '{name:name, loginServer:properties.loginServer, admin:properties.adminUserEnabled, sku:sku.name, state:provisioningState}' \
  --output json

az aks show \
  --name "$AKS_NAME" --resource-group "$RG" \
  --query '{state:provisioningState, power:powerState.code, kubernetesVersion:kubernetesVersion, tier:sku.tier, fqdn:fqdn, oidc:oidcIssuerProfile.issuerUrl}' \
  --output json
```

Resultado esperado: ACR en estado `Succeeded`, SKU `Basic` y `admin: false`; AKS en estado `Succeeded`, tier `Free` y una URL de emisor OIDC no vacía.

Obtén las credenciales del clúster y comprueba que el nodo está listo:

```bash
az aks get-credentials \
  --resource-group "$RG" --name "$AKS_NAME" --overwrite-existing

kubectl get nodes -o wide
```

Debe aparecer un nodo en estado `Ready` con el tamaño `Standard_B2s`.

Para probar el registro sin cuenta de administrador, autentica con tu identidad de Entra ID y sube la imagen de la API (o una imagen de prueba) usando el servidor de login del registro:

```bash
az acr login --name "$ACR_NAME"

# Opción A: construir y subir la imagen del repositorio
docker build -t "${ACR_LOGIN_SERVER}/ecommerceapi:lab" .
docker push "${ACR_LOGIN_SERVER}/ecommerceapi:lab"
az acr repository show-tags \
  --name "$ACR_NAME" --repository ecommerceapi --output table

# Opción B: importar una imagen pública de prueba sin construir nada
az acr import \
  --name "$ACR_NAME" --resource-group "$RG" \
  --source docker.io/library/nginx:alpine \
  --image lab/nginx:alpine
```

El despliegue de prueba de más abajo usa la imagen importada en la opción B. Si elegiste la opción A, cambia la imagen por `${ACR_LOGIN_SERVER}/ecommerceapi:lab` y ten en cuenta que la API necesita la configuración de Entra ID y el resto de variables de entorno de la aplicación, que no forman parte de esta plantilla.

El clúster no recibe permisos sobre el registro desde la plantilla. Para permitir que AKS descargue imágenes con su identidad de kubelet, asigna el rol AcrPull fuera de la plantilla (este comando modifica RBAC en Azure):

```bash
az aks update \
  --resource-group "$RG" --name "$AKS_NAME" \
  --attach-acr "$ACR_NAME"
```

La asignación de rol puede tardar unos minutos en propagarse. Si el pod falla con `ImagePullBackOff`, espera y revisa el evento con `kubectl describe pod` antes de repetir el despliegue.

Despliega una carga mínima y comprueba que se descarga la imagen desde ACR y arranca:

```bash
kubectl create deployment nginx-lab \
  --image="${ACR_LOGIN_SERVER}/lab/nginx:alpine"
kubectl rollout status deployment/nginx-lab
kubectl get pods -o wide
```

Resultado esperado: el pod pasa a `Running` y el evento de descarga apunta al registro del laboratorio. Si se usó la imagen de la API, el pod necesita la configuración de Entra ID y el resto de variables de entorno de la aplicación, que no forman parte de esta plantilla; para esta prueba basta la imagen mínima. Al terminar, borra el despliegue de prueba:

```bash
kubectl delete deployment nginx-lab
```

### Criterios de aceptación

- El despliegue termina en `Succeeded` y las salidas muestran `acrName`, `acrLoginServer`, `aksName` y `aksResourceGroup`.
- `az acr show` devuelve SKU `Basic`, estado `Succeeded` y `adminUserEnabled: false`.
- `az aks show` devuelve estado `Succeeded`, tier `Free` y un emisor OIDC; `kubectl get nodes` muestra un nodo `Ready`.
- Un pod desplegado con una imagen del ACR pasa a `Running` después de `az aks update --attach-acr`.
- La limpieza de §6 elimina el grupo de recursos y no deja el grupo de nodos `MC_*` ni recursos asociados.

## 6. Limpieza y vuelta atrás

No hay datos persistentes en esta capa: la vuelta atrás es eliminar el grupo de recursos temporal. AKS crea además su propio grupo de recursos de nodos, con nombre `MC_<grupo>_<clúster>_<región>` y los recursos de red, discos y balanceador asociados. Ese grupo se gestiona desde el clúster y Azure lo elimina al borrar el clúster cuando pertenece a la misma suscripción y no contiene recursos ajenos; no des por hecho que ha desaparecido sin comprobarlo:

```bash
az group delete --name rg-ecomlab-aks --yes

# Comprueba que no quedan restos del laboratorio:
az group exists --name rg-ecomlab-aks
az group list --query "[?starts_with(name, 'MC_')].name" --output tsv
az aks list --query "[].{name:name, rg:resourceGroup}" --output table
az acr list --query "[].{name:name, rg:resourceGroup}" --output table
```

Si tras borrar el grupo aparece un `MC_*` que pertenece a este clúster, revísalo y bórralo de forma explícita; no borres un grupo `MC_*` de otro clúster:

```bash
az group delete --name <MC_...> --yes
```

Limpia los archivos y variables locales que contengan datos de la prueba y quita el contexto de Kubernetes añadido al kubeconfig:

```bash
rm -f /tmp/aks.json /tmp/aks.parameters.json
docker logout "$ACR_LOGIN_SERVER" 2>/dev/null || true
kubectl config delete-context "$AKS_NAME" 2>/dev/null || true
kubectl config delete-cluster "$AKS_NAME" 2>/dev/null || true
unset RG ACR_NAME ACR_LOGIN_SERVER AKS_NAME
```

La eliminación del grupo de recursos es irreversible. Antes de darlo por cerrado, comprueba la factura del día y que no queda ningún grupo `MC_*` asociado.

## 7. Validación estática ejecutada el 2026-12-14

Sin desplegar en Azure y sin credenciales de suscripción. Comandos ejecutados en la raíz del repositorio con Bicep 0.48.1, Python 3.14.4 y Trivy 0.77.0:

```bash
bicep build infra/aks.bicep --outfile /tmp/aks.json
bicep lint infra/aks.bicep
python3 scripts/check-infra-names.py infra/aks.bicep
trivy config --ignorefile /dev/null --severity CRITICAL,HIGH --exit-code 1 /tmp/aks.json
```

| Comprobación | Resultado observado |
|---|---|
| `bicep build` | Código de salida 0, sin avisos ni errores; ARM generado en `/tmp/aks.json`. |
| `bicep lint` | Código de salida 0, sin avisos. |
| `python3 scripts/check-infra-names.py infra/aks.bicep` | Código de salida 0: `infra/aks.bicep: todos los nombres salen de \`resourceName\` o de una excepción de la plataforma.` |
| Trivy config 0.77.0 | Código de salida 0: 0 misconfiguraciones `CRITICAL`/`HIGH` en `/tmp/aks.json`; el comando usa `--ignorefile /dev/null` y omite el `.trivyignore` del repositorio. |

No se ejecutó `az deployment group validate`, `what-if`, `create`, `az aks update` ni ninguna llamada a Azure. Tampoco se ejecutó PSRule sobre esta plantilla. Los pasos de §4, §5 y §6 quedan como procedimiento a ejecutar con presupuesto y autorización.

## 8. Riesgos y límites conocidos

- **No está probado en Azure.** La creación del clúster, la asignación AcrPull con `az aks update --attach-acr`, el arranque del nodo y la descarga de la imagen solo se han validado estáticamente. Los tiempos de creación, cuotas de vCPU, disponibilidad de `Standard_B2s` y límites de suscripción no se han medido.
- **Coste de los nodos y recursos que crea AKS.** El nodo `Standard_B2s`, su disco de sistema de 32 GB, el balanceador estándar, la IP pública de salida, el almacenamiento de imágenes y el tráfico de salida pueden sumar bastante más que el ACR Basic. El disco, el balanceador y la salida están **por medir**. El medidor `FreeTierInfrastructureCost Uptime SLA` de 0,05 USD/h aparece en la API de precios con efecto 2026-10-01; si se factura, el coste del plano de control deja de ser cero. Pon una alerta de presupuesto y mide la factura en las primeras horas.
- **Exposición de red.** El API server de AKS es público, no hay restricción por IP de origen ni clúster privado, y el ACR tiene acceso público de red. No hay integración con la VNet de `main.bicep` ni políticas de red de Kubernetes. Para producción haría falta clúster privado o rangos autorizados, Private Link en ACR (no disponible en Basic), Ingress con TLS y segmentación.
- **Seguridad del clúster incompleta.** La plantilla activa RBAC, OIDC y Workload Identity, pero no configura identidades federadas, asignaciones de rol, Azure Policy, admission controllers adicionales ni deshabilita las cuentas locales de administrador. La asignación AcrPull se hace a mano con `az aks update --attach-acr`; la plantilla no la crea.
- **SKU Basic de ACR.** No incluye geo-replicación, Private Link, retención automática, cuarentena de imágenes ni firma de contenido. La cuenta de administrador está deshabilitada y el acceso exige identidad de Entra ID; para producción habría que valorar Standard o Premium según necesidades.
- **Versión de Kubernetes no fijada.** La plantilla omite `kubernetesVersion`, de modo que Azure elige la versión predeterminada disponible en la región. Las actualizaciones y el fin de soporte pueden cambiar el comportamiento entre despliegues.
- **Grupo de nodos gestionado `MC_*`.** Queda fuera del alcance de la plantilla y contiene red, discos y balanceador que se facturan aparte. Su eliminación depende del grupo de recursos del clúster y debe comprobarse en la limpieza.
- **Nombre del ACR y del clúster.** El nombre de ACR se forma sin guiones a partir de `workload`, entorno, región y un sufijo derivado del grupo de recursos; es único a nivel global y dos grupos con la misma combinación podrían colisionar. Si el despliegue falla por nombre ocupado, cambia `workload` o usa otra región.
- **Defender for Containers.** El plan de Defender for Containers no se activa con esta plantilla, tiene coste propio y se documenta en [`defender-for-containers.md`](defender-for-containers.md). La protección de tiempo de ejecución y las recomendaciones deben presupuestarse y validarse aparte.
- **Ruido de validación.** Trivy clasifica el ARM compilado como `cloudformation` en su salida, aunque las 0 misconfiguraciones `CRITICAL`/`HIGH` son el resultado observado sobre `/tmp/aks.json`. No se aplicó el `.trivyignore` del repositorio: el comando usa `--ignorefile /dev/null`.
