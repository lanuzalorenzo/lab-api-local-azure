# Runbook: Defender for Containers sobre AKS y ACR

> **Estado:** Runbook preparado (validación estática; sin desplegar). El plan de Defender for Containers se activa a nivel de suscripción y no forma parte de [`infra/aks.bicep`](../../infra/aks.bicep), que solo declara el clúster y el registro. **No se ha activado el plan, no se ha desplegado el clúster, no se ha escaneado ninguna imagen y no se ha generado ni consultado ninguna alerta en Azure:** los pasos de despliegue, prueba y limpieza quedan pendientes de presupuesto y autorización.
> **Ámbito:** [`infra/aks.bicep`](../../infra/aks.bicep), [`aks-acr.md`](aks-acr.md), la suscripción de Azure para el plan y el autoaprovisionamiento, y las capas de coste de [`plataforma-gratis-y-pago.md`](../plataforma-gratis-y-pago.md).
> **Evidencia:** validación documental local del 2026-12-14 en §6; precios de la Azure Retail Prices API consultados el 2026-12-14 en §4.
> **Relacionado con:** [`aks-acr.md`](aks-acr.md), [`infra/aks.bicep`](../../infra/aks.bicep), [ADR-0015](../adr/0015-aks-acr-optin-y-nombre-de-acr.md), [Capas gratuitas y de pago](../plataforma-gratis-y-pago.md), [Modelado de amenazas y AppSec](../threat-model-appsec.md) y [`defender-for-apis.md`](defender-for-apis.md).

Defender for Containers es una cámara dentro del almacén: observa el clúster y las imágenes, pero no crea ni el clúster ni el registro. Este runbook activa esa vigilancia, mide su coste y fija cómo se retira.

Defender for Containers añade detección y postura sobre un clúster que ya existe. No crea el clúster ni el registro: observa lo que ocurre en AKS, revisa las imágenes de ACR y despliega componentes para recoger señales de ejecución. Este runbook separa lo que la plantilla de AKS y ACR sí declara de lo que se activa en la suscripción, mide lo que cuesta la capa de detección, fija cómo se comprobaría y cómo se apaga. El clúster, el registro y esta capa de detección son opt-in: el despliegue por defecto de `infra/main.bicep` sigue teniendo coste cero.

## 1. Qué configura

El clúster y el registro se despliegan con [`infra/aks.bicep`](../../infra/aks.bicep) según [`aks-acr.md`](aks-acr.md): ACR Basic, AKS con tier `Free`, un nodo de sistema `Standard_B2s`, RBAC, emisor OIDC y Workload Identity. Esa plantilla **no** activa Defender for Containers, no instala Azure Policy y no envía logs a Log Analytics.

Defender for Containers se activa en Microsoft Defender for Cloud a nivel de suscripción. A partir de ahí, el producto descubre los clústeres y, si el autoaprovisionamiento está habilitado, despliega los componentes soportados. Los componentes y sus funciones son:

| Componente | Qué aporta en este laboratorio | Cómo se habilita | Estado |
|---|---|---|---|
| Plan Containers `Standard` | Detección de amenazas, inventario y recomendaciones para clústeres AKS y sus imágenes | Portal de Defender for Cloud o `az security pricing create --name Containers --tier Standard` | Diseño; no activado |
| Defender sensor | Telemetría de ejecución en los nodos; base de las alertas de comportamiento y malware | Autoaprovisionamiento del plan, o `az aks update --enable-defender` en el clúster | Diseño; no instalado |
| Azure Policy para Kubernetes | Evaluación de configuración y recomendaciones de postura del clúster | Componente del plan o `az aks enable-addons --addons azure-policy` | Diseño; no habilitado |
| Acceso a la API de Kubernetes | Inventario, análisis de configuración y metadatos del clúster | Ajuste del plan; en AKS usa la integración gestionada de Azure | Diseño; no verificado |
| Acceso al registro y evaluación de imágenes | Escaneo de vulnerabilidades de las imágenes de ACR | Ajuste del plan y acceso al registro; requiere un ACR con imágenes | Diseño; no verificado |
| Agentless scanning for machines | Análisis sin agente de discos de nodos, vulnerabilidades y secretos | Componente opcional del plan | Diseño; no verificado |
| Defender Security Gating y anti-malware | Control de admisión y detección de malware en tiempo de ejecución | Componentes opcionales; no se presuponen activos | Diseño; no verificado |

