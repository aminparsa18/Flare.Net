using Flare.Identity.Users;

namespace Flare.Identity.SsoGroups;

/// <summary>One rule (ADR-0292): members of <paramref name="GroupName"/> at <paramref name="Provider"/> get
/// <paramref name="Role"/>, on the whole instance when <paramref name="ProjectId"/> is null, else in that project.</summary>
/// <param name="Provider">A <see cref="User.AuthProvider"/> value, one of <see cref="SsoGroupProviders.All"/>.</param>
public sealed record SsoGroupMapping(Guid Id, string Provider, string GroupName, Guid? ProjectId, UserRole Role);

/// <summary>A project membership that a sign-in added, changed or removed. Null means "not a member".</summary>
public sealed record SsoMembershipChange(Guid ProjectId, UserRole? Before, UserRole? After);

/// <summary>The sign-in methods that can report groups, named as in <see cref="User.AuthProvider"/>.</summary>
public static class SsoGroupProviders
{
    public const string Entra = "Entra";
    public const string ActiveDirectory = "ActiveDirectory";
    public const string Oidc = "Oidc";
    public const string ReverseProxy = "ReverseProxy";

    public static readonly IReadOnlyList<string> All = [Entra, ActiveDirectory, Oidc, ReverseProxy];
}
