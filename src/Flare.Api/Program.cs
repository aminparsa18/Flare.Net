using Flare.Api.Hosting;
using System.Globalization;
using System.Threading.RateLimiting;
using ClickHouse.Driver;
using Flare.Api.Alerting;
using Flare.Api.Auditing;
using Flare.Api.Auth;
using Flare.Api.Caching;
using Flare.Api.Demo;
using Flare.Api.DockerResources;
using Flare.Api.Endpoints;
using Flare.ServiceDefaults.Outbound;
using Flare.Api.Export;
using Flare.Api.HostStats;
using Flare.Api.KubernetesResources;
using Flare.Api.LiveTail;
using Flare.Api.Loki;
using Flare.Api.Pipeline;
using Flare.ServiceDefaults.GeoIp;
using Flare.Api.Prometheus;
using Flare.Api.Tempo;
using Flare.Api.Query;
using Flare.Api.Status;
using Flare.Api.Erasure;
using Flare.Api.Retention;
using Flare.Api.ResourceGraph;
using Flare.Api.Updates;
using Flare.Identity;
using Flare.Identity.Auth;
using Flare.Identity.IssueTrackers;
using Flare.Identity.SourceLinks;
using Flare.Identity.Users;
using Flare.ServiceDefaults.ClickHouseClients;
using Flare.ServiceDefaults.ClickHouseMigrations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

// `dotnet Flare.Api.dll migrate`: the one-shot ClickHouse migration job (ADR-0284). Applies the migrations as
// ConnectionStrings:clickhousedb and exits, so the long-running services don't need the DDL credential.
if (args is [ClickHouseSchemaStartup.MigrateCommand, ..])
{
    Environment.ExitCode = await ClickHouseSchemaStartup.RunMigrateCommandAsync(args[1..]);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Three ClickHouse clients, one per user (ADR-0282), each falling back to `clickhousedb`:
// - the plain IClickHouseClient is flare_app: config writes, retention, promoted columns, erasure,
//   and the fixed system.* reads (Indexing, cluster status) that need system grants and REMOTE;
// - the keyed FlareClickHouse.QueryConnectionName client is flare_query (SELECT only, readonly=2), for
//   every query service that runs SQL built from request input;
// - the keyed `clickhousedb` client is the DDL credential, used only by the migration runner below, and
//   registered only when it's set (without it, the migration job runs them; ADR-0284).
// A query service left on the plain client keeps working with more privilege than it needs; a store
// put on the query client fails with ACCESS_DENIED.
builder.AddFlareClickHouseClient(FlareClickHouse.AppConnectionName);
builder.AddKeyedFlareClickHouseClient(FlareClickHouse.QueryConnectionName);
builder.AddFlareClickHouseDdlClient();

// Redis: the live-tail endpoint's LogTailBroadcaster reads new entries off the same
// `flare:logs` stream Flare.Ingest's RedisStreamLogEventSink writes into. Same connection
// name Flare.AppHost references onto Flare.Ingest.
builder.AddRedisClient(connectionName: "redis");

// ASP.NET Core Data Protection's default key ring is per-process (and, without explicit
// persistence, not even guaranteed to survive a restart in a container). That's invisible
// under v1's single-replica deployment, but under multiple Flare.Api replicas (Planning.md's
// "Multi-node scaling" item) it breaks the Entra/OIDC external sign-in cookies above
// ("flare_entra_external"/"flare_oidc_external") the instant a mid-handshake request lands
// on a different replica than the one that issued the cookie - that replica can't decrypt
// it. Persisting the key ring to the same Redis every replica already depends on fixes this
// with no new infrastructure. Uses its own dedicated connection (rather than the
// IConnectionMultiplexer builder.AddRedisClient registers above) since this runs at
// configuration time, before the service provider exists to resolve one.
builder.Services.AddDataProtection()
    .SetApplicationName("Flare")
    .PersistKeysToStackExchangeRedis(
        () => StackExchange.Redis.ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("redis")!).GetDatabase(),
        "Flare-DataProtection-Keys");

// Auth + multi-user / roles (Planning.md's "Later" roadmap item). Full identity wiring
// (Users/Sessions/IngestApiKeys stores) - see Flare.Identity's remarks for why this is a
// separate shared project rather than living directly in this one.
builder.AddFlareIdentity();

// Public read-only demo mode (ADR-0278). Configuration only (Demo__Enabled), never stored, so
// nothing reachable over HTTP can turn it off. Wraps the auth settings store so auth reads as on.
var demoOptions = builder.Configuration.GetSection(DemoOptions.SectionName).Get<DemoOptions>() ?? new DemoOptions();
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.SectionName));
builder.Services.AddSingleton<DemoMode>();
if (demoOptions.Enabled)
{
    if (string.IsNullOrWhiteSpace(builder.Configuration["Identity:Admin:Username"]))
    {
        // The demo account alone makes the user table non-empty, which closes first-run bootstrap
        // and stops Identity:Admin from creating an Admin later - so the Admin must exist from the first start.
        throw new InvalidOperationException("Demo:Enabled requires Identity:Admin:Username and a password (Identity:Admin:Password or PasswordFile).");
    }

    builder.Services.AddSingleton<DbAuthSettingsStore>();
    builder.Services.AddSingleton<IAuthSettingsStore>(sp => new DemoAuthSettingsStore(sp.GetRequiredService<DbAuthSettingsStore>()));
}

