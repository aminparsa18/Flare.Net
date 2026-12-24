using Flare.Api.Auditing;
using Flare.Api.Endpoints;
using Flare.Identity.Audit;
using Flare.Identity.SsoGroups;
using Flare.Identity.Users;

namespace Flare.Api.Auth;

/// <summary>
/// Finds or creates the local account behind an SSO identity and applies the SSO group mappings (ADR-0292).
/// The one place all four SSO methods go through between "the provider vouched for this person" and
/// <see cref="AuthEndpoints.SignInAsync"/>.
/// </summary>
public sealed class SsoAccountProvisioner(
    IUserStore users,
    ISsoGroupMappingStore mappingStore,
    IAuditEventStore audit,
    TimeProvider timeProvider,
    ILogger<SsoAccountProvisioner> logger)
{
    /// <param name="groups">The groups the provider reported, or null when they are unknown (no groups header
    /// configured, Entra overage). Unknown groups change nothing; an empty list revokes.</param>
    /// <param name="fallbackRole">What the method's own settings give this person: used for a new account, and
    /// for an existing one when instance-wide rules exist but none matches.</param>
    public async Task<User> ResolveAsync(
        HttpContext http,
        string provider,
        string externalId,
        string username,
        IReadOnlyCollection<string>? groups,
        UserRole fallbackRole,
        CancellationToken cancellationToken)
    {
        var mappings = await mappingStore.ListAsync(provider, cancellationToken);
        var role = (groups is null ? null : SsoGroupMapper.ResolveRole(mappings, groups)) ?? fallbackRole;

        var user = await users.FindByExternalIdAsync(provider, externalId, cancellationToken);
        var isNew = user is null;
        user ??= await users.CreateFromExternalAsync(provider, externalId, username, role, cancellationToken);

        if (user.IsDisabled)
        {
            return user;
        }

        if (groups is null)
        {
            if (mappings.Count > 0)
            {
                logger.LogWarning(
                    "{Provider} did not report the groups of {Username}, so SSO group mappings were not applied and existing access is unchanged",
                    provider, user.Username);
            }

            return user;
        }

        if (!isNew && user.Role != role && SsoGroupMapper.ManagesRole(mappings))
        {
            user = await ChangeRoleAsync(http, user, role, cancellationToken);
        }

        // Also with no rules left: that is what takes away the memberships a deleted rule had granted.
        foreach (var change in await mappingStore.SyncMembershipsAsync(user.Id, SsoGroupMapper.ResolveProjects(mappings, groups), cancellationToken))
        {
            await RecordAsync(
                http, user, "project-member", change.After is null ? "delete" : "update", change.ProjectId,
                [new AuditFieldChange($"members.{user.Username}", change.Before?.ToString(), change.After?.ToString())],
                cancellationToken);
        }

        return user;
    }

    private async Task<User> ChangeRoleAsync(HttpContext http, User user, UserRole role, CancellationToken cancellationToken)
    {
        // The same lockout guard the Users table has. Without it, one wrong rule could leave nobody able to fix it.
        if (user.Role == UserRole.Admin && await UserEndpoints.IsLastEnabledAdminAsync(users, user.Id, cancellationToken))
        {
            logger.LogWarning(
                "SSO group mappings give {Username} the role {Role}, but they are the last enabled Admin, so the role was kept",
                user.Username, role);
            return user;
        }

        await users.SetRoleAsync(user.Id, role, cancellationToken);
        await RecordAsync(http, user, "user", "set-role", user.Id, [new AuditFieldChange("role", user.Role.ToString(), role.ToString())], cancellationToken);
        return user with { Role = role };
    }

    /// <summary>Sign-ins are not audited, but a change of access is, whoever caused it. <see cref="AuditMiddleware"/>
    /// can't do it: the sign-in request is anonymous and one request can change several things.</summary>
    private async Task RecordAsync(
        HttpContext http, User user, string resourceType, string action, Guid resourceId, IReadOnlyList<AuditFieldChange> changes, CancellationToken cancellationToken)
    {
        try
        {
            await audit.AppendAsync(
                new NewAuditEvent(
                    timeProvider.GetUtcNow(),
                    user.Id,
                    user.Username,
                    "sso",
                    action,
                    resourceType,
                    resourceId.ToString(),
                    $"{http.Request.Method} {http.Request.Path}",
                    StatusCodes.Status200OK,
                    http.Connection.RemoteIpAddress?.ToString(),
                    AuditDiff.ToJson(changes)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to record the SSO group mapping change for {Username}", user.Username);
        }
    }
}
