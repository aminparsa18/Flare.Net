# Flare.Maui

.NET MAUI client for [Flare](https://github.com/aminparsa18/Flare.Net). One call sends traces, logs and
metrics over OTLP/HTTP, retries from disk after a restart, and reports unhandled exceptions.

```csharp
var builder = MauiApp.CreateBuilder();
builder.UseMauiApp<App>()
       .UseFlare(o =>
       {
           o.Endpoint = new Uri("https://flare.example.com:4318");
           o.ServiceName = "my-maui-app";
           o.IngestKey = "<key pinned to my-maui-app>"; // ships in the binary: treat as public
       });
```

What it does: `service.*`, `os.*`, `device.*` and `app.build` resource attributes (no device id), a per-launch
`session.id` on every span and `ILogger` log record (logs also flush when the app goes to the background), `HttpClient` spans with `traceparent` propagation, a `navigation` span per Shell
navigation, `app.unhandled_exception` spans for `AppDomain` and unobserved-task exceptions, and a flush when the
app goes to the background. Design: [ADR-0166](../../docs-internal/adr/0166-maui-sdk.md). Setup, ingest-key
advice and limits: [Send telemetry from a MAUI app](../../docs/how-to/instrument/send-maui-telemetry.md).

Breadcrumbs (lifecycle, taps, pages, log lines; [ADR-0172](../../docs-internal/adr/0172-maui-breadcrumbs.md)) appear on the
session timeline; `o.IncludeTextInBreadcrumbs` / `o.IncludeTitleInBreadcrumbs` are off by default (PII), and
`FlareMaui.AddBreadcrumb(category, message)` adds your own.

Network: every `HttpClient` call adds an `http` breadcrumb (method, host, path, status, size, time; no query string),
sizes on the span from `Content-Length`, and `network.offline = true` on a failure with no internet access
([ADR-0190](../../docs-internal/adr/0190-maui-network-breadcrumbs.md)).

Hangs: a watchdog posts a ping to the UI thread and reports an `app.hang` span (error status, backdated to when
the thread stopped answering) if it is blocked for `AppHangThreshold` (default 2 s, minimum 500 ms). It is paused in
the background; `DetectAppHangs = false` turns it off. On Android the span carries `hang.stacktrace` (the blocked thread's Java stack); iOS cannot read another
thread's stack ([ADR-0173](../../docs-internal/adr/0173-maui-app-hang-detection.md),
[ADR-0179](../../docs-internal/adr/0179-maui-hang-stacks.md)).

Performance (`o.TracePerformance`, on by default): an `app.start` span (cold from process start on Android or from
`UseFlare` on iOS; warm from returning to the foreground), a `screen.load` span per Shell navigation and a
`screen.frames` span per screen visit with slow and frozen frame counts (`SlowFrameThreshold` 20 ms,
`FrozenFrameThreshold` 700 ms). The Sessions page shows them per screen
([ADR-0180](../../docs-internal/adr/0180-maui-mobile-performance.md)). On Android a slow `screen.load` (500 ms,
`ProfileSlowLoadThreshold`) also carries sampled UI-thread stacks in `profile.stacks`
([ADR-0181](../../docs-internal/adr/0181-maui-slow-load-profiles.md)).

Error screenshots are opt-in (`o.CaptureScreenshotOnError = true`): the current page is captured when an exception is
reported, uploaded to `/v1/screenshots` and shown on the session timeline. A screenshot can contain anything on screen
([ADR-0174](../../docs-internal/adr/0174-maui-error-screenshots.md)).

Session replay-lite is opt-in too (`o.ScreenshotInterval = TimeSpan.FromSeconds(10)`, at least 5 s): the foreground page is
uploaded on that schedule, up to `MaxReplayScreenshots` (120) per launch, and the Sessions page plays the frames back above
the timeline. Text inputs are hidden in every screenshot (`MaskTextInputs`, on by default; a password `Entry` always), and
`FlareMask.IsMasked` hides any other view ([ADR-0192](../../docs-internal/adr/0192-maui-session-replay-lite.md)).

User feedback: `await FlareFeedback.PromptAsync(page)` shows a "report a problem" dialog, and
`FlareMaui.SendFeedbackAsync(message, email, name)` sends one from your own form. The message goes to `/v1/feedback` with
the session id and appears in the Sessions > Feedback inbox ([ADR-0193](../../docs-internal/adr/0193-maui-user-feedback.md)).

Your own spans and metrics: add the source/meter name to `o.AdditionalSources` / `o.AdditionalMeters`.
`o.ReportDroppedTelemetry = true` also exports the SDK's counts of spans and log records the app dropped before sending
(experimental `otel.sdk.experimental` meter), shown on the Ingestion page under "Dropped in the app".
`FlareMaui.RecordException(ex)` reports an exception you handled. `FlareMaui.Tracing` and `.Metering` expose the
providers.

Native crashes (a SIGSEGV, an Android ANR or low-memory kill, an iOS watchdog termination) are reported on the next
launch from Android `ApplicationExitInfo` (Android 11+) and iOS MetricKit (iOS 14+), as `app.unhandled_exception`
spans in the earlier session so release health counts them. `o.CaptureNativeCrashes = false` turns it off. It keeps a
small journal of the last ten launches in `flare/runs.json` under the app data directory.
Android native-crash tombstones (protobuf on Android 12+) and MetricKit call stacks are rendered to readable frames;
iOS frames carry binary offsets for server-side dSYM symbolication.

Not yet: Windows.

Trimmed Release builds: the .NET iOS SDK defaults `MetricsSupport` and `HttpActivityPropagationSupport` to `false` in
optimized builds, which would drop every `Meter` (including the app's own) and all `HttpClient` spans. The package
ships `buildTransitive/Flare.Maui.props`, which sets both to `true` unless the app has already chosen a value. A project
reference does not import it, so import the file by hand (the example app does).

## Build

Needs the MAUI workloads (`dotnet workload install maui`), so it is not in `Flare.slnx`:

```bash
dotnet build Flare.Maui.slnx
dotnet test --project src/Flare.Maui.Tests
```

## Tests

`Flare.Maui.Tests` covers the MAUI-free core on plain `net11.0`: option validation, endpoint building, resource
attributes, the session processor, the exception reporter, and an end-to-end provider run against an in-process
HTTP listener. The `UseFlare` glue (lifecycle events, Shell hook) needs a device or emulator and is verified by
running an app.
