using System.ComponentModel;
using System.Security.Claims;
using EcommerceApi.Application.Orders;
using EcommerceApi.Application.Products;
using ModelContextProtocol.Server;

namespace EcommerceApi.Mcp;

/// <summary>
/// Read-only MCP surface. Both tools reuse the application read models and the
/// same ownership rule as the REST API; no command handler is registered here,
/// so a client cannot create or mutate data through this endpoint.
/// </summary>
[McpServerToolType]
public sealed class CatalogTools
{
    [McpServerTool(Name = "listar_productos")]
    [Description("Lista el catálogo de productos con identificador, nombre, precio y existencias.")]
    public static Task<IReadOnlyList<ProductView>> ListarProductos(
        IGetProductsHandler getProducts,
        CancellationToken cancellationToken) =>
        getProducts.HandleAsync(cancellationToken);

    [McpServerTool(Name = "consultar_pedido")]
    [Description("Consulta un pedido del usuario autenticado. Los pedidos de otros usuarios no se revelan.")]
    public static async Task<ConsultarPedidoResult> ConsultarPedido(
        [Description("Identificador del pedido.")] int id,
        ClaimsPrincipal user,
        IGetOrderByIdHandler getOrderById,
        CancellationToken cancellationToken)
    {
        var order = await getOrderById.HandleAsync(id, CurrentUserId(user), cancellationToken);

        return order is null
            ? new ConsultarPedidoResult(false, null, null, null, [])
            : new ConsultarPedidoResult(
                true,
                order.Id,
                order.CreatedAt,
                order.Total,
                order.ProductIds);
    }

    private static string CurrentUserId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.FindFirstValue("oid")
        ?? user.FindFirstValue("sub")
        ?? throw new InvalidOperationException("The authenticated principal has no stable user identifier.");
}

/// <summary>
/// Flat answer for <c>consultar_pedido</c>. <see cref="Encontrado"/> is false
/// both for a missing order and for one owned by another user.
/// </summary>
public sealed record ConsultarPedidoResult(
    bool Encontrado,
    int? Id,
    DateTime? CreadoEn,
    decimal? Total,
    IReadOnlyList<int> Productos);
