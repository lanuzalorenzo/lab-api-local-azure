# Runbook: despliegue de la capa sin coste por OIDC desde GitHub Actions

> **Estado:** Runbook preparado (2026-12-25; validación estática; workflow sin ejecutar en Azure). El workflow `.github/workflows/deploy-oidc.yml` compila la plantilla, pero la identidad federada, el rol mínimo, las variables del repositorio y la ejecución real quedan pendientes de la ventana Azure. No se ha guardado ningún secreto ni contraseña de Azure.
> **Ámbito:** `.github/workflows/deploy-oidc.yml`, `infra/main.bicep`, `infra/main.parameters.example.json` y las variables de repositorio `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `API_CLIENT_ID` y `API_AUDIENCE`.
> **Evidencia:** comprobaciones locales de §7 (Bicep, nombres de recurso, acciones fijadas y Gitleaks). No hay ejecución del workflow ni despliegue asociado.
> **Relacionado con:** [`infra/README.md`](../../infra/README.md), [`plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md), [ADR-0012](../adr/0012-despliegue-por-capas-de-coste.md), [ADR-0011](../adr/0011-nombres-de-recurso-caf.md), [`tokens-entra-id.md`](tokens-entra-id.md) y [`repo-governance.md`](../repo-governance.md).

Es como dejar preparada una llave temporal para un almacén vacío: solo se entrega si el almacén es de laboratorio, se comprueba que dentro solo está la red que se quería montar y se vuelve a cerrar al terminar. La llave no guarda contraseña, pero sí abre la puerta del almacén, por eso se usa una suscripción dedicada y el grupo se borra aunque algo falle.

Este runbook pone el despliegue de la red en un botón manual de GitHub Actions: la identidad de Azure se crea una vez con federación OIDC, el workflow pide un token efímero, despliega solo VNet, subredes y NSG con `desplegarServiciosDePago=false`, comprueba el resultado y borra el grupo temporal aunque falle un paso. No usa contraseñas, secretos de cliente ni cuentas de servicio con credenciales guardadas.

## 1. Qué hace el workflow

| Paso | Qué hace |
|---|---|
| Disparo | Solo `workflow_dispatch`, y el job se ejecuta únicamente si la referencia es `refs/heads/main` |
| Permisos de GitHub | `contents: read` global y en el job; `id-token: write` solo en el job de despliegue |
| Sesión | `azure/login` fijada a SHA completo, con `client-id`, `tenant-id` y `subscription-id` desde variables del repositorio; sin `client-secret` |
| Grupo temporal | Crea `rg-ecomlab-oidc-<run-id>` con etiquetas `lab`, `owner` y `expires`; si el nombre ya existe, falla en lugar de reutilizarlo |
| Despliegue | `az deployment group create` con `infra/main.bicep` y `desplegarServiciosDePago=false` fijado en el comando, no como entrada del workflow |
| Validación posterior | Comprueba estado `Succeeded`, salidas de pago vacías, que solo existan tipos de red y que la VNet, las dos subredes y el NSG conserven la configuración esperada (§4) |
| Limpieza | En `always()`, tras un login correcto y solo si el paso de creación marcó el grupo temporal como creado, lo borra y espera a que desaparezca; si falla, el job falla y queda el comando manual de §5 |

El workflow no acepta un grupo de recursos existente ni un valor alternativo de `desplegarServiciosDePago`; la única entrada es la región (`westeurope` por defecto). No toca API Management, AKS/ACR, Sentinel, Key Vault, App Service, Log Analytics ni Private Endpoints.

## 2. Preparación en la ventana Azure

Estos pasos se ejecutan una vez, con un propietario de la suscripción de laboratorio, y no se han ejecutado desde el repositorio. Sustituye los marcadores `<...>` por valores reales en una shell aislada; no guardes secretos en archivos del repositorio.

### 2.1. Comprobar la suscripción de laboratorio

Usa un tenant y una suscripción dedicados al laboratorio, nunca producción. La identidad tendrá permiso para crear y borrar grupos de recursos y para escribir VNet y NSG; el rol mínimo de §2.3 no debe asignarse a una suscripción con cargas ajenas.

```bash
export TENANT_ID="<tenant-id>"
export SUBSCRIPTION_ID="<subscription-id>"

az login --tenant "${TENANT_ID}"
az account set --subscription "${SUBSCRIPTION_ID}"
az account show --query '{nombre:name, suscripcion:id, tenant:tenantId}' -o table
```

