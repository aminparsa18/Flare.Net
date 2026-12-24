using Flare.Identity.Users;

namespace Flare.Identity.SsoGroups;

/// <summary>SSO group mapping rules, and the project memberships they own (ADR-0292).</summary>
public interface ISsoGroupMappingStore
{
    /// <summary>Every rule, or one provider's when <paramref name="provider"/> is given.</summary>
    Task<IReadOnlyList<SsoGroupMapping>> ListAsync(string? provider = null, CancellationToken cancellationToken = default);

    /// <summary>Throws <see cref="InvalidOperationException"/> if the provider already maps this group
    /// (case-insensitive) to the same project, or instance-wide.</summary>
    Task<SsoGroupMapping> CreateAsync(string provider, string groupName, Guid? projectId, UserRole role, CancellationToken cancellationToken = default);

    /// <summary>The deleted rule, or null if it didn't exist.</summary>
    Task<SsoGroupMapping?> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Makes the user's SSO-owned project memberships exactly <paramref name="desired"/> and returns what
    /// changed. A membership an Admin set by hand is never touched, even when a rule names the same project.</summary>
    Task<IReadOnlyList<SsoMembershipChange>> SyncMembershipsAsync(Guid userId, IReadOnlyDictionary<Guid, UserRole> desired, CancellationToken cancellationToken = default);
}