// Microsoft Entra ID (SSO) and generic OpenID Connect - the "Entra"/"EntraExternal" and
// "Oidc"/"OidcExternal" schemes are always registered (not conditional on whether either
// is actually configured, unlike the ingest-key-required precedent). "Enabled" is a pure
// data flag EntraAuthEndpoints/OidcAuthEndpoints check before ever challenging their
// scheme, not a startup wiring decision - see docs/auth.md's "Microsoft Entra ID (SSO)"
// and "OpenID Connect" sections for the full design. Authority/ClientId/ClientSecret are
// deliberately NOT set here for either: EntraOpenIdConnectOptionsConfigurator/
// OidcOpenIdConnectOptionsConfigurator (registered below) apply those from the
// database-backed Security screen the first time each scheme is actually used, which is
// also the entire mechanism behind "settings changes need a restart to take effect" - see
// those classes' remarks.
builder.Services
    .AddAuthentication(SessionAuthenticationDefaults.SchemeName)
    .AddScheme<SessionAuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationDefaults.SchemeName, _ => { })
    .AddCookie(EntraAuthenticationDefaults.ExternalCookieScheme, o =>
    {
        o.Cookie.Name = "flare_entra_external";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddOpenIdConnect(EntraAuthenticationDefaults.SchemeName, o =>
    {
        o.SignInScheme = EntraAuthenticationDefaults.ExternalCookieScheme;
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.UsePkce = true;
        // Flare never needs the id/access token again after this one exchange - the
        // ClaimsPrincipal is read once in EntraAuthEndpoints.HandleCompleteAsync and
        // discarded with the external cookie.
        o.SaveTokens = false;
        o.TokenValidationParameters.RoleClaimType = "roles";
        o.TokenValidationParameters.NameClaimType = "preferred_username";
    })
    // Generic OpenID Connect - a second, independent AddOpenIdConnect() registration
    // alongside Entra's, exactly as SessionAuthenticationHandler's own remarks
    // anticipated. Needs its own explicit CallbackPath: OpenIdConnectOptions defaults
    // every scheme to "/signin-oidc", which would collide with Entra's registration
    // above. RoleClaimType is deliberately left unset here - OidcAuthEndpoints resolves
    // roles from the dashboard-configured (not fixed) claim name at request time instead.
    .AddCookie(OidcAuthenticationDefaults.ExternalCookieScheme, o =>
    {
        o.Cookie.Name = "flare_oidc_external";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddOpenIdConnect(OidcAuthenticationDefaults.SchemeName, o =>
    {
        o.SignInScheme = OidcAuthenticationDefaults.ExternalCookieScheme;
        o.CallbackPath = OidcAuthenticationDefaults.CallbackPath;
        o.ResponseType = OpenIdConnectResponseType.Code;
        o.UsePkce = true;
        o.SaveTokens = false;
    });
builder.Services.ConfigureOptions<EntraOpenIdConnectOptionsConfigurator>();
builder.Services.ConfigureOptions<OidcOpenIdConnectOptionsConfigurator>();
builder.Services.AddSingleton<SsoAccountProvisioner>();

// Role set is intentionally small (Admin/Member/Viewer, see Flare.Identity.Users.UserRole) -
// the default policy (RequireAuthorization() with no policy name) already means "any
// authenticated user", i.e. Viewer-and-up, with no extra configuration needed here.
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthorizationPolicies.RequireMember, p => p.RequireRole(nameof(UserRole.Admin), nameof(UserRole.Member)))
    .AddPolicy(AuthorizationPolicies.RequireAdmin, p => p.RequireRole(nameof(UserRole.Admin)));

// Opt-in auth (Planning.md) - wins over AddAuthorizationBuilder()'s own TryAddSingleton
// default registration by being a plain AddSingleton registered after it. See the
// class's own remarks for the full "why."
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ConditionalAuthorizationMiddlewareResultHandler>();

const string PatRateLimitPolicy = "PatRateLimit";

// Per-personal-access-token request-frequency limit (docs-internal/adr/0028-personal-access-token-rate-limiting.md) -
// bounds how often a given PAT can call the query API at all, independent of the
// per-query execution caps (QueryOptions.CustomSettings) that already bound the cost of
// any single request. In-memory is correct here, not a gap: ADR-0004 already fixes
// Flare.Api to a single replica (embedded SQLite), so there's no second process this
// state would need to be shared with. The partition-key factory only ever sees a PAT id
// after SessionAuthenticationHandler has already validated that token against
// IPersonalAccessTokenStore, so (unlike partitioning on raw IP/header input) an
// unauthenticated caller can't grow the partition set.
builder.Services.AddRateLimiter(options =>
{
    // Demo mode (ADR-0278): every anonymous visitor shares one account, so the per-user caps elsewhere
    // don't separate them - partition on client address instead. Signed-in accounts are never limited here.
    if (demoOptions.Enabled)
    {
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            DemoMode.IsDemo(httpContext.User)
                ? RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = demoOptions.RequestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                })
                : RateLimitPartition.GetNoLimiter("not-demo"));
    }

    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsync("Rate limit exceeded.", cancellationToken);
    };

    // Public status page subscriptions (ADR-0162): partitioned by caller address. Behind a reverse proxy
    // that address is the proxy's, so this is a generous backstop; the per-address resend cooldown and the
    // per-page cap are what actually bound abuse.
    options.AddPolicy(StatusSubscriptionEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromHours(1),
            QueueLimit = 0,
        }));

    options.AddPolicy(PatRateLimitPolicy, httpContext =>
    {
        var patId = httpContext.User.FindFirst(FlareClaimTypes.PersonalAccessTokenId)?.Value;
        if (patId is null)
        {
            // Cookie session, not a PAT - never rate-limited here.
            return RateLimitPartition.GetNoLimiter("session");
        }

        var authOptions = httpContext.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
        return RateLimitPartition.GetFixedWindowLimiter(patId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.PatRateLimitPermitLimit,
            Window = authOptions.PatRateLimitWindow,
            QueueLimit = 0,
        });
    });
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<AuditOptions>(builder.Configuration.GetSection(AuditOptions.SectionName));
builder.Services.AddSingleton<AuditReadThrottle>();
builder.Services.AddHostedService<AuditRetentionService>();
builder.Services.AddHttpClient("audit-webhook");
// Same SSRF guard and no-redirect rule as delivery (Flare.Ingest's "OtlpForwarding" client): the probe carries the target's credentials.
builder.Services.AddHttpClient(Flare.Api.Export.ForwardingConnectionTester.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
    .AddOutboundGuard(allowAutoRedirect: false);
builder.Services.AddSingleton<IReadOnlyList<IAuditSink>>(sp =>
{
    var forwarding = sp.GetRequiredService<IOptions<AuditOptions>>().Value.Forwarding;
    var sinks = new List<IAuditSink>();
    if (!string.IsNullOrWhiteSpace(forwarding.Webhook.Url))
    {
        sinks.Add(new WebhookAuditSink(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("audit-webhook"),
            forwarding.Webhook.Url,
            forwarding.Webhook.Secret));
    }

    if (!string.IsNullOrWhiteSpace(forwarding.Syslog.Host))
    {
        sinks.Add(new SyslogAuditSink(
            forwarding.Syslog.Host,
            forwarding.Syslog.Port,
            string.Equals(forwarding.Syslog.Protocol, "udp", StringComparison.OrdinalIgnoreCase)));
    }

    return sinks;
});
builder.Services.AddHostedService<AuditForwardingService>();

// Redis-backed cache seam in front of LogQueryService.SearchAsync/AggregateAsync and
// MetricQueryService.QueryAsync (the "Query result caching" roadmap entry) - repeated
// dashboard-panel refreshes and saved-search reruns hit this instead of re-running the
// underlying ClickHouse query every time. Registered as the concrete class too so the
// decorators below can depend on the real query service directly rather than resolving
// ILogQueryService/IMetricQueryService and risking wrapping themselves.
// QueryLimitsOptions - ClickHouse per-query execution caps (max_execution_time etc.)
// every query service applies; defaults match the values each used to hard-code, larger
// installs raise them via Query__MaxExecutionSeconds and friends.
builder.Services.Configure<QueryLimitsOptions>(builder.Configuration.GetSection(QueryLimitsOptions.SectionName));
builder.Services.Configure<QueryCacheOptions>(builder.Configuration.GetSection(QueryCacheOptions.SectionName));
builder.Services.AddSingleton<ICacheProvider, RedisCacheProvider>();
builder.Services.AddSingleton<LogQueryService>();
builder.Services.AddSingleton<ILogQueryService>(sp => new CachingLogQueryService(
    sp.GetRequiredService<LogQueryService>(),
    sp.GetRequiredService<ICacheProvider>(),
    sp.GetRequiredService<IOptions<QueryCacheOptions>>(),
    sp.GetRequiredService<TimeProvider>()));
// Factory registration (not a plain AddSingleton<,>) so SpanQueryService's own
// ClickHouse:ClusterMode-gated optimize_skip_unused_shards can be threaded through -
// see its TraceByIdQueryOptions remarks. Same flag as IndexingQueryService below.
builder.Services.AddSingleton<ISpanQueryService>(sp => new SpanQueryService(
    sp.GetRequiredKeyedService<IClickHouseClient>(FlareClickHouse.QueryConnectionName),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<IPromotedAttributeRegistry>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode")));
builder.Services.AddSingleton<MetricQueryService>();
builder.Services.AddSingleton<IMetricQueryService>(sp => new CachingMetricQueryService(
    sp.GetRequiredService<MetricQueryService>(),
    sp.GetRequiredService<ICacheProvider>(),
    sp.GetRequiredService<IOptions<QueryCacheOptions>>(),
    sp.GetRequiredService<TimeProvider>()));
// Prometheus-compatible query API subset (ADR-0109) - a PromQL translator over IMetricQueryService.
builder.Services.AddSingleton<IMetricExemplarService, MetricExemplarService>();
// The flare.release.* release-health metrics (ADR-0250) and the flare.alert.firing / flare.release.deployed annotation
// metrics (ADR-0252) are overlaid for this API only, so the Metrics page and dashboards never list them.
builder.Services.AddSingleton<IAlertFiringHistoryService, AlertFiringHistoryService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(sp => new Flare.Api.Prometheus.PromEvaluator(
    new Flare.Api.Prometheus.AnnotationMetricQueryService(
        new Flare.Api.Prometheus.ReleaseHealthMetricQueryService(
            sp.GetRequiredService<IMetricQueryService>(), sp.GetRequiredService<IAppSessionQueryService>()),
        async ct => (await sp.GetRequiredService<IAlertQueryService>().ListAsync(ct)).Select(r => (r.Id, r.ProjectId)).ToList(),
        sp.GetRequiredService<IAlertFiringHistoryService>(),
        sp.GetRequiredService<IReleaseQueryService>(),
        () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.GetProjectAccess() ?? Flare.Api.Auth.ProjectAccess.Unrestricted,
        sp.GetRequiredService<TimeProvider>()),
    sp.GetRequiredService<IMetricExemplarService>()));
// Loki-compatible log query API subset (ADR-0236) - a LogQL translator straight over the logs table.
builder.Services.AddSingleton<LokiQueryService>();
// ServiceMetricsOptions - the ADR-0030 rollback valve for the pre-aggregated
// service_metrics path; see ServiceOverviewQueryService.GetOverviewAsync.
builder.Services.Configure<ServiceMetricsOptions>(builder.Configuration.GetSection(ServiceMetricsOptions.SectionName));
// ServiceDependencyMetricsOptions - the ADR-0031 rollback valve for the pre-aggregated
// service_dependency_nodes/service_call_breakdown_* paths; see
// ServiceDependencyQueryService.GetGraphAsync/ServiceCallBreakdownQueryService.GetBreakdownAsync.
builder.Services.Configure<ServiceDependencyMetricsOptions>(builder.Configuration.GetSection(ServiceDependencyMetricsOptions.SectionName));
// LlmMetricsOptions - the ADR-0102 rollback valve for the pre-aggregated llm_model_calls path;
// see LlmQueryService.GetModelsAsync.
builder.Services.Configure<LlmMetricsOptions>(builder.Configuration.GetSection(LlmMetricsOptions.SectionName));
builder.Services.AddSingleton<IServiceOverviewQueryService, ServiceOverviewQueryService>();
builder.Services.AddSingleton<IServiceDependencyQueryService, ServiceDependencyQueryService>();
builder.Services.AddSingleton<IServiceCallBreakdownQueryService, ServiceCallBreakdownQueryService>();
builder.Services.AddSingleton<IHostInventoryQueryService, HostInventoryQueryService>();
builder.Services.AddSingleton<IMetricCatalogQueryService, MetricCatalogQueryService>();
builder.Services.AddSingleton<IPodMetricsQueryService, PodMetricsQueryService>();
builder.Services.AddSingleton<IKubernetesInventoryQueryService, KubernetesInventoryQueryService>();
builder.Services.AddSingleton<IExceptionQueryService, ExceptionQueryService>();
builder.Services.AddSingleton<IMessagingQueryService, MessagingQueryService>();
builder.Services.AddSingleton<IExternalApiQueryService, ExternalApiQueryService>();
builder.Services.AddSingleton<IAppSessionQueryService, AppSessionQueryService>();
builder.Services.AddSingleton<IWebReplayQueryService, WebReplayQueryService>();
builder.Services.AddSingleton<IProfileQueryService, ProfileQueryService>();
builder.Services.AddSingleton<ILlmQueryService, LlmQueryService>();
builder.Services.AddSingleton<ITraceFunnelQueryService, TraceFunnelQueryService>();
builder.Services.AddSingleton<INPlusOneQueryService, NPlusOneQueryService>();
builder.Services.AddSingleton<IDbStatementQueryService, DbStatementQueryService>();
builder.Services.AddSingleton<IRuntimeHealthQueryService, RuntimeHealthQueryService>();
builder.Services.AddSingleton<IVersionComparisonQueryService, VersionComparisonQueryService>();
builder.Services.AddSingleton<INotificationSecretProtector, NotificationSecretProtector>();
builder.Services.AddHostedService<NotificationSecretBackfillService>();
// SSO/LDAP secrets and source-link tokens are encrypted by wrapping the Identity stores (ADR-0206); later registrations win.
builder.Services.AddSingleton(sp => new ProtectedEntraSettingsStore(ActivatorUtilities.CreateInstance<DbEntraSettingsStore>(sp), sp.GetRequiredService<INotificationSecretProtector>()));
builder.Services.AddSingleton(sp => new ProtectedOidcSettingsStore(ActivatorUtilities.CreateInstance<DbOidcSettingsStore>(sp), sp.GetRequiredService<INotificationSecretProtector>()));
builder.Services.AddSingleton(sp => new ProtectedLdapSettingsStore(ActivatorUtilities.CreateInstance<DbLdapSettingsStore>(sp), sp.GetRequiredService<INotificationSecretProtector>()));
builder.Services.AddSingleton(sp => new ProtectedSourceLinkStore(ActivatorUtilities.CreateInstance<DbSourceLinkStore>(sp), sp.GetRequiredService<INotificationSecretProtector>()));
builder.Services.AddSingleton(sp => new ProtectedIssueTrackerStore(ActivatorUtilities.CreateInstance<DbIssueTrackerStore>(sp), sp.GetRequiredService<INotificationSecretProtector>()));
builder.Services.AddSingleton<IEntraSettingsStore>(sp => sp.GetRequiredService<ProtectedEntraSettingsStore>());
builder.Services.AddSingleton<IOidcSettingsStore>(sp => sp.GetRequiredService<ProtectedOidcSettingsStore>());
builder.Services.AddSingleton<ILdapSettingsStore>(sp => sp.GetRequiredService<ProtectedLdapSettingsStore>());
builder.Services.AddSingleton<ISourceLinkStore>(sp => sp.GetRequiredService<ProtectedSourceLinkStore>());
builder.Services.AddSingleton<IIssueTrackerStore>(sp => sp.GetRequiredService<ProtectedIssueTrackerStore>());
builder.Services.AddSingleton<IIdentitySecretBackfill>(sp => sp.GetRequiredService<ProtectedEntraSettingsStore>());
builder.Services.AddSingleton<IIdentitySecretBackfill>(sp => sp.GetRequiredService<ProtectedOidcSettingsStore>());
builder.Services.AddSingleton<IIdentitySecretBackfill>(sp => sp.GetRequiredService<ProtectedLdapSettingsStore>());
builder.Services.AddSingleton<IIdentitySecretBackfill>(sp => sp.GetRequiredService<ProtectedSourceLinkStore>());
builder.Services.AddSingleton<IIdentitySecretBackfill>(sp => sp.GetRequiredService<ProtectedIssueTrackerStore>());
builder.Services.AddHostedService<IdentitySecretBackfillService>();
builder.Services.AddSingleton<IAlertQueryService, AlertQueryService>();
builder.Services.AddSingleton<IPipelineRuleQueryService, PipelineRuleQueryService>();
builder.AddGeoIpLookup(); // Rule preview only; Flare.Ingest does the real enrichment (ADR-0293).
builder.Services.AddSingleton<IMetricAttributeRuleQueryService, MetricAttributeRuleQueryService>();
// Managed OTLP forwarding targets + S3 archive settings (ADR-0157), and the status the workers publish to Redis.
builder.Services.AddSingleton<ITelemetryExportQueryService, TelemetryExportQueryService>();
builder.Services.AddSingleton<IRuntimeSettingsQueryService, RuntimeSettingsQueryService>();
builder.Services.AddSingleton<IExportStatusStore, RedisExportStatusStore>();
builder.Services.AddSingleton<ILogMetricQueryService, LogMetricQueryService>();
// Data retention (ADR-0143): factory registration for the same ClickHouse:ClusterMode reason as
// SpanQueryService above - cluster mode alters the `_local` tables ON CLUSTER.
builder.Services.AddSingleton(sp => new RetentionService(
    sp.GetRequiredService<IClickHouseClient>(),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<RetentionService>>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode")));
builder.Services.AddSingleton<IRetentionService>(sp => sp.GetRequiredService<RetentionService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());
// Data-subject erasure and export (ADR-0198): same ClickHouse:ClusterMode factory registration as retention above.
builder.Services.AddSingleton(sp => new ErasureService(
    sp.GetRequiredService<IClickHouseClient>(),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<ErasureService>>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode")));
builder.Services.AddSingleton<IErasureService>(sp => sp.GetRequiredService<ErasureService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ErasureService>());
builder.Services.AddSingleton<IMetricAttributeRuleCoverageService, MetricAttributeRuleCoverageService>();
builder.Services.AddSingleton<ISavedViewQueryService, SavedViewQueryService>();
builder.Services.AddSingleton<IDashboardQueryService, DashboardQueryService>();
builder.Services.AddSingleton<IIngestionStatsQueryService, IngestionStatsQueryService>();
// Per-ingest-key usage for the Ingest Keys page (ADR-0051) - reads the counters Flare.Ingest writes.
builder.Services.AddSingleton<IIngestApiKeyUsageQueryService, IngestApiKeyUsageQueryService>();
// ClickHouse:ClusterMode (same flag ClickHouseMigrationRunner reads below, see
// docs/clustering.md) - lets IndexingQueryService's system.* introspection queries switch
// from single-node-scoped to cluster()/clusterAllReplicas()-scoped. Factory registration
// (not a plain AddSingleton<,>) since the ctor now takes that bool alongside its two
// injected dependencies.
builder.Services.AddSingleton<IUsageQueryService, UsageQueryService>();
builder.Services.AddSingleton<IIndexingQueryService>(sp => new IndexingQueryService(
    sp.GetRequiredService<IClickHouseClient>(),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    sp.GetRequiredService<ILogger<IndexingQueryService>>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode")));

// Promoted attribute columns (ADR-0062, ADR-0063): the registry snapshots every log and
// span filter builder reads, refreshed from system.columns at startup and every 30s so a promotion made
// through another Flare.Api instance reaches this one too. Flare.AlertWorker registers the
// same pair - alert conditions are LogFilters too.
builder.Services.AddSingleton<IPromotedAttributeRegistry, PromotedAttributeRegistry>();
builder.Services.AddHostedService<PromotedAttributeRefreshWorker>();
builder.Services.AddSingleton<IPromotedAttributeAdminService>(sp => new PromotedAttributeAdminService(
    sp.GetRequiredService<IClickHouseClient>(),
    sp.GetRequiredService<IPromotedAttributeRegistry>(),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode")));

// Indexing page's cluster-status panel (Planning.md's "Multi-node scaling" follow-up).
// LogPattern:SharedStore here is display-only - Flare.Api never touches Drain pattern
// matching itself (that's Flare.Ingest's job), this just mirrors the same env var so the
// panel can show whether the deployment actually turned shared pattern-cluster state on,
// rather than the dashboard having no way to know. docker-compose.cluster.yml sets it on
// api alongside ingest-1/ingest-2 for that reason.
builder.Services.AddSingleton<IClusterStatusService>(sp => new ClusterQueryService(
    sp.GetRequiredService<IClickHouseClient>(),
    sp.GetRequiredService<IOptions<QueryLimitsOptions>>(),
    sp.GetRequiredService<ILogger<ClusterQueryService>>(),
    clusterMode: builder.Configuration.GetValue<bool>("ClickHouse:ClusterMode"),
    sharedPatternStoreEnabled: builder.Configuration.GetValue<bool>("LogPattern:SharedStore")));

// Local, minimal read-side copies of Flare.Ingest's pipeline options (StreamKey/
// ConsumerGroup only) - see Flare.Api.Pipeline.LogEventPipelineOptions's remarks for why
// this exists instead of PipelineStreamKeys hardcoding literals, or LiveTailOptions binding
// its own out-of-sync section. Bound from the SAME section names Flare.Ingest binds
// (LogEventPipeline/SpanEventPipeline/MetricEventPipeline), so overriding
// LogEventPipeline__StreamKey (etc.) as an env var reaches both processes if applied to both
// - see .env.example.
builder.Services.Configure<LogEventPipelineOptions>(builder.Configuration.GetSection(LogEventPipelineOptions.SectionName));
builder.Services.Configure<SpanEventPipelineOptions>(builder.Configuration.GetSection(SpanEventPipelineOptions.SectionName));
builder.Services.Configure<MetricEventPipelineOptions>(builder.Configuration.GetSection(MetricEventPipelineOptions.SectionName));
builder.Services.Configure<ProfileEventPipelineOptions>(builder.Configuration.GetSection(ProfileEventPipelineOptions.SectionName));
builder.Services.AddSingleton<PipelineStreamKeys>();

builder.Services.AddSingleton<IPipelineQueryService, PipelineQueryService>();
builder.Services.AddSingleton<IClientDropsQueryService, ClientDropsQueryService>();
builder.Services.Configure<LiveTailOptions>(builder.Configuration.GetSection(LiveTailOptions.SectionName));
builder.Services.AddSingleton<PushSocketLimiter>();
builder.Services.AddSingleton<LogTailBroadcaster>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LogTailBroadcaster>());

// Resources page topology providers (Planning.md's resource-graph item) - both opt-in,
// "absent config = off" like Auth__IngestKeyRequired above, and both publish into the one
// shared registry Endpoints.ResourceGraphEndpoints actually depends on - see
// ResourceGraphSourceRegistry's remarks for why only one is ever expected live per deploy.
builder.Services.AddSingleton<ResourceGraphSourceRegistry>();

// Docker: DockerEngineClient's BaseAddress is only set when DockerResources:ProxyUrl is
// actually configured; DockerContainerPoller itself checks the same option and simply
// never polls when it's unset - see both types' remarks.
builder.Services.Configure<DockerResourcesOptions>(builder.Configuration.GetSection(DockerResourcesOptions.SectionName));
builder.Services.AddHttpClient<DockerEngineClient>((sp, client) =>
{
    var proxyUrl = sp.GetRequiredService<IOptions<DockerResourcesOptions>>().Value.ProxyUrl;
    if (!string.IsNullOrWhiteSpace(proxyUrl))
    {
        client.BaseAddress = new Uri(proxyUrl);
    }
});
builder.Services.AddSingleton<DockerContainerPoller>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DockerContainerPoller>());

// Kubernetes: no typed HttpClient to register - KubernetesResourcePoller builds its own
// IKubernetes client lazily, only once KubernetesResources:Enabled is confirmed true (see
// its remarks for why InClusterConfig() can't be called unconditionally at startup).
builder.Services.Configure<KubernetesResourcesOptions>(builder.Configuration.GetSection(KubernetesResourcesOptions.SectionName));
builder.Services.AddSingleton<KubernetesResourcePoller>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<KubernetesResourcePoller>());

// Resources page's Host overview panel - always-on (no ProxyUrl-shaped opt-in like
// DockerResources above, since this reads Linux /proc directly, nothing external to point
// at). HostStatsPoller itself degrades to an explicit "unavailable" snapshot on non-Linux
// platforms (e.g. Flare.Api running bare on a Mac Aspire dev loop) - see its remarks.
builder.Services.Configure<HostStatsOptions>(builder.Configuration.GetSection(HostStatsOptions.SectionName));
builder.Services.AddSingleton<HostDiskReader>();
builder.Services.AddSingleton<HostStatsPoller>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HostStatsPoller>());

// AlertingOptions/AlertEvaluationWorker itself moved to Flare.AlertWorker (see
// docs-internal/adr/0018-alert-worker-extraction.md) - a Flare.Api deploy/restart no
// longer stops alert evaluation. Everything below is still needed here: AlertQueryService
// (rule CRUD/history, registered above) and every notifier are also used directly by
// AlertEndpoints' /api/alerts/*/send-test routes, an HTTP-triggered real notification
// independent of the poll loop - Flare.AlertWorker reuses these same types via a
// ProjectReference rather than a second copy.
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddSingleton<Flare.Api.Auth.IPasswordResetMailer, Flare.Api.Auth.PasswordResetMailer>();
// The dashboard's public base URL, for the deep link every notifier appends to a fired
// alert - blank (no link) unless an operator sets it. Same "Alerting" section
// AlertingOptions.PollInterval/MaxRulesPerTick bind from in Flare.AlertWorker, via its own
// options class since those two knobs are AlertWorker-only.
builder.Services.Configure<AlertLinkOptions>(builder.Configuration.GetSection(AlertLinkOptions.SectionName));
builder.Services.AddSingleton<IAlertAckLinkSigner, AlertAckLinkSigner>();
builder.Services.AddSingleton<IDashboardRenderTokenSigner, DashboardRenderTokenSigner>();
// Named/typed HttpClients so the webhook/Slack, Telegram, and PagerDuty senders inherit
// AddServiceDefaults()'s ConfigureHttpClientDefaults (resilience handler + service
// discovery) for free. Registered as their own concrete types, not IAlertNotifier -
// CompositeAlertNotifier (the one actually registered as IAlertNotifier below) holds all
// four and picks per-rule which one to delegate to. EmailAlertNotifier gets no typed
// HttpClient - MailKit's SmtpClient is its own socket-based client, not HTTP.
builder.Services.AddFlareMcp(builder.Configuration);
// No redirects: the repo host token must never follow one to another host.
builder.Services.AddHttpClient(Flare.Api.Source.SourceSnippetService.HttpClientName)
    .AddOutboundGuard(allowAutoRedirect: false);
// Creating an issue from /errors sends a write token, so no redirects (ADR-0275); a failed send is never retried (HttpRetryScope.SingleShot in the service).
builder.Services.AddHttpClient(Flare.Api.IssueTracking.IssueCreationService.HttpClientName)
    .AddOutboundGuard(allowAutoRedirect: false);
builder.Services.AddSingleton<Flare.Api.IssueTracking.IIssueCreationService, Flare.Api.IssueTracking.IssueCreationService>();
builder.Services.AddSingleton<Flare.Api.Source.ISourceSnippetService, Flare.Api.Source.SourceSnippetService>();
builder.Services.AddSingleton<Flare.Api.Source.ISuspectCommitService, Flare.Api.Source.SuspectCommitService>();
builder.Services.AddSingleton<Flare.Api.SourceMaps.IStackTraceSymbolicator, Flare.Api.SourceMaps.StackTraceSymbolicator>();
// AI actions (ADR-0103): the standard resilience handler's 10s attempt timeout and retries would
// cut off and re-send a slow, non-idempotent LLM call, so it's removed; the service owns the timeout.
builder.Services.Configure<Flare.Api.Ai.AiOptions>(builder.Configuration.GetSection(Flare.Api.Ai.AiOptions.SectionName));
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is marked experimental
builder.Services.AddHttpClient(Flare.Api.Ai.OpenAiCompatibleLlmClient.HttpClientName)
    .RemoveAllResilienceHandlers()
    .AddOutboundGuard(allowAutoRedirect: false);
#pragma warning restore EXTEXP0001
builder.Services.AddSingleton<Flare.Api.Ai.ILlmClient, Flare.Api.Ai.OpenAiCompatibleLlmClient>();
builder.Services.AddSingleton<Flare.Api.Ai.IExceptionExplainService, Flare.Api.Ai.ExceptionExplainService>();
builder.Services.AddSingleton<Flare.Api.Ai.INlFilterService, Flare.Api.Ai.NlFilterService>();
builder.Services.AddHttpClient<WebhookAlertNotifier>("alert-webhook").AddOutboundGuard();
builder.Services.AddHttpClient<TelegramAlertNotifier>("alert-telegram");
builder.Services.AddHttpClient<PagerDutyAlertNotifier>("alert-pagerduty");
builder.Services.AddHttpClient<TeamsAlertNotifier>("alert-teams").AddOutboundGuard();
builder.Services.AddHttpClient<JiraAlertNotifier>("alert-jira").AddOutboundGuard();
builder.Services.AddHttpClient<IncidentIoAlertNotifier>("alert-incidentio").AddOutboundGuard();
builder.Services.AddHttpClient<JsmOpsAlertNotifier>("alert-jsmops");
builder.Services.AddHttpClient<DiscordAlertNotifier>("alert-discord").AddOutboundGuard();
builder.Services.AddSingleton<EmailAlertNotifier>();
// Registered as its own concrete type (not just IAlertNotifier) so NotificationChannelEndpoints/
// AlertEndpoints's send-test handlers can inject it directly for SendAllAsync - the fan-out
// entrypoint isn't part of the IAlertNotifier interface AlertEvaluationWorker depends on.
builder.Services.AddSingleton<CompositeAlertNotifier>();
builder.Services.AddSingleton<IAlertNotifier>(sp => sp.GetRequiredService<CompositeAlertNotifier>());

// "New version available" notice (ADR-0068) - the one outbound call Flare.Api makes on its
// own, lazily and at most once per UpdateCheck:Interval; UpdateCheck__Enabled=false turns it
// off. GitHub's REST API rejects requests without a User-Agent.
builder.Services.Configure<UpdateCheckOptions>(builder.Configuration.GetSection(UpdateCheckOptions.SectionName));
builder.Services.AddHttpClient(ReleaseCheckService.HttpClientName, client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd($"Flare/{ReleaseCheckService.CurrentVersion}");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
});
builder.Services.AddSingleton<ReleaseCheckService>();
builder.Services.AddSingleton<INotificationChannelQueryService, NotificationChannelQueryService>();
// Maintenance windows (ADR-0055) - CRUD here; AlertEvaluationWorker reads the same table to
// suppress notifications while one is active.
builder.Services.AddSingleton<IMaintenanceWindowQueryService, MaintenanceWindowQueryService>();
// Shared alert notification templates (ADR-0148) - CRUD here; CompositeAlertNotifier resolves them at send time.
builder.Services.AddSingleton<IAlertTemplateQueryService, AlertTemplateQueryService>();
builder.Services.AddSingleton<IOnCallRotationQueryService, OnCallRotationQueryService>();
builder.Services.AddSingleton<IDashboardScheduleQueryService, DashboardScheduleQueryService>();
// Synthetic monitors (ADR-0128) - CRUD here; Flare.AlertWorker runs the probes.
builder.Services.AddSingleton<ISyntheticMonitorQueryService, SyntheticMonitorQueryService>();
// Cron and job check-ins (ADR-0260) - CRUD here; Flare.Ingest takes the pings, Flare.AlertWorker judges them.
builder.Services.AddSingleton<ICheckInMonitorQueryService, CheckInMonitorQueryService>();
builder.Services.AddSingleton<ISloQueryService, SloQueryService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IStatusPageQueryService, StatusPageQueryService>();
builder.Services.AddSingleton<IStatusIncidentQueryService, StatusIncidentQueryService>();
builder.Services.AddSingleton<IStatusIncidentNotifier, StatusIncidentNotifier>();
// Warns notification channels before an ingest key / personal access token expires (ADR-0208). Off until CredentialExpiry:ChannelIds is set.
builder.Services.Configure<CredentialExpiryOptions>(builder.Configuration.GetSection(CredentialExpiryOptions.SectionName));
builder.Services.AddHostedService<CredentialExpiryWorker>();
builder.Services.AddSingleton<IStatusSubscriberQueryService, StatusSubscriberQueryService>();
builder.Services.AddSingleton<IStatusSubscriberMailer, StatusSubscriberMailer>();
builder.Services.AddSingleton<IStatusSubscriptionLinkSigner, StatusSubscriptionLinkSigner>();
builder.Services.AddSingleton<IPublicStatusService, PublicStatusService>();
builder.Services.AddSingleton<IErrorIssueQueryService, ErrorIssueQueryService>();
builder.Services.AddSingleton<IErrorOwnershipQueryService, ErrorOwnershipQueryService>();
builder.Services.AddSingleton<IErrorGroupingQueryService, ErrorGroupingQueryService>();
builder.Services.AddSingleton<IReleaseQueryService, ReleaseQueryService>();

builder.Services.AddOpenApi(o =>
{
    o.AddDocumentTransformer(Flare.Api.OpenApi.FlareOpenApiTransformers.SecuritySchemes(
        builder.Configuration["Auth:CookieName"] ?? "flare_session"));
    o.AddDocumentTransformer(Flare.Api.OpenApi.FlareOpenApiTransformers.Tags());
    // Tag hierarchy (parent/kind/summary) is an OpenAPI 3.2 feature; opt in so 3.1-only consumers keep working.
    if (builder.Configuration.GetValue<bool>("OpenApi:EmitV32"))
    {
        o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_2;
    }
});

// gzip-1 response compression (ADR-0277); ResponseCompression__Enabled=false when a proxy compresses instead.
var responseCompression = builder.Configuration.GetSection(ResponseCompressionSettings.SectionName).Get<ResponseCompressionSettings>()
    ?? new ResponseCompressionSettings();
builder.Services.AddFlareResponseCompression(responseCompression);

// Auth landed - AllowAnyOrigin() is no longer safe now that requests carry a session
// cookie (AllowCredentials() and AllowAnyOrigin() are mutually exclusive by the CORS
// spec/ASP.NET Core's own enforcement anyway, so this couldn't stay permissive even
// unintentionally). Cors:AllowedOrigins must list the dashboard's actual origin(s) -
// e.g. http://localhost:5173 in dev, http://localhost:7777 in docker-compose (dashboard
// and API are different origins even there, so this can't default to same-origin-only).
// Normalized once (trailing slash/path dropped, invalid entries fail startup) and shared
// with every other reader of the list via DI.
var corsAllowedOrigins = CorsAllowedOrigins.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(corsAllowedOrigins);
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .WithOrigins([.. corsAllowedOrigins.Origins])
        .AllowAnyMethod()
        .AllowAnyHeader()
        .AllowCredentials());
});
// The public status endpoints also accept the origin of any enabled page's custom domain (ADR-0165).
builder.Services.AddSingleton<Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyProvider, StatusCorsPolicyProvider>();

var app = builder.Build();

// Apply any pending db/clickhouse/*.sql migrations before mapping any endpoints below
// (they assume the schema already exists) - see ClickHouseMigrationRunner's remarks for
// why docker-entrypoint-initdb.d alone isn't enough once a deployment has real data on
// disk. Safe to run unconditionally on every startup: every migration is idempotent,
// and safe to run from both Flare.Api and Flare.Ingest independently (no ordering
// requirement between them).
//
// ClickHouse:ClusterMode (Planning.md's "Multi-node scaling" item, docs/clustering.md)
// switches to the db/clickhouse-cluster/*.sql schema set instead - set by
// docker-compose.cluster.yml, unset/false everywhere else.
//
// Without ConnectionStrings:clickhousedb this waits for the one-shot migration job instead (ADR-0284),
// reading schema_migrations as flare_app.
await ClickHouseSchemaStartup.ApplyOrWaitAsync(
    app.Services,
    builder.Configuration,
    app.Services.GetRequiredService<IClickHouseClient>(),
    app.Logger,
    CancellationToken.None);

await IdentityMigrationRunner.ApplyAsync(
    app.Services.GetRequiredService<IdentityDbConnectionFactory>(),
    app.Logger,
    CancellationToken.None);

// Optional Identity:Admin:* provisioning (ADR-0117) - after migrations, before serving.
await AdminProvisioner.ApplyAsync(
    app.Services.GetRequiredService<IUserStore>(),
    app.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Admin,
    app.Logger,
    CancellationToken.None,
    app.Services.GetRequiredService<IOptions<AuthOptions>>().Value.PasswordPolicy);

// Demo mode's shared read-only account (ADR-0278) - after the Admin, see DemoProvisioner.
var demoMode = app.Services.GetRequiredService<DemoMode>();
if (demoMode.Enabled)
{
    demoMode.SetUser(await DemoProvisioner.ApplyAsync(app.Services.GetRequiredService<IUserStore>(), demoMode.Options, app.Logger, CancellationToken.None));
    app.Logger.LogWarning("Demo mode is on: visitors without a session browse as the read-only account '{Username}'.", demoMode.Options.Username);
}

// Sub-path hosting (Flare:BasePath / Flare__BasePath, e.g. /flare) - first, so every later
// middleware and endpoint sees the request already split into PathBase + Path. No-op unset.
app.UseFlareBasePath(BasePath.Normalize(builder.Configuration[BasePath.ConfigurationKey]));

// Before everything that writes a body, so error, auth and rate-limit responses are compressed too.
// Responses without a Content-Type (WebSocket 101 upgrades) are never compressed.
app.UseFlareResponseCompression(responseCompression);

// Baseline security headers (ADR-0200) - early so error and CORS-preflight responses carry them too.
app.UseFlareSecurityHeaders(
    builder.Configuration.GetSection(SecurityHeadersOptions.SectionName).Get<SecurityHeadersOptions>() ?? new SecurityHeadersOptions(),
    app.Environment.IsDevelopment());

app.UseCors();
app.UseWebSockets();

// Must come after UseCors() (so a CORS preflight OPTIONS request isn't itself
// auth-challenged) and before every Map*Endpoints() call below.
app.UseAuthentication();
// Demo mode (ADR-0278): sessionless requests become the read-only demo Viewer, whose writes are refused.
// Between the two so authorization evaluates that principal like any other.
if (demoMode.Enabled)
{
    app.UseMiddleware<DemoMiddleware>();
}
app.UseAuthorization();
// After UseAuthorization() - the PatRateLimit policy's partition-key factory reads
// HttpContext.User, which only authentication middleware populates.
app.UseRateLimiter();
// Charges ClickHouse queries to the caller's quota key and maps QUOTA_EXCEEDED to 429 (ADR-0286).
app.UseMiddleware<ClickHouseQuotaMiddleware>();
// Restricts non-admin callers to their projects' services (ADR-0123).
app.UseMiddleware<ProjectScopeMiddleware>();
// After authentication + authorization so the actor is known and rejected requests are never
// recorded; wraps the endpoint so it can read the final status code (ADR-0079).
app.UseMiddleware<AuditMiddleware>();

app.MapDefaultEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Unauthenticated by design - a client can't have a session yet when calling these.
app.MapAuthEndpoints();
// Signed acknowledge links from alert notifications (ADR-0127): the token is the credential, so no session is needed.
app.MapAlertAckLinkEndpoints();
// Public status pages (ADR-0158): served to anyone while a page is enabled; nothing internal in the response.
app.MapPublicStatusEndpoints();
app.MapStatusSubscriptionEndpoints();
// Slack button clicks and PagerDuty ack events (ADR-0138): the request signature is the credential; 404 until a secret is configured.
app.MapAlertAckIntegrationEndpoints();
app.MapEntraAuthEndpoints();
app.MapLdapAuthEndpoints();
app.MapOidcAuthEndpoints();
app.MapProxyAuthLoginEndpoints();

// MapGroup("") is a routing no-op (empty prefix) used purely to get a convention
// builder to hang RequireAuthorization() off of - every Map*Endpoints() call below is
// itself just `this IEndpointRouteBuilder endpoints => ... return endpoints;`, so
// mapping them onto this group (rather than directly onto `app`) makes their routes
// inherit the group's authorization requirement with no changes needed in any of those
// endpoint files.
var authenticatedRoutes = app.MapGroup("").RequireAuthorization().RequireRateLimiting(PatRateLimitPolicy);
// Demo mode (ADR-0278) refuses every non-GET request from the demo user unless the endpoint is
// tagged AllowInDemo. Everything on queryRoutes only reads - its POSTs are searches with structured
// filter bodies - so it carries the tag; the self-service writes a Viewer may otherwise make (saved
// views, dashboard pins, preferences, AI calls) stay on authenticatedRoutes, untagged.
var queryRoutes = authenticatedRoutes.MapGroup("").AllowInDemo();
queryRoutes.MapLogsEndpoints();
queryRoutes.MapLogTailEndpoints();
queryRoutes.MapSpanEndpoints();
queryRoutes.MapMetricsEndpoints();
queryRoutes.MapPrometheusEndpoints();
// Tempo-compatible trace API subset (ADR-0217) under /tempo, over ISpanQueryService.
queryRoutes.MapTempoEndpoints();
// Loki-compatible log API subset (ADR-0236) under /loki/api/v1.
queryRoutes.MapLokiEndpoints();
queryRoutes.MapServicesEndpoints();
queryRoutes.MapSourceLinkReadEndpoints();
queryRoutes.MapIssueTrackerReadEndpoints();
queryRoutes.MapSourceMapReadEndpoints();
authenticatedRoutes.MapAiEndpoints();
queryRoutes.MapCheckInMonitorReadEndpoints();
queryRoutes.MapHostInventoryEndpoints();
queryRoutes.MapMetricCatalogEndpoints();
queryRoutes.MapPodMetricsEndpoints();
queryRoutes.MapKubernetesInventoryEndpoints();
queryRoutes.MapExceptionEndpoints();
queryRoutes.MapErrorIssueReadEndpoints();
queryRoutes.MapErrorOwnershipReadEndpoints();
queryRoutes.MapErrorGroupingReadEndpoints();
queryRoutes.MapReleaseReadEndpoints();
queryRoutes.MapMessagingEndpoints();
queryRoutes.MapExternalApiEndpoints();
queryRoutes.MapAppSessionEndpoints();
queryRoutes.MapWebReplayEndpoints();
queryRoutes.MapProfileEndpoints();
queryRoutes.MapLlmEndpoints();
queryRoutes.MapTraceFunnelEndpoints();
queryRoutes.MapNPlusOneEndpoints();
queryRoutes.MapDbStatementEndpoints();
authenticatedRoutes.MapSavedViewEndpoints();
authenticatedRoutes.MapMyProjectEndpoints();
authenticatedRoutes.MapDashboardEndpoints();
authenticatedRoutes.MapUserPreferencesEndpoints();
// Instance defaults for those preferences (ADR-0291): every dashboard reads them; writing is Admin-only below.
queryRoutes.MapUiDefaultsReadEndpoints();
queryRoutes.MapIngestionEndpoints();
queryRoutes.MapPipelineEndpoints();
queryRoutes.MapIndexingEndpoints();
// Archive status holds no secrets and feeds the Ingestion page (ADR-0157); the targets/settings are Admin-only below.
queryRoutes.MapTelemetryExportStatusEndpoints();
queryRoutes.MapResourceGraphEndpoints();
queryRoutes.MapHostStatsEndpoints();
queryRoutes.MapVersionEndpoints();
queryRoutes.MapSloReadEndpoints();

// Self-service, unlike ingest API keys below - see PersonalAccessTokenEndpoints' own
// remarks for why any authenticated Viewer-and-up (not RequireMember/RequireAdmin) can
// mint one of these for themselves.
authenticatedRoutes.MapPersonalAccessTokenEndpoints();
authenticatedRoutes.MapSessionEndpoints();

// MCP over streamable HTTP. Authenticated like the REST routes it wraps but deliberately NOT
// in authenticatedRoutes: each tool call re-enters /api/* over loopback with the caller's
// Bearer token, so that inner request is what the PAT rate limit should count.
app.MapGroup("").RequireAuthorization().MapFlareMcp();

// Alert rule CRUD/test-fire is mutating and can page people - Member/Admin only, unlike
// every other (read-only) endpoint group above which just needs any authenticated user.
var memberRoutes = app.MapGroup("").RequireAuthorization(AuthorizationPolicies.RequireMember);
memberRoutes.MapAlertEndpoints();
// Same Member/Admin-only rationale as MapAlertEndpoints above - a channel holds a live
// webhook/bot-token/routing-key secret and its "send test" action pages people too.
memberRoutes.MapNotificationChannelEndpoints();
// Same Member/Admin-only rationale as MapAlertEndpoints above - a maintenance window silences
// alert notifications.
memberRoutes.MapMaintenanceWindowEndpoints();
// Same Member/Admin-only rationale - a template decides what every alert notification says.
memberRoutes.MapAlertTemplateEndpoints();
// Same Member/Admin-only rationale - a rotation chooses who an escalation pages.
memberRoutes.MapOnCallRotationEndpoints();
// Same Member/Admin-only rationale - a schedule makes this server email a rendered dashboard to the addresses it names.
memberRoutes.MapDashboardScheduleEndpoints();
// Same Member/Admin-only rationale - a monitor makes this server send requests to the target it names.
memberRoutes.MapSyntheticMonitorEndpoints();
memberRoutes.MapCheckInMonitorWriteEndpoints();
// Same Member/Admin-only rationale - an SLO's burn-rate rules page people; reads are on authenticatedRoutes.
memberRoutes.MapSloWriteEndpoints();
// Same Member/Admin-only rationale - ignoring an error group silences exception-count alert rules.
memberRoutes.MapErrorIssueWriteEndpoints();
memberRoutes.MapErrorOwnershipWriteEndpoints();
memberRoutes.MapErrorGroupingWriteEndpoints();
// Same Member/Admin-only rationale - a release marker is written by a deploy pipeline, not read-only.
memberRoutes.MapReleaseWriteEndpoints();
// Same Member/Admin-only rationale as MapAlertEndpoints above - a pipeline rule mutates
// every future log's Body/attributes at ingest, not just something read-only.
memberRoutes.MapPipelineRuleEndpoints();
// Same Member/Admin-only rationale - a metric attribute rule permanently strips attributes from
// every future matching data point at ingest.
memberRoutes.MapMetricAttributeRuleEndpoints();
// Same Member/Admin-only rationale - a log metric writes a new metric at ingest and every group-by key adds series.
memberRoutes.MapLogMetricEndpoints();
memberRoutes.MapRetentionReadEndpoints();
// Reading the PII-redaction override is open to members (they manage the pipeline rules it sits beside); writing is Admin-only below.
memberRoutes.MapRuntimeSettingsReadEndpoints();

// Ingest API key issuance/revocation is Admin-only - a leaked key lets any caller ingest
// telemetry as this Flare instance, so this isn't something a Member should be able to
// self-service.
var adminRoutes = app.MapGroup("").RequireAuthorization(AuthorizationPolicies.RequireAdmin);
adminRoutes.MapIngestApiKeyEndpoints();
adminRoutes.MapUsageEndpoints();
// Publishing a status page exposes health data to anyone with the URL (ADR-0158).
adminRoutes.MapStatusPageAdminEndpoints();
adminRoutes.MapStatusSubscriberAdminEndpoints();
adminRoutes.MapAuditLogEndpoints();
adminRoutes.MapUserEndpoints();
adminRoutes.MapServiceAccountEndpoints();
adminRoutes.MapEntraSettingsEndpoints();
adminRoutes.MapLdapSettingsEndpoints();
adminRoutes.MapOidcSettingsEndpoints();
adminRoutes.MapProxyAuthSettingsEndpoints();
adminRoutes.MapAuthSettingsEndpoints();
// SSO group -> role/project rules (ADR-0292): decides who gets access to what, so Admin-only to read as well.
adminRoutes.MapSsoGroupMappingEndpoints();
// Mutating a service's Apdex threshold is a global, cross-user setting - same
// Admin-only reasoning as the settings endpoints above. Reading it (GET
// /api/services/apdex-thresholds) stays on authenticatedRoutes via MapServicesEndpoints,
// alongside the rest of the Services tab - any Viewer needs it to render the tab's Apdex
// column tooltip.
adminRoutes.MapApdexThresholdEndpoints();
// Changing retention deletes data - Admin-only; reading it (above) is open to members.
adminRoutes.MapRetentionWriteEndpoints();
// Flipping managed PII redaction changes what every future event stores (ADR-0210); UI defaults apply to every
// user without saved preferences (ADR-0291).
adminRoutes.MapRuntimeSettingsWriteEndpoints();
// Data-subject export reads, and erasure deletes, personal data across every service (ADR-0198).
adminRoutes.MapErasureEndpoints();
// Forwarding targets and archive settings hold destination credentials and ship all telemetry out (ADR-0157).
adminRoutes.MapTelemetryExportAdminEndpoints();
// Same reasoning for source-repo links - they change where every user's stack-trace links
// point. Reading stays on authenticatedRoutes (ADR-0095).
adminRoutes.MapSourceLinkWriteEndpoints();
// Issue tracker config (ADR-0274) likewise changes where every user's "new issue" link points.
adminRoutes.MapIssueTrackerWriteEndpoints();
// Source-map upload/delete (ADR-0152): changes what every user sees on /errors, and is what CI calls.
adminRoutes.MapSourceMapWriteEndpoints();
// Projects (ADR-0123): admin-managed service boundaries + per-project member roles.
adminRoutes.MapProjectEndpoints();
// Same reasoning for a metric's unit/description override - it changes what every user sees
// for that metric. Reading needs no route of its own: the catalog and /api/metrics/names
// return the overridden values (ADR-0065).
adminRoutes.MapMetricMetadataOverrideEndpoints();
adminRoutes.MapLlmPriceEndpoints();
// Promoting/demoting an attribute column is ALTER TABLE on logs/spans - schema DDL affecting
// every user's queries and every future insert, so Admin-only. Listing stays on
// authenticatedRoutes via MapIndexingEndpoints.
adminRoutes.MapPromotedAttributeAdminEndpoints();

app.Run();
