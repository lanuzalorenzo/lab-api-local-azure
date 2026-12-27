# ADR-0008 — Configuración de compilación y versiones de paquetes en dos archivos raíz

> **Estado:** Aceptada · 2026-11-06 · revisada el 2026-12-27
> **Ámbito:** `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig` y los diez `.csproj` de la solución.
> **Evidencia (revisión del 2026-12-27):** compilación Release con cero avisos y cero errores, 166 pruebas correctas y `dotnet format --verify-no-changes` sobre el árbol de esta rama; el restore se verificó con un feed local temporal porque GitHub Packages devuelve `401` sin token.
> **Relacionada con:** [ADR-0006](0006-imagen-de-contenedor.md), que copia ambos `.props` antes del `restore` de la imagen.

## 1. Contexto

La solución tiene diez proyectos: cinco de la API, cuatro de pruebas y el procesador de Functions. Cada `.csproj` repetía `Nullable`, `ImplicitUsings` y la versión de cada paquete. Esa repetición ya había producido una divergencia real: `xunit.runner.visualstudio` estaba en 2.8.2 en `tests/EcommerceApi.Tests` y en 3.1.5 en los otros tres proyectos de prueba. Además, ningún proyecto auditaba las dependencias transitivas ni convertía un aviso de vulnerabilidad en error de compilación.

`Directory.Build.props` y `Directory.Packages.props` son mecanismos de MSBuild y NuGet, no una imposición de la plataforma. Microsoft documenta el primero para [personalizar la compilación por directorio](https://learn.microsoft.com/visualstudio/msbuild/customize-by-directory) —MSBuild lo importa solo si está en el directorio del proyecto o en uno superior— y el segundo como [gestión central de paquetes](https://learn.microsoft.com/nuget/consume-packages/central-package-management), con plantilla propia (`dotnet new packagesprops`). Son la vía soportada cuando un repositorio tiene varios proyectos que comparten configuración, y evitan que cada archivo sea una copia que se desvía.

## 2. Decisión

1. **`Directory.Build.props` en la raíz** fija la configuración común de compilación:
   - `Nullable` e `ImplicitUsings` activados.
   - `TreatWarningsAsErrors` para que un aviso no llegue a `main`.
   - `NuGetAudit` en modo `all` y `NU1901`–`NU1904` como errores, de modo que una dependencia vulnerable —directa o transitiva— rompa la compilación.
   - `AnalysisLevel` en `latest-recommended` y `EnforceCodeStyleInBuild` en `true`, de modo que los analizadores recomendados y el formato se comprueben en cada compilación.
   - `DebugType=none` y `DebugSymbols=false` en `Release` (añadido el 12 de noviembre de 2026): el artefacto publicado no lleva PDB; las compilaciones `Debug` conservan sus símbolos para depurar.
2. **`Directory.Packages.props` en la raíz** activa `ManagePackageVersionsCentrally` y `CentralPackageTransitivePinningEnabled`. Cada paquete tiene una sola `<PackageVersion>`, también cuando el pin corrige una dependencia transitiva, y los `.csproj` declaran `<PackageReference>` sin `Version`.
   - `LL.Hosting`, `LL.Observabilidad` y `LL.Security` se fijan a su versión exacta: una actualización llega como pull request de Dependabot y pasa por el CI. (Actualizado el 9 de noviembre de 2026: antes el rango era `0.1.*`, y ese rango aplicaba los parches `0.1.x` en el `restore`, sin PR ni revisión.)
   - `xunit.runner.visualstudio` se unifica en 4.0.1, la versión vigente del conjunto de pruebas (actualizada el 27 de diciembre de 2026; el contexto inicial la registraba en 3.1.5).
3. **`TargetFramework` sigue en cada proyecto.** Todos usan `net10.0` hoy, pero dejarlo ahí permite multi-target sin tocar la configuración común.
4. **El análisis y el formato se centralizan.** `AnalysisLevel` queda en `latest-recommended` y `EnforceCodeStyleInBuild` en `true`. Al activarlos apareció `CA1036` en `Money` (implementa `IComparable` y no definía los operadores de comparación); se corrigió el tipo y se añadió una prueba de los operadores (27 de diciembre de 2026).

## 3. Alternativas descartadas

- **Dejar la configuración en cada `.csproj`.** Es lo que había: versiones duplicadas y una divergencia que nadie detectó hasta revisar los archivos. La comodidad de no tener archivos raíz se paga en deriva.
- **Un `.props` compartido importado a mano.** Funciona, pero cada proyecto nuevo puede olvidar el `Import`. El archivo raíz se aplica por convención y no depende de que alguien se acuerde.
- **Un script que reescriba versiones.** Automatiza la edición, no la fuente de verdad: sigue habiendo diez sitios donde el valor puede quedar distinto.
- **Un rango flotante para `LL.*`.** Era la decisión inicial: recibir los parches sin editar el repositorio. Se descartó el 9 de noviembre de 2026 porque el `restore` aplica la versión nueva sin que nadie la revise; con la versión exacta, el cambio es una PR con su CI.

## 4. Consecuencias

- Cambiar una versión es una línea en `Directory.Packages.props` y un `restore`; no hay que recorrer proyectos.
- Una misma ID de paquete usa la misma versión en todo el repositorio. Si un proyecto necesita otra, se justifica con un ADR y se separa en otro `Directory.Packages.props` por solución o repositorio; no se duplica en silencio ni se usa una versión por proyecto.
- El restore necesita acceso al feed que publica `LL.*`. En un clon sin `GH_PACKAGES_TOKEN` con permiso de lectura de paquetes, el restore falla; es una condición del feed privado, no de la configuración central. Con el paquete ya en la caché local se puede verificar con un feed local temporal.
- La auditoría NuGet pasa a formar parte de la compilación: una vulnerabilidad conocida bloquea igual que un error de tipos.
- El publish Release no incluye PDB. Si una herramienta de cobertura o un diagnóstico necesita símbolos, debe usar una compilación `Debug` o pedir los PDB del pipeline, no relajar esta configuración en `Release`.

## 5. Criterio para revisarla

Se revisa si aparece un caso real de dos versiones simultáneas del mismo paquete o si la solución se parte en repositorios con ciclos de vida separados. En esos casos, un `Directory.Packages.props` por solución o la separación en repositorios son las salidas previstas, no volver a la versión por proyecto.
