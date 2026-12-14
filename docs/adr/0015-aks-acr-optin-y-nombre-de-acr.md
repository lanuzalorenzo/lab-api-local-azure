# 0015 — AKS y ACR opt-in y nombre de ACR sin guiones

- **Estado:** Aceptada
- **Fecha:** 2026-12-14
- **Sustituye a:** —
- **Relacionada con:** [ADR-0011](0011-nombres-de-recurso-caf.md), [ADR-0012](0012-despliegue-por-capas-de-coste.md) y [ADR-0014](0014-apim-optin-sku-developer.md)

## Contexto

La capa gratuita de `infra/main.bicep` despliega solo red y deja fuera los servicios que facturan. El laboratorio necesita demostrar un clúster de Kubernetes y un registro de imágenes sin convertir el despliegue por defecto en una capa de pago. Además, Azure Container Registry exige un nombre alfanumérico, sin guiones, y la convención CAF de `resourceName` los usa como separadores.

## Decisión

AKS y ACR viven en una plantilla opt-in separada, `infra/aks.bicep`, que no importa `main.bicep`. El despliegue por defecto mantiene coste cero y la plantilla se despliega solo con presupuesto y autorización explícita.

La función `resourceName` de esa plantilla omite los separadores cuando el tipo es `cr`. La comprobación de nombres sigue exigiendo que `names.acr` llame a `resourceName`; el cambio afecta al formato de un tipo, no a la regla general. El nombre de AKS conserva los guiones.

La plantilla usa ACR Basic con administrador deshabilitado y AKS tier `Free` con un nodo de sistema `Standard_B2s`; no integra la VNet de `main.bicep`, no instala Ingress ni Azure Policy y no activa Defender for Containers. El coste medido y los pasos de prueba y limpieza están en [`docs/runbooks/aks-acr.md`](../runbooks/aks-acr.md).

## Alternativas descartadas

- **Añadir AKS y ACR a `main.bicep` detrás de un parámetro:** duplica la superficie de la plantilla principal y vuelve a mezclar la capa gratuita con servicios que facturan.
- **Escribir el nombre del ACR a mano:** rompe la regla de nombres del repositorio y oculta la dependencia de la convención CAF.
- **Usar Standard o Premium desde el principio:** añade coste y funciones que el laboratorio no necesita para demostrar el flujo.

## Consecuencias

- El CI compila y escanea `infra/aks.bicep` junto con las demás plantillas; el despliegue sigue siendo manual y opt-in.
- `scripts/check-infra-names.py` no necesita una excepción nueva para el ACR: el nombre sigue saliendo de `resourceName`.
- La validación estática no sustituye a un despliegue real: cuotas, nodos, coste de salida, balanceador y grupos `MC_*` quedan pendientes de una ventana autorizada.

## Evidencia

`bicep build infra/aks.bicep`, `bicep lint`, `python3 scripts/check-infra-names.py infra` y Trivy config sobre el ARM compilado, ejecutados el 2026-12-14. Sin desplegar en Azure.

## Criterio para revisarla

Se revisa si AKS/ACR se integran en `main.bicep`, si el registro exige un nombre con otra regla, si cambia la convención CAF o si `check-infra-names.py` deja de aceptar el formato alfanumérico del tipo `cr`. También al desplegar de verdad y medir cuotas, nodos y coste de salida.