### 2.2. Crear la aplicación federada, sin secretos

El registro de aplicación no lleva contraseña ni secreto: confía en el emisor OIDC de GitHub para el repositorio público y la rama `main`.

```bash
export APP_CLIENT_ID="$(az ad app create \
  --display-name "lab-api-local-azure-oidc" \
  --query appId -o tsv)"

export SP_OBJECT_ID="$(az ad sp create \
  --id "${APP_CLIENT_ID}" \
  --query id -o tsv)"

az ad app federated-credential create \
  --id "${APP_CLIENT_ID}" \
  --parameters '{
    "name": "github-main",
    "issuer": "https://token.actions.githubusercontent.com",
    "subject": "repo:lanuzalorenzo/lab-api-local-azure:ref:refs/heads/main",
    "description": "Deploy de red desde main",
    "audiences": [
      "api://AzureADTokenExchange"
    ]
  }'
```

Si la aplicación ya existe de una ventana anterior, reutiliza su `appId` y su *service principal* en lugar de crear otro, y comprueba la credencial federada con:

```bash
az ad app federated-credential list --id "${APP_CLIENT_ID}" \
  --query '[].{nombre:name, emisor:issuer, sujeto:subject, audiencias:audiences}' -o table
```

El sujeto debe ser exactamente `repo:lanuzalorenzo/lab-api-local-azure:ref:refs/heads/main`. Cambiar de rama o añadir un entorno de GitHub exige otra credencial federada y otro sujeto; no se añade aquí.

### 2.3. Asignar un rol mínimo sobre la suscripción de laboratorio

El rol personalizado permite gestionar grupos de recursos, despliegues ARM y recursos de red VNet/NSG en toda la suscripción de laboratorio. No incluye escritura en Key Vault, App Service, planes, Log Analytics ni otros recursos de pago, ni asignar roles, pero `Microsoft.Resources/subscriptions/resourceGroups/delete` a ámbito de suscripción permite borrar cualquier grupo de recursos, incluido uno con recursos de pago, y los comodines de despliegue y red aplican a cualquier grupo. Por eso debe asignarse solo en una suscripción de laboratorio dedicada, sin cargas ajenas ni producción.

```bash
cat > /tmp/rol-oidc-red.json <<JSON
{
  "Name": "LabRedOidcVnetNsg",
  "IsCustom": true,
  "Description": "Grupo temporal y red VNet/NSG para el despliegue OIDC del laboratorio",
  "Actions": [
    "Microsoft.Resources/subscriptions/read",
    "Microsoft.Resources/subscriptions/locations/read",
    "Microsoft.Resources/subscriptions/resourceGroups/read",
    "Microsoft.Resources/subscriptions/resourceGroups/write",
    "Microsoft.Resources/subscriptions/resourceGroups/delete",
    "Microsoft.Resources/subscriptions/resourceGroups/resources/read",
    "Microsoft.Resources/deployments/*",
    "Microsoft.Network/virtualNetworks/*",
    "Microsoft.Network/networkSecurityGroups/*",
    "Microsoft.Network/locations/*/read"
  ],
  "NotActions": [],
  "DataActions": [],
  "NotDataActions": [],
  "AssignableScopes": [
    "/subscriptions/${SUBSCRIPTION_ID}"
  ]
}
JSON

az role definition create \
  --role-definition @/tmp/rol-oidc-red.json

export ROLE_DEF_ID="$(az role definition list --custom-role-only true \
  --query "[?roleName=='LabRedOidcVnetNsg'].id | [0]" -o tsv)"
test -n "${ROLE_DEF_ID}"

az role assignment create \
  --assignee-object-id "${SP_OBJECT_ID}" \
  --assignee-principal-type ServicePrincipal \
  --role "${ROLE_DEF_ID}" \
  --scope "/subscriptions/${SUBSCRIPTION_ID}"
```

El rol se asigna en el ámbito de la suscripción porque el workflow crea el grupo temporal; por eso la suscripción debe ser exclusiva de laboratorio y no compartirse con cargas ajenas ni producción. No incluye escritura en los proveedores de servicios de pago, pero sí permite borrar grupos de recursos y escribir red y despliegues en ese ámbito. Si el despliegue falla en la ventana por una acción de lectura no incluida, amplía solo la acción de lectura que falte y justifícalo en la evidencia.

### 2.4. Configurar las variables del repositorio

