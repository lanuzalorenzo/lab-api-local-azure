# Microsoft Entra ID: registro y configuración de la API

Para que la API sepa quién llama no basta con recibir una credencial: hay que comprobar que la emitió el directorio de la organización y que sirve para esta API y no para otra. Es la diferencia entre aceptar un carné y comprobar que es auténtico, que no ha caducado y que es de este club. Este documento reúne el registro de la aplicación en Entra ID, la configuración que la API lee y lo que queda sin implementar.

Los valores sensibles no se guardan en el repositorio: usa `appsettings.Development.json` (ignorado por Git), user-secrets o variables de entorno. Las pruebas con tokens reales están en [`azure-ad-tests.md`](azure-ad-tests.md).

## 1. Conceptos clave

| Término | Qué es |
|---|---|
| **Tenant ID** | Identificador del directorio de Entra ID, el espacio donde viven las cuentas y las aplicaciones |
| **Client ID** | Identificador público del registro de la API en ese directorio |
| **Audience** | Application ID URI, por ejemplo `api://<client-id>` |
| **Authority** | `https://login.microsoftonline.com/<tenant-id>/v2.0` |
| **Scope** | Permiso granular de usuario o aplicación delegada; viaja en el claim `scp` separado por espacios y la API exige el nombre exacto |
| **Rol de aplicación** | Permiso de aplicación que viaja en el claim `roles`; la API acepta el mismo nombre que el scope para tokens `client_credentials` |
| **JWT** | Token firmado; los *claims* son los datos que lleva dentro (`iss`, `aud`, `exp`, `oid`/`sub`, `scp`, `roles`) |

## 2. Registro de la aplicación

Registrar la API es darle una identidad propia en el directorio: un nombre, una dirección y una lista de permisos. Los pasos son de portal; no significa que ya se hayan ejecutado.

### 2.1. Crear el registro

1. Abre <https://portal.azure.com> y entra en **Microsoft Entra ID**.
2. Abre **App registrations** y selecciona **New registration**.
3. Nombre: `EcommerceApi`.
4. Tipo de cuenta: *Accounts in this organizational directory only*.
5. Redirect URI: vacío; una API no lo necesita.

Al terminar, **Overview** muestra el **Tenant ID** (Directory ID) y el **Client ID** (Application ID).

### 2.2. Exponer la API

1. Ve a **Expose an API**.
2. En *Application ID URI*, selecciona **Set**. Azure propone `api://<client-id>`; puedes usar algo legible como `api://ecommerce-api`.
3. En *Scopes defined by this API*, crea los permisos que use la API:

| Scope | Para qué |
|---|---|
| `catalog.read` | Leer catálogo (`GET /api/products`, `GET /api/products/{id}`) |
| `catalog.write` | Crear productos (`POST /api/products`) |
| `orders.read` | Leer pedidos y consumir SSE (`GET /api/orders`, `GET /api/orders/{id}`, `GET /api/pedidos/{id}/eventos`) |
| `orders.write` | Crear pedidos (`POST /api/orders`) |
| `mcp.read` | Invocar las tools de solo lectura de `/mcp` |

Los scopes resultantes tienen la forma `api://ecommerce-api/catalog.read`. La API exige el nombre exacto en `scp` para tokens delegados o como rol en `roles` para tokens de aplicación; sin el permiso correspondiente responde `403` y no hay implicación entre permisos (por ejemplo, `orders.write` no permite leer pedidos).

