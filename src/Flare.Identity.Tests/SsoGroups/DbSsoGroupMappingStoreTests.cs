using Flare.Identity.Auth;
using Flare.Identity.Projects;
using Flare.Identity.SsoGroups;
using Flare.Identity.Tests.TestSupport;
using Flare.Identity.Users;
using Xunit;

namespace Flare.Identity.Tests.SsoGroups;

public class DbSsoGroupMappingStoreTests : IAsyncLifetime
{
    private readonly IdentityTestDatabase _database = new();
    private DbSsoGroupMappingStore _store = null!;
    private DbProjectStore _projects = null!;
    private User _alice = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();
        _store = new DbSsoGroupMappingStore(_database.ConnectionFactory, TimeProvider.System);
        _projects = new DbProjectStore(_database.ConnectionFactory, TimeProvider.System);
        _alice = await new DbUserStore(_database.ConnectionFactory, new AspNetPasswordHasher(), TimeProvider.System)
            .CreateFromExternalAsync("Oidc", "sub-1", "alice", UserRole.Viewer);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Create_List_Delete_RoundTrip()
    {
        var project = await _projects.CreateAsync("Payments", "", [], Ct);
        var wide = await _store.CreateAsync("Oidc", "admins", null, UserRole.Admin, Ct);
        var scoped = await _store.CreateAsync("Oidc", "admins", project.Id, UserRole.Member, Ct);
        await _store.CreateAsync("Entra", "admins", null, UserRole.Admin, Ct);

        Assert.Equal([wide, scoped], (await _store.ListAsync("Oidc", Ct)).OrderBy(m => m.ProjectId is not null));
        Assert.Equal(3, (await _store.ListAsync(cancellationToken: Ct)).Count);
        Assert.Equal(wide, await _store.DeleteAsync(wide.Id, Ct));
        Assert.Null(await _store.DeleteAsync(wide.Id, Ct));
    }

    [Fact]
    public async Task Create_SameGroupAndTargetIgnoringCase_Throws()
    {
        await _store.CreateAsync("Oidc", "Admins", null, UserRole.Admin, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.CreateAsync("Oidc", "admins", null, UserRole.Viewer, Ct));
    }

    [Fact]
    public async Task Sync_AddsChangesAndRemoves_ReportingEachChangeOnce()
    {
        var a = await _projects.CreateAsync("A", "", [], Ct);
        var b = await _projects.CreateAsync("B", "", [], Ct);

        Assert.Equal([new SsoMembershipChange(a.Id, null, UserRole.Viewer)], await SyncAsync((a.Id, UserRole.Viewer)));
        Assert.Empty(await SyncAsync((a.Id, UserRole.Viewer)));
        Assert.Equal([new SsoMembershipChange(a.Id, UserRole.Viewer, UserRole.Admin)], await SyncAsync((a.Id, UserRole.Admin)));
        Assert.True(Assert.Single(await _projects.ListMembersAsync(a.Id, Ct)).FromSso);
        Assert.Equal(
            [new SsoMembershipChange(a.Id, UserRole.Admin, null), new SsoMembershipChange(b.Id, null, UserRole.Member)],
            await SyncAsync((b.Id, UserRole.Member)));
        Assert.Equal(new ProjectMembership(b.Id, UserRole.Member), Assert.Single(await _projects.ListMembershipsAsync(_alice.Id, Ct)));
    }

    [Fact]
    public async Task Sync_NeverTouchesAManualMembership()
    {
        var a = await _projects.CreateAsync("A", "", [], Ct);
        await _projects.SetMemberAsync(a.Id, _alice.Id, UserRole.Admin, Ct);

        Assert.Empty(await SyncAsync((a.Id, UserRole.Viewer)));
        Assert.Empty(await SyncAsync());
        Assert.Equal(UserRole.Admin, Assert.Single(await _projects.ListMembershipsAsync(_alice.Id, Ct)).Role);
    }

    [Fact]
    public async Task SetMember_TurnsAnSsoMembershipIntoAManualOne()
    {
        var a = await _projects.CreateAsync("A", "", [], Ct);
        await SyncAsync((a.Id, UserRole.Viewer));
        await _projects.SetMemberAsync(a.Id, _alice.Id, UserRole.Member, Ct);

        Assert.Empty(await SyncAsync());
        Assert.False(Assert.Single(await _projects.ListMembersAsync(a.Id, Ct)).FromSso);
    }

    [Fact]
    public async Task Sync_ProjectDeletedMeanwhile_IsIgnored()
    {
        Assert.Empty(await SyncAsync((Guid.NewGuid(), UserRole.Viewer)));
    }

    [Fact]
    public async Task DeletingAProject_DeletesItsMappings()
    {
        var a = await _projects.CreateAsync("A", "", [], Ct);
        await _store.CreateAsync("Oidc", "team-a", a.Id, UserRole.Member, Ct);

        await _projects.DeleteAsync(a.Id, Ct);

        Assert.Empty(await _store.ListAsync(cancellationToken: Ct));
    }

    private Task<IReadOnlyList<SsoMembershipChange>> SyncAsync(params (Guid Project, UserRole Role)[] desired) =>
        _store.SyncMembershipsAsync(_alice.Id, desired.ToDictionary(d => d.Project, d => d.Role), Ct);
}
