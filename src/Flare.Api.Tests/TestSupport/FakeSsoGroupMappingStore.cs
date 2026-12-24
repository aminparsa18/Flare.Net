using Flare.Identity.SsoGroups;
using Flare.Identity.Users;

namespace Flare.Api.Tests.TestSupport;

/// <summary>In-memory rules; records what memberships a sign-in asked for (the real sync is covered in Flare.Identity.Tests).</summary>
internal sealed class FakeSsoGroupMappingStore(params SsoGroupMapping[] mappings) : ISsoGroupMappingStore
{
    public List<IReadOnlyDictionary<Guid, UserRole>> Synced { get; } = [];

    public Task<IReadOnlyList<SsoGroupMapping>> ListAsync(string? provider = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SsoGroupMapping>>([.. mappings.Where(m => provider is null || m.Provider == provider)]);

    public Task<SsoGroupMapping> CreateAsync(string provider, string groupName, Guid? projectId, UserRole role, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SsoGroupMapping?> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SsoMembershipChange>> SyncMembershipsAsync(Guid userId, IReadOnlyDictionary<Guid, UserRole> desired, CancellationToken cancellationToken = default)
    {
        Synced.Add(desired);
        return Task.FromResult<IReadOnlyList<SsoMembershipChange>>([.. desired.Select(d => new SsoMembershipChange(d.Key, null, d.Value))]);
    }
}
