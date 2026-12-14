# 0016 — Sentinel opt-in con workspace y tope diario de ingesta

- **Estado:** Aceptada
- **Fecha:** 2026-12-14
- **Sustituye a:** —
- **Relacionada con:** [ADR-0012](0012-despliegue-por-capas-de-coste.md) y [ADR-0014](0014-apim-optin-sku-developer.md)

## Contexto

Microsoft Sentinel y Log Analytics facturan por volumen ingerido y por análisis. La plantilla principal no debe encender una capa de SIEM por defecto ni dejar el gasto sin límite cuando se prueba. La inscripción de Sentinel no se puede declarar hoy con un nombre derivado de `names`: Azure fija el recurso `Microsoft.SecurityInsights/onboardingStates/default`, y `scripts/check-infra-names.py` rechaza nombres literales.

## Decisión

Sentinel vive en una plantilla opt-in separada, `infra/sentinel.bicep`, que solo crea el workspace de Log Analytics. La plantilla fija SKU `PerGB2018`, retención de 30 días, permisos de datos por recurso y un tope diario de ingesta (`dailyQuotaGb`, 1 GB por defecto). La inscripción de Sentinel y las reglas KQL se ejecutan después, documentadas en [`docs/runbooks/sentinel.md`](../runbooks/sentinel.md), no en la plantilla.

El tope diario acota el volumen, no el precio unitario. El coste conservador medido el 2026-12-14 es 8,58 USD por GB ingerido y analizado (2,99 USD de Log Analytics y 5,59 USD de Sentinel), más la retención adicional.

## Alternativas descartadas

- **Incluir Sentinel en `main.bicep`:** encarece el despliegue por defecto y mezcla la capa gratuita con una factura por uso.
- **Añadir una excepción de nombre para `onboardingStates/default`:** amplía el comprobador para un recurso que aún no se ha probado en Azure; se puede hacer cuando la inscripción se versione y valide.
- **Dejar el workspace sin tope diario:** un diagnóstico mal configurado puede generar una factura sin límite durante la ventana de prueba.

## Consecuencias

- El CI compila y escanea `infra/sentinel.bicep`; el despliegue y la inscripción siguen siendo manuales y opt-in.
- El workspace puede dejar de ingerir al alcanzar el tope; las reglas quedan ciegas hasta el día siguiente. Es un límite deliberado de coste.
- Las reglas KQL del runbook son propuestas sin datos reales; no se presentan como alertas validadas.

## Evidencia

`bicep build infra/sentinel.bicep`, `bicep lint`, `python3 scripts/check-infra-names.py infra` y Trivy config sobre el ARM compilado, ejecutados el 2026-12-14. Sin desplegar en Azure.

## Criterio para revisarla

Se revisa si Sentinel pasa a `main.bicep`, si el tope diario deja de ser suficiente para el volumen real, si cambia el precio de ingesta o análisis, o si se versiona la inscripción `onboardingStates/default` y deja de necesitar el procedimiento manual.