Para AKS, el sensor se despliega como complemento gestionado de AKS y no exige conectividad entrante al clúster. El plano de control se recoge mediante la integración gestionada de Azure; no hace falta habilitar un *pipeline* de auditoría de Kubernetes en el clúster. Los clústeres EKS, GKE y Arc usan extensiones de Azure Arc, pero este laboratorio es AKS y no cubre esos caminos.

El plan **no** se crea con `infra/aks.bicep`; es una capa de suscripción con coste propio. La colección de imágenes y el clúster siguen existiendo si el plan se apaga, y los componentes ya desplegados no se desinstalan solos al desactivar el plan. La limpieza tiene que ocuparse de las dos cosas.

## 2. Requisitos previos

1. Suscripción de Azure con `az login` activo y permisos para crear o modificar el clúster y el registro. Para activar el plan y desplegar componentes manualmente hacen falta permisos de colaborador o administrador de seguridad; la incorporación de componentes manuales exige además acceso suficiente sobre el clúster. Confirma el rol concreto en la suscripción antes de ejecutar.
2. El clúster AKS y el ACR desplegados y en estado `Succeeded` según [`aks-acr.md`](aks-acr.md) §4. Este runbook no repite su despliegue y no asume que ya existan.
3. El emisor OIDC del clúster activo. `infra/aks.bicep` lo declara con `oidcIssuerProfile.enabled: true`; compruébalo con `az aks show` antes de usar el despliegue manual del sensor, porque el complemento de Defender lo exige.
4. Al menos una imagen en ACR para que el escaneo de imágenes tenga algo que evaluar. Sin imagen no hay hallazgos de vulnerabilidades que comprobar.
5. Autorización explícita de gasto, presupuesto con alerta y fecha de destrucción anotada. El plan se factura a nivel de suscripción y no se borra con el grupo de recursos; si el propietario no autoriza el gasto, este runbook queda en Diseño.
6. Decisión escrita sobre el alcance. El plan afecta a todos los clústeres y recursos de contenedor descubiertos en la suscripción, no solo a este laboratorio. Si la suscripción ya tiene un plan activo, no se cambia ni se desactiva sin autorización; este runbook solo comprueba.
7. Salida a Internet permitida desde los nodos hacia `*.cloud.defender.microsoft.com` por el puerto 443 si el clúster restringe el egreso. El clúster del laboratorio no configura una salida restringida, pero no se da por probada la conectividad del sensor.
8. Herramientas locales: `az`, `kubectl`, `bicep` solo para la validación de otros runbooks y `python3` para las comprobaciones documentales. La prueba de alertas, si se hace, usa el material documentado de Microsoft y un clúster de laboratorio dedicado.

No se ha verificado la asignación de roles que Defender usa para leer ACR ni la identidad exacta con la que el plan accede al registro. El `AcrPull` que asigna `aks-acr.md` a la identidad del clúster sirve para que los nodos descarguen imágenes; no es lo mismo que el acceso del plan al registro. Si el escaneo no aparece, revisa primero el acceso al ACR y las recomendaciones del plan, no des por hecho que el sensor es el problema.

## 3. Qué alertas ofrece y cómo se consultan

Defender for Containers genera alertas de plano de control y de tiempo de ejecución. La disponibilidad depende de los componentes activos, de la distribución de Kubernetes y de la configuración del clúster.

| Familia | Ejemplos documentados | Qué indica |
|---|---|---|
| Plano de control | Despliegue de contenedores privilegiados, exposición arriesgada de servicios, actividad anómala de cuentas de servicio | Operaciones en la API de Kubernetes que pueden comprometer el clúster |
| Tiempo de ejecución | Web shell, criptominería, herramientas de escaneo de red, *binary drift*, detección basada en DNS, malware | Comportamiento sospechoso dentro de contenedores y nodos |
| Postura e imágenes | Recomendaciones de configuración y hallazgos de vulnerabilidades en imágenes de ACR | Riesgos de configuración o de imagen, no siempre alertas de ataque |