Los identificadores no son secretos, pero tampoco se escriben en el repositorio. `API_CLIENT_ID` y `API_AUDIENCE` son los del registro de aplicación de la API descrito en [`tokens-entra-id.md`](tokens-entra-id.md); con `desplegarServiciosDePago=false` la plantilla los exige como parámetros, pero no crea servicios con ellos.

```bash
gh variable set AZURE_CLIENT_ID --body "${APP_CLIENT_ID}"
gh variable set AZURE_TENANT_ID --body "${TENANT_ID}"
gh variable set AZURE_SUBSCRIPTION_ID --body "${SUBSCRIPTION_ID}"
gh variable set API_CLIENT_ID --body "<api-client-id>"
gh variable set API_AUDIENCE --body "<api-audience>"

gh variable list
```

No crees `AZURE_CLIENT_SECRET` ni ningún secreto de contraseña para este flujo. El workflow falla antes de entrar en Azure si falta alguna de las cinco variables.

## 3. Ejecución del workflow

Lánzalo desde `main` con la interfaz de Actions o con `gh`:

```bash
gh workflow run deploy-oidc.yml --ref main -f location=westeurope
export RUN_ID="<run-id>"
gh run list --workflow deploy-oidc.yml --limit 1
gh run watch "${RUN_ID}"
```

La concurrencia del workflow no cancela ejecuciones en curso: una segunda ejecución espera para que la limpieza de la primera no se interrumpa. El nombre del grupo temporal incluye `github.run_id`, de modo que dos ejecuciones no comparten grupo.

El job muestra en el resumen de cada paso el grupo creado, el despliegue y la validación. La evidencia de la ventana debe guardar el enlace del run, el `run_id`, la región, la salida de la validación posterior y el resultado del borrado. Hasta entonces este documento y el workflow quedan como **Runbook preparado**, no como Validado.

## 4. Validación posterior

El paso de validación falla si alguna de estas condiciones no se cumple:

- `az deployment group show` devuelve `provisioningState` igual a `Succeeded`.
- Las salidas `apiHostName`, `keyVaultName`, `logAnalyticsWorkspaceId` y `apiPrincipalId` son cadenas vacías, como exige `desplegarServiciosDePago=false`.
- `az resource list` solo contiene tipos de red allowlisted: VNet, subredes y NSG. Cualquier otro tipo, incluido un recurso de pago, hace fallar la validación.
- Hay exactamente una VNet con dos subredes: la de la API está delegada en `Microsoft.Web/serverFarms` y asociada al NSG; la otra tiene `privateEndpointNetworkPolicies` en `Disabled`.
- Hay exactamente un NSG con exactamente las tres reglas de la plantilla: `DenyAllInbound` (`Inbound`, `Deny`, prioridad `4096`), `AllowHttpsFromVirtualNetwork` (`Inbound`, `Allow`, `Tcp`, origen `VirtualNetwork`, destino `443`) y `AllowAzureLoadBalancer` (`Inbound`, `Allow`, `*`, origen `AzureLoadBalancer`); cualquier regla extra hace fallar la validación.

La validación comprueba la red y el contrato de coste de la plantilla; no demuestra que la API esté desplegada ni prueba servicios de pago. Esas capacidades siguen fuera de esta ventana y mantienen su estado en [`capacidades.md`](../capacidades.md).

## 5. Limpieza

La limpieza normal la hace el propio workflow en el paso `Borrar el grupo de recursos temporal`: se ejecuta con `always()` cuando el login tuvo éxito y el paso de creación marcó el grupo temporal como creado (no toca un grupo preexistente), borra `rg-ecomlab-oidc-<run-id>` con `--yes --no-wait` y espera hasta 10 minutos a que `az group exists` devuelva `false`. Si el borrado falla, el job queda en rojo y el grupo conserva la etiqueta `expires`.

Comprueba que no queda ningún grupo temporal:

```bash
az group list \
  --query "[?contains(name, 'rg-ecomlab-oidc-')].{nombre:name, estado:properties.provisioningState}" \
  -o table
```

Si aparece uno, bórralo a mano con el identificador de la ejecución:

```bash
az group delete --name "rg-ecomlab-oidc-<run-id>" --yes --no-wait
az group list \
  --query "[?contains(name, 'rg-ecomlab-oidc-')].{nombre:name, estado:properties.provisioningState}" \
  -o table
```

