using System.Security.Claims;

namespace EcommerceApi.Identity;

/// <summary>
/// Stable caller identity shared by controllers, MCP tools and the audit log.
/// Entra ID access tokens expose the object identifier as oid/sub;
/// ASP.NET Core maps sub to NameIdentifier by default.
/// </summary>
public static class ClaimsPrincipalExtensions
{
    public const string ObjectIdClaimType = "oid";
    public const string SubjectClaimType = "sub";

    public static string? FindStableUserId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return FirstNonEmpty(principal, ClaimTypes.NameIdentifier)
            ?? FirstNonEmpty(principal, ObjectIdClaimType)
            ?? FirstNonEmpty(principal, SubjectClaimType);
    }

    public static string GetStableUserId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return principal.FindStableUserId()
            ?? throw new InvalidOperationException(
                "The authenticated principal has no stable user identifier.");
    }

    private static string? FirstNonEmpty(ClaimsPrincipal principal, string claimType)
    {
        foreach (var claim in principal.FindAll(claimType))
        {
            if (!string.IsNullOrWhiteSpace(claim.Value))
            {
                return claim.Value;
            }
        }

        return null;
    }
}