Para conceder permisos a un cliente con `client_credentials`, crea en **App roles** roles con *Value* igual al permiso (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`), *Allowed member types* **Applications**, y asígnalos solo a los clientes que deban usarlos.

### 2.3. Aplicaciones cliente

Para una aplicación confidencial (servicio o script):

1. Registra la aplicación cliente.
2. En **API permissions**, añade **My APIs** → `EcommerceApi` y los scopes necesarios.
3. Concede **Admin consent** si procede.
4. Crea el secreto en **Certificates & secrets**. El valor solo se muestra una vez: guárdalo en Key Vault o en una variable de entorno.

Para una aplicación frontend (cliente público), configura los **Redirect URIs** y añade los permisos; el flujo interactivo con PKCE lo ejecuta el cliente y este repositorio no lo implementa.

## 3. Configuración en la API

`EcommerceApi/Configuration/AzureAdOptions.cs` enlaza la sección `AzureAd`:

```json
{
  "AzureAd": {
    "TenantId": "<tenant-id>",
    "ClientId": "<api-client-id>",
    "Audience": "api://<api-client-id>",
    "Authority": "https://login.microsoftonline.com/<tenant-id>/v2.0"
  }
}
```

`appsettings.json` solo contiene placeholders (`YOUR_TENANT_ID`, `YOUR_API_CLIENT_ID`). La API arranca con ellos, pero registra una advertencia y no valida tokens reales hasta que se configure un tenant.

La validación la registra el paquete `LL.Security`; el host aporta emisor y audiencia y fija la allowlist de algoritmos:

```csharp
builder.Services.AddHardenedJwtBearer(options =>
{
    options.Authority = azureAdOptions.Authority;
    options.Audience = azureAdOptions.Audience;
});
// LL.Security 0.4.0 no expone ValidAlgorithms en HardenedJwtBearerOptions.
builder.Services.PostConfigure<JwtBearerOptions>(
    JwtBearerDefaults.AuthenticationScheme,
    options =>
    {
        var validation = options.TokenValidationParameters;
        validation.ValidAlgorithms = [SecurityAlgorithms.RsaSha256];
        validation.RequireSignedTokens = true;
        validation.ValidateIssuerSigningKey = true;
        validation.ValidateIssuer = true;
        validation.ValidateAudience = true;
        validation.ValidateLifetime = true;
    });
builder.Services.AddPermissionPolicies(options => options.ClaimType = ClaimTypes.Role);
builder.Services.AddApiScopePolicies();
```

El paquete activa firma, emisor, audiencia y vigencia, y falla al arrancar si el emisor no es una URL absoluta o la audiencia está vacía. El `PostConfigure` fija explícitamente `RS256` como único algoritmo aceptado: rechaza `alg:none`, HS256 y un `alg` manipulado, además de mantener activas las validaciones de firma, emisor, audiencia y vigencia.

La firma se comprueba con las claves públicas (JWKS) del documento de metadatos de la autoridad configurada.

En el entorno `Testing`, `TestingJwt:PublicKeyPem` sustituye solo la fuente de clave: desactiva la descarga de metadatos, importa la clave pública RSA efímera y la asigna a `TokenValidationParameters`, manteniendo activas la allowlist `RS256`, firma, emisor, audiencia y vigencia. El bloque está condicionado a `builder.Environment.IsEnvironment("Testing")`; la prueba `Production_IgnoresTestingJwtKeyOverride` confirma que en `Production` la variable se ignora y la autoridad sigue configurada. El DAST autenticado usa esta vía para arrancar la API en `Testing` sin tenant ni red.

La suite `tests/EcommerceApi.Tests/JwtBearerTests.cs` se ejecuta en local contra el mismo pipeline de `JwtBearer` con un emisor RSA local de clave generada para RS256 y el `LocalJwtIssuer` de `LL.Security` para el caso HS256 rechazado; la suite JWT previa a este lote se ejecutó en CI el 2026-12-23 (run [51314683746](https://github.com/lanuzalorenzo/lab-api-local-azure/actions/runs/51314683746)) y valida firma, emisor, audiencia y vigencia. La allowlist `RS256`, el rechazo de `alg:none`, HS256 y `alg` manipulado, y la matriz de scopes/roles en `scp` o `roles` se añadieron después y solo se han ejecutado en local, sin depender de la red ni de JWKS; ese lote está pendiente de CI. Esa prueba no sustituye la validación contra Entra ID ni la descarga de JWKS; para el tenant real está [`azure-ad-tests.md`](azure-ad-tests.md).

Orden del pipeline:

```csharp
app.UseSecurityHeaders();
app.UseApiProblemDetails();
app.UseApiTransportSecurity(app.Environment);  // HTTPS y HSTS; se salta en Testing
app.UseCors("ApiCors");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapApiHealthChecks();
```

`UseAuthentication()` va antes de `UseAuthorization()`. `UseCors()` va antes de autenticación para que las respuestas de preflight no exijan token.

## 4. CORS, límites y autorización por usuario

La política `ApiCors` es denegatoria por defecto: con `Cors:AllowedOrigins` vacío se rechaza cualquier origen cruzado y no se usa `AllowAnyOrigin()`. Para un frontend local:

```json
{
  "Cors": {
    "AllowedOrigins": [ "http://localhost:5173" ]
  }
}
```

El límite global es de 120 peticiones por minuto y por IP; las escrituras admiten 16 KB de cuerpo y el exceso responde `429` o `413`. El contrato completo y la tabla de límites están en [`api.md`](api.md#7-límites-operativos).

`OrdersController` obtiene la identidad de `ClaimTypes.NameIdentifier`, `oid` o `sub`, y filtra los pedidos por `UserId`. Un pedido de otro usuario devuelve `404` para no revelar su existencia. La matriz de permisos exige el nombre exacto en `scp` o `roles`: `catalog.read` en lecturas de catálogo, `catalog.write` en `POST /api/products`, `orders.read` en pedidos y SSE, `orders.write` en `POST /api/orders` y `mcp.read` en `/mcp`; sin permiso la respuesta es `403`. Esta matriz está probada en local con el pipeline real de `JwtBearer`, pendiente de CI y de validación con un tenant real.

## 5. Buenas prácticas de seguridad

- Rota los secretos cada 6–12 meses y evita la expiración «Never».
- Usa identidad gestionada en App Service, contenedores o máquinas virtuales.
- Nunca guardes secretos en el código; usa Key Vault o variables de entorno.
- Asigna solo los scopes necesarios.
- Exige HTTPS en todos los endpoints.
- Valida firma, emisor, audiencia y expiración en el servidor, no en el cliente.

## 6. Errores comunes

| Síntoma | Causa probable | Comprobación |
|---|---|---|
| `401` en todos los endpoints | Authority o audience incorrectos | Revisa `AzureAd` y el claim `aud` |
| `401` con token válido | Token de otro tenant o de otra API | Verifica `tid`, `iss` y `aud` |
| `403` | Falta el scope o rol exigido por el endpoint (`catalog.read`, `catalog.write`, `orders.read`, `orders.write` o `mcp.read`) | Revisa el claim `scp` o `roles` del token y la asignación del permiso |
| CORS bloqueado | Origen no incluido en la allowlist | Añade el origen exacto en `Cors:AllowedOrigins` |
| `429` | Límite de peticiones | Espera la ventana de un minuto |
| `invalid_client` | Client ID incorrecto | Verifica el Application ID |
| `invalid_scope` | Scope no registrado | Revisa *Expose an API* |
| `unauthorized_client` | Cliente sin permisos | Añade API permissions |
| `AADSTS50001` | Tenant no encontrado | Revisa el Tenant ID |
| `AADSTS70001` | Aplicación no encontrada | Revisa el Application ID URI |

## 7. Checklist

- [ ] Application ID URI configurado.
- [ ] Scopes y roles de aplicación creados para la matriz que use la API (`catalog.read`, `catalog.write`, `orders.read`, `orders.write`, `mcp.read`).
- [ ] Aplicación cliente registrada y con permisos.
- [ ] Admin consent concedido si procede.
- [ ] Client secret guardado fuera del repositorio.
- [ ] HTTPS habilitado.
- [ ] Validación completa de tokens en `Program.cs`.
- [ ] Plan de rotación de secretos activo.

## 8. Verificación con tokens

Las pruebas con tokens reales, la comprobación de BOLA con dos identidades y los errores de Entra ID están en [`azure-ad-tests.md`](azure-ad-tests.md).
