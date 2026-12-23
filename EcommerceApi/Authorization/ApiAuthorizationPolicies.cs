using System.Security.Claims;

namespace EcommerceApi.Authorization;

/// <summary>
/// Named authorization policies for the API. Each permission requires its exact
/// value in the <c>scp</c> claim (space-delimited scopes) or as an application
/// role in <c>roles</c> (mapped to <see cref="ClaimTypes.Role"/>), so delegated
/// and client-credentials tokens follow the same endpoint matrix.
/// </summary>
public static class ApiAuthorizationPolicies
{
    private static readonly string[] ScopeClaimTypes =
    [
        "scp",
        "scope",
        "http://schemas.microsoft.com/identity/claims/scope"
    ];

    private static readonly string[] RoleClaimTypes =
    [
        ClaimTypes.Role,
        "roles",
        "role"
    ];

    /// <summary>Registers one policy per scope with the same name as the scope.</summary>
    public static void AddApiScopePolicies(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            foreach (var permission in new[]
                     {
                         ApiScopes.CatalogRead,
                         ApiScopes.CatalogWrite,
                         ApiScopes.OrdersRead,
                         ApiScopes.OrdersWrite,
                         ApiScopes.McpRead
                     })
            {
                options.AddPolicy(permission, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                        HasScopeOrRole(context.User, permission)));
            }
        });
    }

    /// <summary>Checks a permission in the scopes claim or as an exact role claim.</summary>
    public static bool HasScopeOrRole(ClaimsPrincipal user, string permission)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        foreach (var claim in user.Claims)
        {
            if (ScopeClaimTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase) &&
                claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Contains(permission, StringComparer.Ordinal))
            {
                return true;
            }

            if (RoleClaimTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase) &&
                string.Equals(claim.Value, permission, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
