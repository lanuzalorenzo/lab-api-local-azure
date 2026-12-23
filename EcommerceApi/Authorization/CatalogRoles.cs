namespace EcommerceApi.Authorization;

/// <summary>
/// Application role values issued by Entra ID in the roles claim and mapped to
/// the role claim type by the JWT bearer handler.
/// </summary>
public static class CatalogRoles
{
    /// <summary>Allows creating products through <c>POST /api/products</c>.</summary>
    public const string Write = "catalog.write";
}
