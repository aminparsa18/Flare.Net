using System.Security.Claims;
using System.Text;
using Flare.Api.Auth;
using Flare.Api.Endpoints;
using Flare.Api.Tests.TestSupport;
using Flare.Identity.Audit;
using Flare.Identity.SsoGroups;
using Flare.Identity.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Flare.Api.Tests.Auth;

/// <summary>SSO group mappings (ADR-0292): the pure mapper, and what one sign-in does to an account.</summary>
public class SsoGroupMappingTests
{
    private static readonly Guid Payments = Guid.NewGuid();
    private static readonly Guid Search = Guid.NewGuid();

    private readonly FakeUserStore _users = new();
    private readonly RecordingAuditStore _audit = new();

    [Fact]
    public void Mapper_TakesTheHighestRole_IgnoringCaseAndOtherGroups()
    {
        SsoGroupMapping[] rules =
        [
            Rule("viewers", null, UserRole.Viewer), Rule("Admins", null, UserRole.Admin), Rule("other", Search, UserRole.Admin),
            Rule("pay", Payments, UserRole.Viewer), Rule("pay-leads", Payments, UserRole.Admin),
        ];

        Assert.Equal(UserRole.Admin, SsoGroupMapper.ResolveRole(rules, ["viewers", "admins"]));
        Assert.Null(SsoGroupMapper.ResolveRole(rules, ["pay"]));
        Assert.Equal(new Dictionary<Guid, UserRole> { [Payments] = UserRole.Admin }, SsoGroupMapper.ResolveProjects(rules, ["pay", "PAY-LEADS"]));
    }

    /// <summary>The OpenID Connect handler validates tokens with claim renaming on, which turns "roles" into a long
    /// URI. Uses the real token handler, because a hand-built principal would hide exactly that.</summary>
    [Fact]
    public async Task ClaimValues_FindsRolesAndGroups_InAValidatedToken()
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('k', 64)));
        var handler = new JsonWebTokenHandler { MapInboundClaims = true };
        var token = handler.CreateToken(
            """{"iss":"i","aud":"a","sub":"s","roles":["Admin"],"groups":["g1","g2"]}""",
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters { ValidIssuer = "i", ValidAudience = "a", IssuerSigningKey = key, RequireExpirationTime = false, ValidateLifetime = false });
        var principal = new ClaimsPrincipal(result.ClaimsIdentity);

        Assert.True(result.IsValid);
        Assert.Empty(principal.FindAll("roles"));
        Assert.Equal(["g1", "g2"], SsoGroupMapper.ClaimValues(principal, "groups"));
        Assert.Equal(UserRole.Admin, OidcAuthEndpoints.ResolveRole(principal, "roles", UserRole.Viewer));
        Assert.Equal(UserRole.Admin, EntraAuthEndpoints.ResolveRole(principal, UserRole.Viewer));
    }

    [Fact]
    public void EntraGroups_AreUnknown_OnOverage()
    {
        var overage = Principal(("_claim_names", """{"groups":"src1"}"""), ("roles", "Admin"));

        Assert.Null(SsoGroupMapper.EntraGroups(overage));
        Assert.Equal(["g1", "Admin"], SsoGroupMapper.EntraGroups(Principal(("groups", "g1"), ("roles", "Admin"))));
    }

    [Fact]
    public async Task WithoutInstanceWideRules_AHandSetRoleSurvivesSignIn()
    {
        var store = new FakeSsoGroupMappingStore(Rule("pay", Payments, UserRole.Member));
        await ExistingAsync(UserRole.Member);

        var user = await SignInAsync(store, ["pay"], fallback: UserRole.Viewer);

        Assert.Equal(UserRole.Member, user.Role);
        Assert.Equal(UserRole.Member, Assert.Single(store.Synced)[Payments]);
        Assert.Equal("project-member", Assert.Single(_audit.Events).ResourceType);
    }

    [Fact]
    public async Task WithInstanceWideRules_LeavingTheGroupDemotesToTheFallback_AndIsAudited()
    {
        await _users.CreateAsync("break-glass", "password", UserRole.Admin);
        await ExistingAsync(UserRole.Admin);

        var user = await SignInAsync(new(Rule("admins", null, UserRole.Admin)), [], fallback: UserRole.Viewer);

        Assert.Equal(UserRole.Viewer, user.Role);
        Assert.Equal(UserRole.Viewer, (await _users.FindByIdAsync(user.Id))!.Role);
        var change = Assert.Single(_audit.Events);
        Assert.Equal(("user", "set-role", "sso"), (change.ResourceType, change.Action, change.ActorKind));
        Assert.Contains("Viewer", change.Changes);
    }

    [Fact]
    public async Task TheLastEnabledAdmin_IsNotDemoted()
    {
        await ExistingAsync(UserRole.Admin);

        var user = await SignInAsync(new(Rule("admins", null, UserRole.Admin)), [], fallback: UserRole.Viewer);

        Assert.Equal(UserRole.Admin, user.Role);
        Assert.Empty(_audit.Events);
    }

    [Fact]
    public async Task UnknownGroups_ChangeNothing()
    {
        var store = new FakeSsoGroupMappingStore(Rule("admins", null, UserRole.Admin), Rule("pay", Payments, UserRole.Member));
        await ExistingAsync(UserRole.Member);

        var user = await SignInAsync(store, null, fallback: UserRole.Viewer);

        Assert.Equal(UserRole.Member, user.Role);
        Assert.Empty(store.Synced);
    }

    [Fact]
    public async Task ANewAccount_StartsWithTheMappedRole()
    {
        var user = await SignInAsync(new(Rule("ops", null, UserRole.Member)), ["ops"], fallback: UserRole.Viewer);

        Assert.Equal(UserRole.Member, user.Role);
    }

    private static SsoGroupMapping Rule(string group, Guid? project, UserRole role) => new(Guid.NewGuid(), SsoGroupProviders.Oidc, group, project, role);

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value))));

    private Task<User> ExistingAsync(UserRole role) => _users.CreateFromExternalAsync(SsoGroupProviders.Oidc, "sub-1", "alice", role);

    private Task<User> SignInAsync(FakeSsoGroupMappingStore store, string[]? groups, UserRole fallback) =>
        new SsoAccountProvisioner(_users, store, _audit, TimeProvider.System, NullLogger<SsoAccountProvisioner>.Instance)
            .ResolveAsync(new DefaultHttpContext(), SsoGroupProviders.Oidc, "sub-1", "alice", groups, fallback, TestContext.Current.CancellationToken);

    private sealed class RecordingAuditStore : IAuditEventStore
    {
        public List<NewAuditEvent> Events { get; } = [];

        public Task AppendAsync(NewAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditEventFilter filter, long? beforeId, int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuditChainVerification> VerifyChainAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AuditEvent>> QueryAfterAsync(long afterId, int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> GetForwardingCursorAsync(string sink, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetForwardingCursorAsync(string sink, long lastId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> PruneAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
