namespace EcommerceApi.Configuration;

/// <summary>
/// Local RSA verification key for the Testing environment only. Production
/// keeps validating Entra ID tokens against the configured Authority/JWKS.
/// </summary>
public sealed class TestingJwtOptions
{
    public const string SectionName = "TestingJwt";

    /// <summary>PEM-encoded RSA public key used to verify test-signed RS256 tokens.</summary>
    public string? PublicKeyPem { get; set; }
}
