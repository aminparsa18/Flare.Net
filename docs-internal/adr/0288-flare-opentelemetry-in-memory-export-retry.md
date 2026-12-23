# ADR-0288: Flare.OpenTelemetry turns on the exporter's in-memory retry

Status: Accepted

Date: 2026-12-23

## Context

Flare.Ingest answers a key over its limit (ADR-0051) with the OTLP throttling response: HTTP
`429` with `Retry-After`, or a trailers-only gRPC `RESOURCE_EXHAUSTED` with `RetryInfo`. Since
1.22.0 the OpenTelemetry .NET exporter's retry reads both
([opentelemetry-dotnet#8215](https://github.com/open-telemetry/opentelemetry-dotnet/pull/8215)),
but retry is off unless `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY` is `in_memory` or `disk`. Without
it every failed export is dropped, including the ones that a restart of Flare.Ingest or a `503`
causes.

Three facts from the 1.22.0 source (`OtlpRetry`, `OtlpExporterRetryTransmissionHandler`,
`ExperimentalOptions`, tag `core-1.22.0`) shape the choice:

- **In-memory retry never outlasts the export deadline** (`TimeoutMilliseconds`, 10 seconds by
  default). A throttle delay that would pass the deadline drops the batch at once, without
  waiting. Flare's `Retry-After` is the time to the next UTC minute for a per-minute limit (1 to
  60 seconds) and to UTC midnight for a daily one, so in-memory retry saves a throttled batch
  only near the end of a minute, and never for a daily limit. It does cover transient failures:
  gRPC `UNAVAILABLE`, `ABORTED` and `DEADLINE_EXCEEDED`, HTTP `408`, `429`, `502`, `503` and
  `504`, and connection errors.
- **The switch is read from the app's `IConfiguration`**, once per service collection, not per
  named exporter. It reaches every OTLP exporter in the app, including ones that send somewhere
  other than Flare.
- **An empty value means off** (`TryGetStringValue` rejects whitespace), and there is no other
  "off" value: anything except `in_memory` or `disk` throws when the exporter is built.

## Decision

- **`AddFlareTelemetry` adds `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY=in_memory` to the host's
  configuration when the key is missing.** It is an in-memory configuration source, so the
  process environment is unchanged. A value the app sets anywhere in its configuration
  (environment variable, `appsettings.json`, a source added later) wins, and an empty value
  keeps retry off.
- **`FlareOptions.RetryFailedExports`** (default `true`, bound from `Flare:RetryFailedExports`)
  skips this entirely.
- **The docs say what it does not do.** The .NET how-to and the ingest-key limits section say
  that a throttled batch is usually still dropped, and point to `TimeoutMilliseconds` or disk
  retry for apps that need it to survive.

## Consequences

- .NET apps on `Flare.OpenTelemetry` keep their batches through a short Flare.Ingest outage.
- Other OTLP exporters in the same app also retry. The behaviour is the SDK's standard one, but
  the package's README and the how-to state it, since a library turning it on is surprising.
- An export that is being retried holds the batch export thread for up to the export timeout,
  so a long outage can fill the batch queue sooner than before and drop at the queue instead.
- The switch is experimental upstream. If the SDK renames it, the package stops turning retry on
  and nothing breaks: the key is just ignored. Each OpenTelemetry bump should check the name.

## Alternatives considered

- **Document only.** No surprise for apps with other exporters, but every `Flare.OpenTelemetry`
  user loses batches on a routine Ingest restart unless they find the variable.
- **Disk retry, as `Flare.Maui` does.** It re-sends from disk in the background, so throttled
  batches survive. But a server library would write to disk by default and would have to pick a
  directory, and in containers that directory is usually not persisted anyway.
- **Set the process environment variable**, as `Flare.Maui` does. Same reach as configuration,
  but it also leaks into child processes and other hosts in the process; the configuration
  source keeps it to this host.
