using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace EcommerceApi.Tests;

/// <summary>
/// Local RS256 issuer for JwtBearerTests. The API pins RS256 and validates the
/// signature with this key; tokens are built with the BCL and no network/JWKS
/// access is involved.
/// </summary>
internal sealed class TestRsaJwtIssuer : IDisposable
{
    private readonly RSA _rsa = RSA.Create(2048);

    public TestRsaJwtIssuer(string issuer, string audience)
    {
        Issuer = issuer;
        Audience = audience;
        PublicKey = new RsaSecurityKey(_rsa.ExportParameters(includePrivateParameters: false));
    }

    public string Issuer { get; }

    public string Audience { get; }

    public RsaSecurityKey PublicKey { get; }

    public string PublicKeyPem => _rsa.ExportSubjectPublicKeyInfoPem();

    public string CreateToken(
        string subject = "local-user",
        IEnumerable<string>? roles = null,
        IEnumerable<string>? scopes = null,
        TimeSpan? lifetime = null,
        string? issuer = null,
        string? audience = null,
        string algorithm = SecurityAlgorithms.RsaSha256)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.Add(lifetime ?? TimeSpan.FromMinutes(5));
        var payload = new Dictionary<string, object?>
        {
            ["sub"] = subject,
            ["iss"] = issuer ?? Issuer,
            ["aud"] = audience ?? Audience,
            ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = expires.ToUnixTimeSeconds()
        };

        if (roles is not null)
        {
            var roleValues = roles.ToArray();
            if (roleValues.Length > 0)
            {
                payload["roles"] = roleValues;
            }
        }

        if (scopes is not null)
        {
            var scopeValues = scopes.ToArray();
            if (scopeValues.Length > 0)
            {
                payload["scp"] = string.Join(' ', scopeValues);
            }
        }

        return CreateToken(payload, algorithm);
    }

    public string CreateUnsignedToken(
        string subject,
        string? issuer = null,
        string? audience = null,
        IEnumerable<string>? scopes = null)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new Dictionary<string, object?>
        {
            ["sub"] = subject,
            ["iss"] = issuer ?? Issuer,
            ["aud"] = audience ?? Audience,
            ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(5).ToUnixTimeSeconds()
        };
        if (scopes is not null)
        {
            var scopeValues = scopes.ToArray();
            if (scopeValues.Length > 0)
            {
                payload["scp"] = string.Join(' ', scopeValues);
            }
        }

        return CreateToken(payload, "none");
    }

    public static string ReplaceHeaderAlgorithm(string token, string algorithm)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            throw new InvalidOperationException("Expected a compact JWT with three parts.");
        }

        using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
        var headerValues = header.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.ToString());
        headerValues["alg"] = algorithm;

        var mutatedHeader = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(headerValues));
        return $"{mutatedHeader}.{parts[1]}.{parts[2]}";
    }

    public void Dispose()
    {
        _rsa.Dispose();
    }

    private string CreateToken(Dictionary<string, object?> payload, string algorithm)
    {
        var header = new Dictionary<string, string>
        {
            ["alg"] = algorithm,
            ["typ"] = "JWT"
        };
        var encodedHeader = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(header));
        var encodedPayload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signingInput = $"{encodedHeader}.{encodedPayload}";

        if (algorithm == "none")
        {
            return $"{signingInput}.";
        }

        if (algorithm != SecurityAlgorithms.RsaSha256)
        {
            throw new ArgumentOutOfRangeException(
                nameof(algorithm),
                algorithm,
                "TestRsaJwtIssuer signs only RS256; use LocalJwtIssuer for HS256.");
        }

        var signature = _rsa.SignData(
            Encoding.UTF8.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    private static string Base64UrlEncode(byte[] data) =>
        Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value
            .Replace('-', '+')
            .Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
        return Convert.FromBase64String(padded);
    }
}