Los hallazgos de vulnerabilidades de ACR son recomendaciones y datos de inventario; no deben presentarse como alertas de ataque. Las alertas de ejecución necesitan el sensor; las de postura necesitan Azure Policy; sin esos componentes la cobertura es parcial aunque el plan esté en `Standard`.

### Consulta con CLI

Los comandos siguientes son de solo lectura y están documentados. **No se han ejecutado** en este repositorio:

```bash
# Alertas del grupo de recursos del clúster
az security alert list \
  --resource-group rg-ecomlab-aks \
  --output table

# Salida completa para revisar el recurso, el clúster y el contenedor afectados
az security alert list \
  --resource-group rg-ecomlab-aks \
  --output json

# Detalle de una alerta concreta
az security alert show \
  --resource-group rg-ecomlab-aks \
  --location westeurope \
  --name <alertName>
```

`az security alert show` exige `--location`. En el portal están en **Microsoft Defender for Cloud > Security alerts**; el portal de Defender permite filtrar por clúster, namespace, contenedor e imagen. El clúster del laboratorio no envía diagnósticos a Log Analytics, así que la investigación depende de las alertas, de `kubectl` y de los logs que el propio clúster o la aplicación expongan.

### Qué hacer ante una alerta

1. Identifica el clúster, el namespace, el pod, el contenedor, el nodo y el *digest* de la imagen. Sin esa relación no se puede saber si la alerta es del laboratorio o de otra carga.
2. Comprueba si la alerta coincide con una prueba autorizada. El simulador de Microsoft y sus recursos de prueba deben estar anotados con fecha y escenario.
3. Revisa el contexto antes de borrar nada: `kubectl describe` del pod, eventos del namespace, configuración de privilegios, identidad de servicio, imagen desplegada y diferencias con el *digest* esperado.
4. Contén con el mínimo daño. Aísla el pod o el nodo afectado, retira el despliegue privilegiado, rota las credenciales o secretos expuestos y restringe la salida si el comportamiento lo justifica. No borres el pod ni el nodo antes de guardar la evidencia.
5. Registra la decisión y actualiza el estado de la alerta. Los estados documentados de `az security alert update` son `dismiss`, `activate`, `resolve` e `inProgress`:

```bash
az security alert update \
  --resource-group rg-ecomlab-aks \
  --location westeurope \
  --name <alertName> \
  --status inProgress

# Cuando esté investigada y cerrada:
az security alert update \
  --resource-group rg-ecomlab-aks \
  --location westeurope \
  --name <alertName> \
  --status resolve
```

No hay alertas reales probadas. Las alertas de este runbook son Diseño hasta que se active el plan, se desplieguen los componentes y se ejecute una prueba autorizada.

### Prueba de alerta (diseñada, no ejecutada)

La documentación de Microsoft ofrece un simulador de alertas de Kubernetes, de código abierto y sin código malicioso, que despliega recursos de prueba en el clúster. Solo se usaría en un clúster de laboratorio dedicado, nunca en uno compartido o de producción, siguiendo el README del repositorio oficial y limpiando después sus recursos. Los pasos serían:

1. Confirmar que el plan, el sensor y la conectividad están listos y que el clúster es desechable.
2. Ejecutar un escenario del simulador según su README, anotando fecha, escenario y recursos creados.
3. Esperar hasta una hora y consultar las alertas del clúster con los comandos anteriores.
4. Registrar si la alerta aparece, con su identificador y su gravedad, y limpiar los recursos de prueba según el README.
5. Si no hay clúster dedicado, autorización o presupuesto, no se simula: se registra «sin alerta de prueba» y no se presenta como PASS.

No se propone subir una imagen vulnerable a ACR para forzar hallazgos. Si la imagen de la API ya está publicada, sus hallazgos se revisan como evidencia de escaneo sin introducir una carga vulnerable nueva.

## 4. Coste

### 4.1. Defender for Containers

La Azure Retail Prices API se consultó el **2026-12-14** para `productName eq 'Microsoft Defender for Containers'` y `armRegionName eq 'westeurope'`. Son precios minoristas en USD, sin impuestos; no son una factura. La consulta reproducible es:

```bash
curl -sG 'https://prices.azure.com/api/retail/prices' \
  --data-urlencode "\$filter=productName eq 'Microsoft Defender for Containers' and armRegionName eq 'westeurope'" \
  --data-urlencode '$top=200'
```

Los medidores devueltos para `westeurope` son:

| Medidor | Precio observado | Equivalente | Nota |
|---|---:|---:|---|
| `Standard vCore vCore Pack` | 0,00941 USD por vCore/hora | 6,87 USD por vCore y 730 h; 1,58 USD por vCore y 168 h | Se factura mientras el plan está activo sobre los vCores descubiertos |
| `Standard Images` | 0,29 USD por unidad | — | La página de precios indica 20 evaluaciones de vulnerabilidad gratuitas al mes por vCore facturado; el exceso se cobra por imagen/*digest*. La aplicación exacta al ACR Basic de este laboratorio está por confirmar en factura |
| `Standard Trial vCore vCore Pack` | 0,00 USD | — | Existe un medidor de prueba a coste cero; no se asume elegibilidad ni duración |
| `Standard Trial Images` | 0,00 USD | — | Igual que el anterior; no se usa para la estimación |

No se ha verificado un medidor fijo mensual de suscripción para Containers. La estimación se hace con los medidores por vCore y por imágenes; no se inventa una cuota mínima.

Fórmula de estimación:

```text
coste_ventana = vCores_facturados * 0,00941 * horas_plan_activo
              + evaluaciones_extra * 0,29
              + coste_AKS_y_ACR_de_la_ventana
```

Ejemplo solo para la capa de Defender, con 7 días y un vCore facturado:

```text
1 * 0,00941 * 168 = 1,58 USD
```

Si el medidor cobra dos vCores, el mismo cálculo da `3,16 USD` por 168 horas. El número de vCores facturados no se confirma desde el precio: depende de los nodos y de lo que el medidor considere protegido. Compruébalo en la factura antes de extrapolar.

### 4.2. Clúster y registro de referencia

El coste del clúster y del ACR está desglosado en [`aks-acr.md`](aks-acr.md) §3; aquí solo se suma el plan de Defender for Containers. Esa estimación no incluye disco, balanceador, IP pública, salida a Internet ni impuestos.

Fórmula combinada de la ventana:

```text
coste_total = coste_AKS_ACR(aks-acr.md §3)
             + vCores_facturados * 0,00941 * horas_plan_activo
             + evaluaciones_extra * 0,29
```

**Aviso de presupuesto:** el plan es de suscripción y sigue activo hasta que se desactiva; borrar el grupo de recursos no lo apaga. Con un nodo de dos vCPU, la capa de Defender puede ser de unos 3,16 USD por 7 días, pero el clúster y el ACR son la parte mayor. Deja la ventana corta, anota la fecha de destrucción y comprueba la factura del día antes de ampliarla.

## 5. Despliegue, prueba y limpieza

Nada de esta sección se ha ejecutado. Sustituye `<...>` por valores reales, no subas parámetros con identificadores reales y mantén el grupo temporal con etiquetas `lab`, `owner` y `expires`.

### 5.1. Antes de activar el plan

1. Despliega AKS y ACR siguiendo [`aks-acr.md`](aks-acr.md) §4 y confirma sus salidas `acrName`, `acrLoginServer`, `aksName` y `aksResourceGroup`.
2. Anota el estado inicial del plan y del autoaprovisionamiento. Si el plan ya estaba activo, no lo cambies sin autorización y no lo desactives al final:

```bash
export RG=rg-ecomlab-aks
export AKS_NAME=<aksName>
export ACR_NAME=<acrName>

az security pricing show --name Containers --output json
az security auto-provisioning-setting list --output table
az aks show \
  --name "$AKS_NAME" \
  --resource-group "$RG" \
  --query '{state:provisioningState, oidc:oidcIssuerProfile.issuerUrl, tier:sku.tier}' \
  --output json
```

3. Confirma que el emisor OIDC no está vacío y que existe una alerta de presupuesto. El clúster de este laboratorio lo declara, pero la comprobación es obligatoria antes del despliegue manual del sensor.

### 5.2. Activar el plan y los componentes

La vía principal es el portal, con los pasos documentados:

1. **Microsoft Defender for Cloud > Environment settings**.
2. Selecciona la suscripción del clúster.
3. En la fila **Containers**, pon el estado en **On**.
4. Abre **Settings** en esa fila y revisa los componentes: sensor, Azure Policy, acceso a la API de Kubernetes, acceso al registro, agentless scanning, Security Gating y anti-malware. Activa solo lo que se haya presupuestado y autorizado.
5. Selecciona **Continue** y **Save**.

La CLI documentada para activar el plan es:

```bash
az security pricing create \
  --name Containers \
  --tier Standard

az security pricing show --name Containers --output json
```

En la salida de `show` debe aparecer el tier `Standard`. La configuración fina de componentes se hace en **Settings** del plan; no se ha probado aquí una línea de `--extensions` para todos los componentes y no se presenta como verificada. Si el plan ya estaba activo, este comando no debe usarse para cambiar el estado sin revisar antes la configuración existente.

### 5.3. Verificar el despliegue

El autoaprovisionamiento puede tardar horas. No interpretes un primer `false` como fallo definitivo. Comprueba el sensor, Azure Policy y los pods:

```bash
# El sensor debe estar habilitado en AKS
az aks show \
  --name "$AKS_NAME" \
  --resource-group "$RG" \
  --query "securityProfile.defender.securityMonitoring.enabled" \
  --output tsv

# Azure Policy, si se activó ese componente
az aks show \
  --name "$AKS_NAME" \
  --resource-group "$RG" \
  --query "addonProfiles.azurepolicy" \
  --output json

# Pods del sensor en AKS
kubectl get pods -n kube-system -l app=defender

# Ajustes de autoaprovisionamiento, solo lectura
az security auto-provisioning-setting list --output table
```

El sensor está listo cuando la consulta devuelve `true` y los pods están en `Running`. Azure Policy está listo cuando el perfil muestra `enabled: true`. Si el autoaprovisionamiento no desplegó el sensor y el clúster tiene OIDC, el camino manual documentado es:

```bash
az aks update \
  --resource-group "$RG" \
  --name "$AKS_NAME" \
  --enable-defender

az aks enable-addons \
  --addons azure-policy \
  --name "$AKS_NAME" \
  --resource-group "$RG"
```

El primer comando exige el emisor OIDC y permisos suficientes; el segundo solo si se quiere Azure Policy. No se han ejecutado. Si el sensor ya está desplegado, no repitas el comando.

Criterios de aceptación:

- El plan muestra `Standard` y el estado inicial quedó registrado.
- El emisor OIDC del clúster no está vacío y el sensor muestra `true`.
- Los pods del sensor están `Running`; si se activó Azure Policy, el addon está habilitado.
- La consulta de alertas responde sin error. Si se simula, se registra el escenario, la espera y la alerta observada.
- La limpieza desactiva el plan solo si lo activó este runbook, retira los componentes del clúster si se van a mantener los recursos y borra el grupo de recursos al final.

### 5.4. Prueba de alerta

Solo con un clúster dedicado y autorización. Usa el simulador documentado en §3, no un ataque manual. Después de cada escenario, guarda la fecha, el namespace, los recursos creados y la alerta; limpia los recursos de prueba según el README. Si no hay alerta tras una hora, registra «sin alerta observada», revisa primero que el sensor esté desplegado y que la conectividad de salida funcione, y no lo cuentes como PASS.

La validación del escaneo de imágenes no requiere una imagen vulnerable nueva: si la API ya tiene su imagen en ACR, revisa los hallazgos de esa imagen en el inventario del plan. La ausencia de hallazgos no demuestra que el escaneo funcione; la presencia de un hallazgo con la imagen y el *digest* correctos sí es evidencia.

### 5.5. Limpieza y vuelta atrás

El orden importa: primero se apaga la capa de detección y se retiran los componentes que se añadieron; después se borra el clúster y el registro.

1. Desactiva el plan solo si lo activó este runbook. La alternativa de portal es **Defender for Cloud > Environment settings > suscripción > Containers > Off > Save**:

```bash
az security pricing create --name Containers --tier Free
az security pricing show --name Containers --output json
```

2. Retira el perfil de Defender del clúster si se añadió y el clúster no se va a borrar inmediatamente. Desactiva Azure Policy si lo habilitó este runbook:

```bash
az aks update \
  --resource-group "$RG" \
  --name "$AKS_NAME" \
  --disable-defender

az aks disable-addons \
  --addons azure-policy \
  --name "$AKS_NAME" \
  --resource-group "$RG"
```

3. Verifica que no quedan pods de Defender ni el addon activo:

```bash
kubectl get pods -A | grep defender
az aks show \
  --name "$AKS_NAME" \
  --resource-group "$RG" \
  --query "securityProfile.defender.securityMonitoring.enabled" \
  --output tsv
```

4. Borra el grupo de recursos siguiendo [`aks-acr.md`](aks-acr.md) §6. AKS crea su propio grupo `MC_*`; comprueba que desaparece y no borres el de otro clúster:

```bash
az group delete --name "$RG" --yes
az group exists --name "$RG"
az group list --query "[?starts_with(name, 'MC_')].name" --output tsv
```

5. Si se usó el simulador, elimina los recursos de prueba que el README indique antes de dar por cerrada la ventana. Si el escenario creó un namespace, bórralo solo después de guardar la evidencia.

6. Limpia variables y el contexto de Kubernetes:

```bash
rm -f /tmp/aks.json /tmp/aks.parameters.json
kubectl config delete-context "$AKS_NAME" 2>/dev/null || true
kubectl config delete-cluster "$AKS_NAME" 2>/dev/null || true
unset RG AKS_NAME ACR_NAME ACR_LOGIN_SERVER
```

Desactivar el plan no desinstala los componentes ya desplegados en un clúster que siga existiendo. Si el clúster se conserva, el paso 2 es obligatorio; si se borra el grupo, los componentes desaparecen con él. No hay datos persistentes que conservar en esta capa. El ACR y el clúster se rigen por la limpieza de `aks-acr.md`; no tienen el borrado lógico de 48 horas de API Management.

## 6. Validación estática ejecutada el 2026-12-14

Sin Azure, sin desplegar AKS/ACR y sin activar el plan. Para este runbook solo se ejecutaron comprobaciones documentales, no `bicep build`, PSRule, despliegue ni consultas a Azure:

```bash
python3 - <<'PY'
from pathlib import Path
import re

for f in [Path('docs/runbooks/defender-for-apis.md'),
          Path('docs/runbooks/defender-for-containers.md')]:
    t = f.read_text(encoding='utf-8')
    lines = t.splitlines()
    trailing = [i + 1 for i, line in enumerate(lines)
                if line.rstrip(' \t') != line]
    links = re.findall(r'\[[^\]]+\]\(([^)]+)\)', t)
    local = [link for link in links
             if not re.match(r'^(https?:|mailto:|#)', link)]
    missing = []
    for link in local:
        target = (f.parent / link.split('#')[0]).resolve()
        if not target.exists():
            missing.append(link)
    print(f'{f}: lineas={len(lines)} espacios_finales={trailing or 0} '
          f'enlaces_locales={len(local)} enlaces_rotos={missing or 0}')
PY

# Comprobación de los dos documentos contra /dev/null:
git diff --no-index --check /dev/null docs/runbooks/defender-for-apis.md
git diff --no-index --check /dev/null docs/runbooks/defender-for-containers.md
```

Resultados observados:

| Comprobación | Resultado observado |
|---|---|
| Script ad hoc de espacios finales | `defender-for-apis.md`: 321 líneas, 0 espacios finales. `defender-for-containers.md`: 388 líneas, 0 espacios finales. |
| `git diff --no-index --check /dev/null` | Sin avisos de espacio en blanco en ninguno de los dos archivos; el código de salida 1 es el esperado al comparar con `/dev/null`. |
| Enlaces relativos | `defender-for-apis.md`: 14 enlaces locales, 0 rotos. `defender-for-containers.md`: 17 enlaces locales, 0 rotos. Resuelven, entre otros, `aks-acr.md`, `../../infra/aks.bicep`, `../plataforma-gratis-y-pago.md`, `../threat-model-appsec.md` y `defender-for-apis.md`. |
| Coherencia de nombres citados | `infra/aks.bicep`, `docs/runbooks/aks-acr.md`, `defender-for-apis.md`, `plataforma-gratis-y-pago.md` y `threat-model-appsec.md` coinciden con archivos o rutas del repositorio. |
| Cabecera y estado | Los dos documentos declaran «Runbook preparado (validación estática; sin desplegar)» y separan lo ejecutado de lo diseñado. |

No se ejecutó `az security pricing`, `az security alert`, `az aks update`, `kubectl`, el simulador de alertas ni ninguna llamada a Azure. La sintaxis de los comandos de plan, alertas, sensor y política se contrastó con Microsoft Learn, pero no se probó contra una suscripción. El estado real de este runbook es **Runbook preparado**; el plan, el sensor, el escaneo y las alertas son **Diseño** hasta que se ejecute una ventana autorizada.

## 7. Riesgos y límites conocidos

- **Sin despliegue ni alertas reales.** El clúster, el ACR y el plan no están desplegados por este runbook. No se ha comprobado el autoaprovisionamiento, la conectividad del sensor, el escaneo de una imagen ni la generación de una alerta.
- **El plan es de suscripción.** Activar Containers cambia la cobertura y la factura de todos los clústeres y recursos de contenedor descubiertos en la suscripción, no solo de `rg-ecomlab-aks`. Si ya estaba activo, no debe apagarse al cerrar este laboratorio.
- **Desactivar no desinstala.** El plan y el autoaprovisionamiento dejan de desplegar componentes futuros, pero el sensor y Azure Policy ya instalados siguen en el clúster hasta retirarlos. La limpieza de `aks-acr.md` no sustituye a `--disable-defender` si el clúster se conserva.
- **Precio de referencia, no factura.** Los importes salen de la Retail Prices API del 2026-12-14, en USD y sin impuestos. No incluyen descuentos, reservas, impuestos, disco, salida ni otros recursos de AKS. El medidor `Standard Images` y las 20 evaluaciones gratuitas por vCore/mes necesitan confirmación en la factura del ACR Basic.
- **vCores facturados.** La estimación usa un vCore; el clúster del laboratorio puede declarar más. El número facturado depende del medidor y de los nodos, y no se ha validado contra una factura.
- **Cobertura condicionada por componentes.** Sin sensor no hay alertas de ejecución; sin Azure Policy no hay evaluación de postura; sin acceso al registro no hay escaneo de imágenes. El plan `Standard` por sí solo no garantiza las tres cosas.
- **Latencia y línea base.** El sensor puede tardar horas en desplegarse y algunas alertas hasta una hora en aparecer. Un clúster nuevo puede no tener suficiente histórico para algunas detecciones.
- **Simulador.** El simulador de Microsoft despliega recursos de prueba y no debe ejecutarse en un clúster compartido o de producción. No se ha ejecutado; sus escenarios y su limpieza dependen del README oficial.
- **Red y exposición.** `infra/aks.bicep` deja el API server público, el ACR con acceso público y sin clúster privado; Defender for Containers no corrige esa exposición. La integración no requiere entrada al clúster, pero sí salida al endpoint de Defender si el egreso está restringido.
- **Sin observabilidad central.** La plantilla no envía logs a Log Analytics ni configura diagnostic settings. La investigación depende de Defender, de `kubectl` y de los logs que exponga la aplicación; la exportación a SIEM queda fuera de alcance.
- **Modelo de amenazas incompleto para el clúster.** [`threat-model-appsec.md`](../threat-model-appsec.md) cubre la API y sus activos, no el plano de Kubernetes, la cadena de imágenes ni el abuso de identidades del clúster. Ese modelado sigue pendiente.
- **Prueba de escaneo no concluyente.** La ausencia de hallazgos en la imagen publicada puede significar que no hay vulnerabilidades, que el escaneo no está listo o que el registro no es accesible; hay que distinguir las tres cosas antes de afirmar que el escaneo funciona.
