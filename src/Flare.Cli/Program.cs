using System.Reflection;
using Flare.Cli.Commands;
using Flare.Cli.Internal;
using Spectre.Console.Cli;

var app = new CommandApp();

app.Configure(config =>
{
    config.SetApplicationName("flare");

    var version = typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(Program).Assembly.GetName().Version?.ToString()
        ?? "unknown";
    config.SetApplicationVersion(version);
    config.SetHelpProvider(new DocsLinkHelpProvider(config.Settings));

    config.AddCommand<StartCommand>("start")
        .WithDescription("Start the standing Flare stack (first run also initializes ~/.flare/).");
    config.AddCommand<StopCommand>("stop")
        .WithDescription("Stop the stack without removing data volumes - a pause, not a teardown.");
    config.AddCommand<StatusCommand>("status")
        .WithDescription("Show the stack's current health/state.");
    config.AddCommand<IngestionCommand>("ingestion")
        .WithDescription("Show OTLP ingestion health: verdict, rates, receivers, pipeline buffers/flush workers.");
    config.AddCommand<OpenCommand>("open")
        .WithDescription("Open the dashboard in your default browser.");
    config.AddCommand<McpCommand>("mcp")
        .WithDescription("Run a Model Context Protocol server over stdio so AI assistants (Claude Code, Cursor, VS Code) can query Flare.");
    config.AddCommand<TailCommand>("tail")
        .WithDescription("Live-tail structured log events (filterable by service/level/trace/search).");
    config.AddCommand<SearchCommand>("search")
        .WithDescription("One-shot log search (filterable by service/level/trace/search/since).");
    config.AddCommand<ExportCommand>("export")
        .WithDescription("Export a time range of log events to NDJSON or CSV.");
    config.AddCommand<TracesCommand>("traces")
        .WithDescription("Search recent traces (filterable by service/status/kind/duration/trace-id).");
    config.AddCommand<TraceCommand>("trace")
        .WithDescription("Render one trace as a text waterfall.");
    config.AddCommand<MetricsCommand>("metrics")
        .WithDescription("List discoverable metrics (filterable by service/since).");
    config.AddCommand<MetricCommand>("metric")
        .WithDescription("Chart one metric as ASCII sparklines.");
    // Branches: the lambda's IConfigurator<T> sets the branch's own description (`SetDescription`),
    // which `flare --help` shows in its COMMANDS list.
    config.AddBranch("alerts", alerts =>
    {
        alerts.SetDescription("List, test, acknowledge and export alert rules.");
        alerts.AddCommand<AlertsListCommand>("list")
            .WithDescription("List saved alert rules.");
        alerts.AddCommand<AlertsHistoryCommand>("history")
            .WithDescription("Show a rule's recent fired/resolved events, with the AI incident summary when there is one.");
        alerts.AddCommand<AlertsTestCommand>("test")
            .WithDescription("Dry-run fire a saved alert rule (ignores cooldown, sends no notification).");
        alerts.AddCommand<AlertsSendTestCommand>("send-test")
            .WithDescription("Send a real test notification through a saved alert rule's configured channel.");
        alerts.AddCommand<AlertsExportCommand>("export")
            .WithDescription("Export every alert rule as portable JSON (channels/SLOs by name, no ids or credentials).");
        alerts.AddCommand<AlertsImportCommand>("import")
            .WithDescription("Import rules from a `flare alerts export` file (--dry-run to preview; existing names are skipped).");
        alerts.AddCommand<AlertsAckCommand>("ack")
            .WithDescription("Acknowledge a firing rule's incident (stops re-notifications and escalation).");
        alerts.AddCommand<AlertsSnoozeCommand>("snooze")
            .WithDescription("Snooze a firing rule's re-notifications for N minutes (does not stop escalation).");
        alerts.AddCommand<AlertsUnackCommand>("unack")
            .WithDescription("Clear a rule's acknowledgement or snooze.");
    });
    config.AddBranch("config", configBranch =>
    {
        configBranch.SetDescription("Export or import Flare's configuration (alerts, channels, SLOs, pipeline rules, ...) as one JSON file.");
        configBranch.AddCommand<ConfigExportCommand>("export")
            .WithDescription("Export alerts, channels, SLOs, pipeline rules, maintenance windows, metric attribute rules and ingest-key limits as one portable JSON file (by-name references, credentials as ${ENV_VAR}).");
        configBranch.AddCommand<ConfigApplyCommand>("apply")
            .WithDescription("Create or update everything in a `flare config export` file (matched by name; --dry-run to preview; nothing is deleted).");
    });
    config.AddBranch("apikey", apikey =>
    {
        apikey.SetDescription("Create and restrict ingest API keys.");
        apikey.AddCommand<ApiKeyCreateCommand>("create")
            .WithDescription("Create a new ingest API key (optionally restricted to --origin/--service).");
        apikey.AddCommand<ApiKeyScopeCommand>("scope")
            .WithDescription("Restrict an ingest key to browser origins and/or services.");
    });
    config.AddBranch("sourcemaps", sourcemaps =>
    {
        sourcemaps.SetDescription("Upload and manage source maps and debug symbols for readable stack traces.");
        sourcemaps.AddCommand<SourceMapsUploadCommand>("upload")
            .WithDescription("Upload JavaScript source maps so browser stack traces on /errors show original sources.");
        sourcemaps.AddCommand<SourceMapsUploadDotnetCommand>("upload-dotnet")
            .WithDescription("Upload .NET assembly symbols (dll + portable PDB) so trimmed/AOT MAUI stack traces show source lines.");
        sourcemaps.AddCommand<SourceMapsUploadNativeCommand>("upload-native")
            .WithDescription("Upload Native AOT debug symbols (.dSYM) so AOT stack traces show source lines.");
        sourcemaps.AddCommand<SourceMapsListCommand>("list")
            .WithDescription("List uploaded source maps.");
        sourcemaps.AddCommand<SourceMapsDeleteCommand>("delete")
            .WithDescription("Delete a release's source maps (or one bundle's).");
    });
    config.AddBranch("releases", releases =>
    {
        releases.SetDescription("List and mark releases.");
        releases.AddCommand<ReleasesListCommand>("list")
            .WithDescription("List marked releases (with --service: new error groups each version introduced).");
        releases.AddCommand<ReleasesMarkCommand>("mark")
            .WithDescription("Mark a service version as deployed (version, commit, link, deploy time).");
        releases.AddCommand<ReleasesDeleteCommand>("delete")
            .WithDescription("Remove a release marker.");
    });
    config.AddBranch("notification-channels", notificationChannels =>
    {
        notificationChannels.SetDescription("Manage alert notification channels (Slack, email, webhooks, ...).");
        notificationChannels.AddCommand<NotificationChannelsListCommand>("list")
            .WithDescription("List saved notification channels.");
        notificationChannels.AddCommand<NotificationChannelsCreateCommand>("create")
            .WithDescription("Create a new notification channel.");
        notificationChannels.AddCommand<NotificationChannelsUpdateCommand>("update")
            .WithDescription("Update an existing notification channel.");
        notificationChannels.AddCommand<NotificationChannelsDeleteCommand>("delete")
            .WithDescription("Delete a notification channel.");
        notificationChannels.AddCommand<NotificationChannelsSendTestCommand>("send-test")
            .WithDescription("Send a real test notification through a saved channel.");
    });
    config.AddBranch("alert-templates", alertTemplates =>
    {
        alertTemplates.SetDescription("Manage alert notification templates.");
        alertTemplates.AddCommand<AlertTemplatesListCommand>("list")
            .WithDescription("List shared alert notification templates.");
        alertTemplates.AddCommand<AlertTemplatesCreateCommand>("create")
            .WithDescription("Create a shared notification template.");
        alertTemplates.AddCommand<AlertTemplatesUpdateCommand>("update")
            .WithDescription("Update a template (only the options you pass change).");
        alertTemplates.AddCommand<AlertTemplatesDeleteCommand>("delete")
            .WithDescription("Delete a template (refused while rules use it).");
    });
    config.AddBranch("synthetic-monitors", syntheticMonitors =>
    {
        syntheticMonitors.SetDescription("Manage synthetic (uptime) monitors.");
        syntheticMonitors.AddCommand<SyntheticMonitorsListCommand>("list")
            .WithDescription("List synthetic monitors with their latest result.");
        syntheticMonitors.AddCommand<SyntheticMonitorsCreateCommand>("create")
            .WithDescription("Create an HTTP, TCP or TLS probe.");
        syntheticMonitors.AddCommand<SyntheticMonitorsUpdateCommand>("update")
            .WithDescription("Update a monitor (only the options you pass change).");
        syntheticMonitors.AddCommand<SyntheticMonitorsDeleteCommand>("delete")
            .WithDescription("Delete a monitor.");
    });
    config.AddBranch("checkin-monitors", checkInMonitors =>
    {
        checkInMonitors.SetDescription("Manage cron/job check-in monitors.");
        checkInMonitors.AddCommand<CheckInMonitorsListCommand>("list")
            .WithDescription("List cron and job check-in monitors with their state.");
        checkInMonitors.AddCommand<CheckInMonitorsCreateCommand>("create")
            .WithDescription("Create a check-in monitor for a scheduled job.");
        checkInMonitors.AddCommand<CheckInMonitorsUpdateCommand>("update")
            .WithDescription("Update a monitor (only the options you pass change).");
        checkInMonitors.AddCommand<CheckInMonitorsDeleteCommand>("delete")
            .WithDescription("Delete a monitor.");
    });
    config.AddBranch("status-pages", statusPages =>
    {
        statusPages.SetDescription("Manage public status pages, their incidents and subscribers.");
        statusPages.AddCommand<StatusPagesListCommand>("list")
            .WithDescription("List public status pages.");
        statusPages.AddCommand<StatusPagesCreateCommand>("create")
            .WithDescription("Create a status page (unpublished until --enabled true).");
        statusPages.AddCommand<StatusPagesUpdateCommand>("update")
            .WithDescription("Update a status page (only the options you pass change).");
        statusPages.AddCommand<StatusPagesDeleteCommand>("delete")
            .WithDescription("Delete a status page.");
        statusPages.AddBranch("incidents", incidents =>
        {
            incidents.SetDescription("Open, update and list a status page's incidents.");
            incidents.AddCommand<StatusIncidentsListCommand>("list")
                .WithDescription("List a status page's incidents.");
            incidents.AddCommand<StatusIncidentsOpenCommand>("open")
                .WithDescription("Open an incident with its first update.");
            incidents.AddCommand<StatusIncidentsUpdateCommand>("update")
                .WithDescription("Post an update to an incident (Resolved closes it).");
            incidents.AddCommand<StatusIncidentsDeleteCommand>("delete")
                .WithDescription("Delete an incident.");
        });
        statusPages.AddBranch("subscribers", subscribers =>
        {
            subscribers.SetDescription("List and remove a status page's subscribers.");
            subscribers.AddCommand<StatusSubscribersListCommand>("list")
                .WithDescription("List a status page's visitor email subscribers.");
            subscribers.AddCommand<StatusSubscribersRemoveCommand>("remove")
                .WithDescription("Remove a subscriber.");
        });
    });
    config.AddBranch("retention", retention =>
    {
        retention.SetDescription("Show or set data retention per signal.");
        retention.AddCommand<RetentionShowCommand>("show")
            .WithDescription("Show data retention per signal, as ClickHouse has it now.");
        retention.AddCommand<RetentionSetCommand>("set")
            .WithDescription("Set a signal's retention, cold-storage tiering and per-resource rules (admin).");
    });
    config.AddBranch("erasure", erasure =>
    {
        erasure.SetDescription("Find, export or delete a data subject's telemetry.");
        erasure.AddCommand<ErasurePreviewCommand>("preview")
            .WithDescription("Dry run: count the rows a data subject's identifiers match in every table (admin).");
        erasure.AddCommand<ErasureRunCommand>("run")
            .WithDescription("Permanently delete a data subject's telemetry (admin). Requires --confirm.");
        erasure.AddCommand<ErasureStatusCommand>("status")
            .WithDescription("Show erasure requests and their delete progress.");
        erasure.AddCommand<ErasureExportCommand>("export")
            .WithDescription("Export a data subject's telemetry as NDJSON (admin).");
    });
    config.AddBranch("forwarding", forwarding =>
    {
        forwarding.SetDescription("Manage telemetry forwarding to other OTLP backends.");
        forwarding.AddCommand<ForwardingListCommand>("list")
            .WithDescription("List managed OTLP forwarding targets (admin).");
        forwarding.AddCommand<ForwardingCreateCommand>("create")
            .WithDescription("Create a forwarding target that copies incoming telemetry to another OTLP endpoint.");
        forwarding.AddCommand<ForwardingUpdateCommand>("update")
            .WithDescription("Update a forwarding target (only the options you pass change).");
        forwarding.AddCommand<ForwardingDeleteCommand>("delete")
            .WithDescription("Delete a forwarding target and its queue.");
        forwarding.AddCommand<ForwardingStatusCommand>("status")
            .WithDescription("Show queue depth and delivery counters per forwarding target.");
    });
    config.AddBranch("archive", archive =>
    {
        archive.SetDescription("Configure and check the S3 archive.");
        archive.AddCommand<ArchiveShowCommand>("show")
            .WithDescription("Show the saved S3 archive settings (keys masked).");
        archive.AddCommand<ArchiveSetCommand>("set")
            .WithDescription("Save S3 archive settings (only the options you pass change after the first save).");
        archive.AddCommand<ArchiveResetCommand>("reset")
            .WithDescription("Delete the saved settings so the archive follows configuration again.");
        archive.AddCommand<ArchiveStatusCommand>("status")
            .WithDescription("Show the last exported hour and any error per archived table.");
    });
    config.AddBranch("instances", instances =>
    {
        instances.SetDescription("List the Flare instances on this machine.");
        instances.AddCommand<InstancesListCommand>("list")
            .WithDescription("List every Flare instance on this machine (default plus any named ones).");
    });
    config.AddCommand<UpdateCommand>("update")
        .WithDescription("Pull the latest images for the pinned tag and recreate containers. --tag <TAG> moves the pin itself first.");
    config.AddCommand<LogsCommand>("logs")
        .WithDescription("Show or follow container logs.");
    config.AddCommand<DoctorCommand>("doctor")
        .WithDescription("Run read-only diagnostics against Docker and the stack.");
    config.AddCommand<DestroyCommand>("destroy")
        .WithDescription("Remove containers AND data volumes. Destructive - requires --yes.");
});

return await app.RunAsync(args);
