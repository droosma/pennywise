using System.Security.Claims;

namespace Pennywise.Host;

public sealed record CurrentUser(string Id, string Name)
{
    private const string NameClaim = "name";

    public static CurrentUser? From(ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.NameIdentifier) is { } id
            ? new CurrentUser(id, principal.FindFirstValue(NameClaim) ?? "")
            : null;

    internal static string? IdFrom(string? tenantId, string? objectId) =>
        Guid.TryParse(tenantId, out var tenant) && Guid.TryParse(objectId, out var user)
            ? $"aad:{tenant}:{user}"
            : null;

    internal static string? Normalize(string id) =>
        id.Trim().Split(':') is ["aad", var tenant, var user] ? IdFrom(tenant, user) : null;

    internal ClaimsPrincipal ToPrincipal(string authenticationType) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, Id), new Claim(NameClaim, Name)],
        authenticationType,
        NameClaim,
        roleType: null));
}
