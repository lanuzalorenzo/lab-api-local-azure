namespace EcommerceApi.Authorization;

/// <summary>
/// OAuth 2.0 scopes accepted by the API. Entra ID access tokens carry them in the
/// space-delimited <c>scp</c> claim; app-only tokens carry the equivalent
/// permissions in <c>roles</c>, which the policy accepts with the same name.
/// </summary>
public static class ApiScopes
{
    /// <summary>Allows reading products through <c>GET /api/products</c> and <c>GET /api/products/{id}</c>.</summary>
    public const string CatalogRead = "catalog.read";

    /// <summary>Allows creating products through <c>POST /api/products</c>.</summary>
    public const string CatalogWrite = "catalog.write";

    /// <summary>Allows reading orders through <c>GET /api/orders</c>, <c>GET /api/orders/{id}</c> and their SSE stream.</summary>
    public const string OrdersRead = "orders.read";

    /// <summary>Allows creating orders through <c>POST /api/orders</c>.</summary>
    public const string OrdersWrite = "orders.write";

    /// <summary>Allows calling the read-only MCP surface at <c>/mcp</c>.</summary>
    public const string McpRead = "mcp.read";
}
