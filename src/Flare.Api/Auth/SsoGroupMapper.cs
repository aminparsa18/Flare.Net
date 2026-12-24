using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Flare.Identity.SsoGroups;
using Flare.Identity.Users;

namespace Flare.Api.Auth;

/// <summary>The pure half of SSO group mapping (ADR-0292): rules and a user's groups in, roles out.</summary>
public static class SsoGroupMapper
{
    /// <summary>Whether any of <paramref name="mappings"/> is instance-wide. Only then does a sign-in manage the account's role.</summary>
    public static bool ManagesRole(IReadOnlyCollection<SsoGroupMapping> mappings) => mappings.Any(m => m.ProjectId is null);

    /// <summary>Highest instance-wide role the groups grant, or null when no instance-wide rule matches.</summary>
    public static UserRole? ResolveRole(IReadOnlyCollection<SsoGroupMapping> mappings, IReadOnlyCollection<string> groups) =>
        Highest(mappings.Where(m => m.ProjectId is null && Matches(m, groups)));

    /// <summary>The projects the groups grant, each with the highest role any matching rule gives.</summary>
    public static IReadOnlyDictionary<Guid, UserRole> ResolveProjects(IReadOnlyCollection<SsoGroupMapping> mappings, IReadOnlyCollection<string> groups) =>
        mappings
            .Where(m => m.ProjectId is not null && Matches(m, groups))
            .GroupBy(m => m.ProjectId!.Value)
            .ToDictionary(g => g.Key, g => Highest(g)!.Value);

    /// <summary>
    /// Every value of a token claim, whichever name it ended up under. The OpenID Connect handler renames some
    /// well-known claims while validating the token (<c>MapInboundClaims</c>), <c>roles</c> among them, so looking
    /// only for the name the provider sent misses them. Turning the renaming off isn't an option: it would change
    /// the claim that existing accounts are keyed on (see <c>EntraAuthEndpoints.GetExternalId</c>).
    /// </summary>
    public static IReadOnlyCollection<string> ClaimValues(ClaimsPrincipal principal, string claimName)
    {
        var mappedName = JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.TryGetValue(claimName, out var renamed) ? renamed : claimName;
        return [.. principal.FindAll(c => c.Type == claimName || c.Type == mappedName).Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// An Entra user's groups: the <c>groups</c> claim (object ids) plus any App Role values. Null when Entra left the
    /// groups out because there are too many of them ("overage") and sent a pointer to Microsoft Graph instead: the
    /// memberships are then unknown, which must not be read as "none".
    /// </summary>
    public static IReadOnlyCollection<string>? EntraGroups(ClaimsPrincipal principal)
    {
        var overage = principal.HasClaim(c => c.Type == "hasgroups")
            || principal.HasClaim(c => c.Type == "_claim_names" && c.Value.Contains("\"groups\"", StringComparison.Ordinal));
        return overage ? null : [.. ClaimValues(principal, "groups"), .. ClaimValues(principal, "roles")];
    }

    private static bool Matches(SsoGroupMapping mapping, IReadOnlyCollection<string> groups) =>
        groups.Contains(mapping.GroupName, StringComparer.OrdinalIgnoreCase);

    // UserRole is declared from most to least privileged, so the highest role is the smallest value.
    private static UserRole? Highest(IEnumerable<SsoGroupMapping> mappings) => mappings.Select(m => (UserRole?)m.Role).Min();
}
