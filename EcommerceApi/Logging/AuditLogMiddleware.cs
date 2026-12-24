using System.Diagnostics;
using System.Text;
using EcommerceApi.Identity;

namespace EcommerceApi.Logging;

/// <summary>
/// Writes one parseable audit line per HTTP request that reaches authentication
/// and authorization, using the final response status after any exception
/// handler finishes. The line carries identity, method, path and status only;
/// headers, query strings, bodies and tokens are never logged.
/// </summary>
public sealed class AuditLogMiddleware
{
    private const int MaxFieldLength = 128;
    private readonly RequestDelegate _next;
    private readonly ILogger<AuditLogMiddleware> _logger;

    public AuditLogMiddleware(RequestDelegate next, ILogger<AuditLogMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public Task InvokeAsync(HttpContext context)
    {
        var user = ResolveUser(context.User);
        var method = Sanitize(context.Request.Method, "desconocido");
        var path = Sanitize(context.Request.Path.Value ?? "/", "desconocido");
        var traceId = Sanitize(
            Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier,
            "desconocido");

        context.Response.OnCompleted(() =>
        {
            _logger.LogInformation(
                "AUDIT method={Method} path={Path} status={Status} user={User} traceId={TraceId}",
                method,
                path,
                context.Response.StatusCode,
                user,
                traceId);
            return Task.CompletedTask;
        });

        return _next(context);
    }

    private static string ResolveUser(System.Security.Claims.ClaimsPrincipal? principal)
    {
        var identifier = principal?.FindStableUserId();
        if (!string.IsNullOrWhiteSpace(identifier))
        {
            return Sanitize(identifier, "desconocido");
        }

        return principal?.Identity?.IsAuthenticated == true ? "desconocido" : "anonimo";
    }

    private static string Sanitize(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxFieldLength));
        foreach (var character in value)
        {
            if (builder.Length >= MaxFieldLength)
            {
                break;
            }

            builder.Append(char.IsControl(character) || char.IsWhiteSpace(character)
                ? '_'
                : character);
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }
}
