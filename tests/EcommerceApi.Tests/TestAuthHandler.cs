using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace EcommerceApi.Tests;

/// <summary>
/// Deterministic authentication scheme for integration tests. Tests select the
/// caller with the X-Test-User header and grant roles and scopes explicitly with
/// X-Test-Role and X-Test-Scope; nothing is granted by default.
/// </summary>
public sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Test";
    public const string UserHeader = "X-Test-User";
    public const string RoleHeader = "X-Test-Role";
    public const string ScopeHeader = "X-Test-Scope";
    public const string NoStableIdHeader = "X-Test-No-Stable-Id";

    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserHeader, out var userHeader) ||
            string.IsNullOrWhiteSpace(userHeader))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var userId = userHeader.ToString();
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.Name, userId)
        };

        if (!Request.Headers.ContainsKey(NoStableIdHeader))
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, userId));
            claims.Add(new Claim("sub", userId));
        }

        if (Request.Headers.TryGetValue(RoleHeader, out var roleHeader) &&
            !string.IsNullOrWhiteSpace(roleHeader))
        {
            foreach (var role in roleHeader.ToString().Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }
        }

        if (Request.Headers.TryGetValue(ScopeHeader, out var scopeHeader) &&
            !string.IsNullOrWhiteSpace(scopeHeader))
        {
            var scopes = scopeHeader.ToString().Split(
                [' ', ','],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (scopes.Length > 0)
            {
                claims.Add(new Claim("scp", string.Join(' ', scopes)));
            }
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
