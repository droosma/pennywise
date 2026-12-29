using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Pennywise.Host.Tests;

public sealed class FakeMicrosoft : HttpMessageHandler
{
    public const string Tenant = "11111111-1111-1111-1111-111111111111";

    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test-key" };

    public string Nonce { get; set; } = "";

    public Dictionary<string, object> Claims { get; } = new()
    {
        ["sub"] = "subject",
        ["tid"] = Tenant,
        ["name"] = "Sam Voorbeeld",
        ["preferred_username"] = "sam@example.com",
        ["email"] = "sam@example.com",
    };

    public string IssuerTenant { get; set; } = Tenant;

    public bool Unreachable { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable)
            throw new HttpRequestException("No network in this test.");

        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
            return Json(new
            {
                issuer = "https://login.microsoftonline.com/{tenantid}/v2.0",
                authorization_endpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize",
                token_endpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/token",
                jwks_uri = "https://login.microsoftonline.com/common/discovery/v2.0/keys",
                response_types_supported = new[] { "code" },
                subject_types_supported = new[] { "pairwise" },
                id_token_signing_alg_values_supported = new[] { "RS256" },
            });
        if (path.EndsWith("/keys", StringComparison.Ordinal))
        {
            var parameters = Key.Rsa.ExportParameters(includePrivateParameters: false);
            return Json(new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "RSA",
                        use = "sig",
                        kid = Key.KeyId,
                        n = Base64UrlEncoder.Encode(parameters.Modulus),
                        e = Base64UrlEncoder.Encode(parameters.Exponent),
                    },
                },
            });
        }
        if (path.EndsWith("/token", StringComparison.Ordinal))
            return Json(new { token_type = "Bearer", access_token = "unused", id_token = IdToken() });

        throw new InvalidOperationException($"Unexpected call to {request.RequestUri}.");
    }

    private string IdToken() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = $"https://login.microsoftonline.com/{IssuerTenant}/v2.0",
        Audience = TemporaryHost.ClientId,
        IssuedAt = DateTime.UtcNow,
        Expires = DateTime.UtcNow.AddMinutes(5),
        Claims = new Dictionary<string, object>(Claims) { ["nonce"] = Nonce },
        SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
    });

    private static Task<HttpResponseMessage> Json(object body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    });
}