Si la ventana de laboratorio ha terminado y no se va a repetir el despliegue, retira también la identidad federada, el rol personalizado y las variables. No borres aplicaciones, roles ni asignaciones que no hayas creado tú:

```bash
az role assignment delete \
  --assignee-object-id "${SP_OBJECT_ID}" \
  --role "${ROLE_DEF_ID}" \
  --scope "/subscriptions/${SUBSCRIPTION_ID}"

az role definition delete --name "$(basename "${ROLE_DEF_ID}")"
az ad sp delete --id "${SP_OBJECT_ID}"
az ad app delete --id "${APP_CLIENT_ID}"

for NOMBRE in AZURE_CLIENT_ID AZURE_TENANT_ID AZURE_SUBSCRIPTION_ID API_CLIENT_ID API_AUDIENCE; do
  gh variable delete "${NOMBRE}"
done

rm -f /tmp/rol-oidc-red.json
unset TENANT_ID SUBSCRIPTION_ID APP_CLIENT_ID SP_OBJECT_ID ROLE_DEF_ID NOMBRE
```

Comprueba que la aplicación y el *service principal* ya no se encuentran:

```bash
if az ad app show --id "${APP_CLIENT_ID}" >/dev/null 2>&1; then
  echo "Queda la aplicación: ${APP_CLIENT_ID}"
fi
if az ad sp show --id "${SP_OBJECT_ID}" >/dev/null 2>&1; then
  echo "Queda el service principal: ${SP_OBJECT_ID}"
fi
```

## 6. Riesgos y límites

- **Sin ejecución real:** no hay evidencia de identidad federada, asignación de rol, despliegue, validación posterior ni borrado ejecutados por el workflow. Todo eso queda pendiente de la ventana Azure; no se presenta como Validado.
- **Sujeto OIDC fijado a `main`:** el job se salta fuera de `refs/heads/main` y la credencial federada solo confía en ese sujeto. Si se usa un entorno de GitHub o una rama distinta, hay que actualizar ambos y volver a validar.
- **Rol de ámbito de suscripción:** el rol mínimo permite crear y borrar grupos de recursos, escribir VNet y NSG y gestionar despliegues en toda la suscripción de laboratorio; borrar un grupo puede arrastrar recursos de pago si los hubiera. En una suscripción compartida habría que aislar el laboratorio o revisar el ámbito antes de asignarlo; no se asigna en producción.
- **Limpieza dependiente del runner:** si el runner se pierde o se agota el tiempo, el grupo temporal puede quedar hasta la limpieza manual de §5. Las etiquetas `expires` y el listado por prefijo ayudan a encontrarlo; la red sin servicios de pago no tiene medidor, pero no se deja por descuido.
- **Solo capa de red:** `desplegarServiciosDePago=false` está fijado en el workflow y el rol no permite crear los servicios de pago; para desplegarlos hace falta otro cambio revisado, presupuesto y autorización.
- **La validación no sustituye a una prueba de la API:** comprueba la forma de la red y las salidas vacías; no prueba autenticación, DNS privado ni conectividad de la API.

## 7. Validación local ejecutada

Las comprobaciones siguientes se ejecutaron en local el 2026-12-25; ninguna llamó a Azure, `az login` no se ejecutó y el workflow no se lanzó en Actions:

```bash
bicep build infra/main.bicep --outfile /tmp/main.json
bicep lint infra/main.bicep
python3 scripts/check-infra-names.py infra
python3 scripts/check-workflow-pins.py .github/workflows
gitleaks detect --source . --redact --verbose --exit-code 2
```

| Comprobación | Resultado observado |
|---|---|
| `bicep build infra/main.bicep` | OK, `/tmp/main.json` generado |
| `bicep lint infra/main.bicep` | OK, sin avisos |
| `scripts/check-infra-names.py infra` | OK, los cuatro archivos usan `resourceName` o una excepción de la plataforma |
| `scripts/check-workflow-pins.py .github/workflows` | OK: 33 referencias, 24 por SHA, 9 propias por etiqueta y 0 hallazgos |
| `gitleaks detect` y `gitleaks dir` | OK: 168 commits y árbol de trabajo escaneados, 0 fugas |
| Sintaxis del workflow | YAML parseado, bloques `bash -n` y Python compilado sin errores; validación simulada con JSON representativo de `az` |

Esta validación es estática: no sustituye la ejecución de §3 ni completa la evidencia de la ventana Azure.
