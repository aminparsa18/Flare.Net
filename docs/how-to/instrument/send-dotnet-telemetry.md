# How to send telemetry from a .NET app to Flare

Send an ASP.NET Core or worker-service app's logs, traces and metrics to Flare
with one call, using the `Flare.OpenTelemetry` package. It is a thin helper over
the stock OpenTelemetry .NET SDK: no agent, no proprietary format, and you can
still add any other OpenTelemetry configuration next to it.

If your app runs inside a .NET Aspire AppHost, use
[`Flare.Aspire`](../deploy/run-with-aspire.md) instead; it reads the address that
`.WithReference(flare)` injects. This page is for every other .NET app.

## Prerequisites

- A running Flare instance ([standalone](../deploy/run-standalone.md),
  [CLI](../deploy/run-with-cli.md) or [Aspire](../deploy/run-with-aspire.md)) with
  its OTLP port reachable from your app: `4317` for gRPC, `4318` for HTTP.
- A .NET 11 app.

## Add the package and the call

```bash
dotnet add package Flare.OpenTelemetry
```

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddFlareTelemetry("http://localhost:4317");
```

That is the whole setup. It registers:

- An OTLP exporter for logs, traces and metrics.
- ASP.NET Core and `HttpClient` instrumentation, so requests and outgoing calls
  become spans, and the matching metrics are exported.
- .NET runtime metrics: garbage collection, thread pool, exceptions.

Logs written through `ILogger` carry the trace and span ID of the request that
was running, so you can move between a log line and its trace in Flare.

## Configure it

Every setting has a default. Set only what you need:

```csharp
builder.AddFlareTelemetry(o =>
{
    o.Endpoint = new Uri("https://flare.example.com:4318");
    o.Protocol = OtlpExportProtocol.HttpProtobuf;
    o.ApiKey = "<ingest key>";
    o.ServiceName = "orders";
    o.TraceSampleRatio = 0.1;
    o.ActivitySources.Add("MyApp.Orders");
    o.Meters.Add("MyApp.Orders");
});
```

| Option | Default | Meaning |
| --- | --- | --- |
| `Endpoint` | `http://localhost:4317` | Flare.Ingest's OTLP address. |
| `Protocol` | `Grpc` | `HttpProtobuf` for networks where gRPC is blocked. Use the HTTP port (`4318`); the `/v1/traces`, `/v1/logs` and `/v1/metrics` paths are added for you. |
| `ApiKey` | none | Sent as `Authorization: Bearer`. See [ingest API keys](#use-an-ingest-key). |
| `ServiceName`, `ServiceVersion` | the app's existing resource | The `service.name` and `service.version` attributes. |
| `TraceSampleRatio` | `1` | Fraction of new traces to keep, from 0 to 1. |
| `RetryFailedExports` | `true` | Retry failed exports in memory. See [Retry failed exports](#retry-failed-exports). |
| `ReportDroppedTelemetry` | `false` | Export the SDK's counts of spans and log records it dropped. See [See telemetry the app dropped](#see-telemetry-the-app-dropped). |
| `InstrumentAspNetCore`, `InstrumentHttpClient`, `InstrumentRuntime` | `true` | Turn a built-in instrumentation off. |
| `ActivitySources`, `Meters` | empty | Names of your own `ActivitySource` and `Meter` instances to export. |

The same settings bind from the `Flare` configuration section, so a deployment
can set them with environment variables and the code stays
`builder.AddFlareTelemetry()`:

```bash
Flare__Endpoint=http://flare:4317
Flare__ApiKey=<ingest key>
Flare__TraceSampleRatio=0.1
```

Values you set in the delegate override the configuration section.

## Sample traces

`TraceSampleRatio` below `1` installs a parent-based ratio sampler. The service
that starts a trace decides whether to keep it, and every service that joins that
trace follows the decision, so a kept trace is never missing spans from a
downstream service. For that to hold, give every service in the path the same
helper or an equivalent parent-based sampler.

The sampler is a consistent-probability one: it writes its rate into each kept
span's `tracestate` as `ot=th:…`, so Flare counts every kept span as the spans
it stands for, and Services, the service map and SLOs show real traffic instead
of the sampled fraction
([ADR-0280](../../../docs-internal/adr/0280-flare-opentelemetry-consistent-probability-sampler.md)). If you
configure the SDK's sampler yourself, use one that writes `th`; OpenTelemetry
.NET's `TraceIdRatioBasedSampler` doesn't, so those counts stay low.

This is head sampling in the app. Flare can also sample at ingest; see
[sampling, clustering and cost](../../explanation/sampling-clustering-and-cost.md)
if you want the decision made centrally instead.

## Use an ingest key

If your Flare instance
[requires ingest API keys](../admin/configure-authentication.md#ingest-api-keys),
pass the key as the second argument, or set `Flare__ApiKey`:

```csharp
builder.AddFlareTelemetry("http://flare:4317", apiKey);
```

Keep the key out of source control: read it from configuration or a secret store.

## Retry failed exports

By default the helper turns on the OpenTelemetry exporter's in-memory retry, so a
batch that fails while Flare.Ingest restarts, or on a `503` or gRPC `UNAVAILABLE`,
is sent again instead of dropped
([ADR-0288](../../../docs-internal/adr/0288-flare-opentelemetry-in-memory-export-retry.md)).
It does this by setting `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY=in_memory` in the app's
configuration when the app hasn't set it. Two things follow from that:

- **It applies to every OTLP exporter in the app**, including one that sends to
  another backend. The SDK reads the setting once for the whole app.
- **Your own value wins.** Set `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY` to `disk` (with
  `OTEL_DOTNET_EXPERIMENTAL_OTLP_DISK_RETRY_DIRECTORY_PATH`) to keep failed batches on
  disk, or to an empty value to turn retry off. `o.RetryFailedExports = false` (or
  `Flare__RetryFailedExports=false`) also leaves it off.

A retry never waits past the export timeout, 10 seconds by default. That matters
for [ingest key limits](../admin/configure-authentication.md#ingest-api-keys): when a
key is over its per-minute cap, Flare asks the app to wait until the next minute, and
for a daily cap until UTC midnight. A wait longer than the time left drops the batch
straight away, so in-memory retry only saves a throttled batch in the last few
seconds of a minute. If throttled batches must survive, use disk retry, or raise the
exporters' timeout with `OTEL_EXPORTER_OTLP_TIMEOUT` (milliseconds), knowing that the
export thread waits that long too.

## See telemetry the app dropped

When spans or log records are missing, they may never have left the app: the
OpenTelemetry SDK's batch processors drop records when their queue is full
(2,048 by default) and after the app has started shutting down. Turn on
`ReportDroppedTelemetry` (or `Flare__ReportDroppedTelemetry=true`) and the helper
exports the SDK's own counters for this, from its `otel.sdk.experimental` meter:

```csharp
builder.AddFlareTelemetry(o => o.ReportDroppedTelemetry = true);
```

The **Ingestion** page then lists, under **Dropped in the app**, each service that
reports them, with how many spans and log records were handed to the exporter and
how many were dropped because the queue was full or after shutdown, over the
page's time window. An app that doesn't report them isn't listed.

The counts stop at the exporter. A batch the exporter sent but Flare.Ingest
rejected shows on the same page under the signal's errors, and a batch lost to a
failed export isn't counted anywhere. The SDK marks these metrics experimental, so
their names can change in a later OpenTelemetry release. Apps using the SDK
without this package get the same table by adding the meter themselves:
`metrics.AddMeter("otel.sdk.experimental")`.

## Use it next to other exporters

The helper registers its exporters under their own names (`flare-logs`,
`flare-traces`, `flare-metrics`), so it adds to an exporter your app already has
instead of replacing it, for example one that sends to another backend. Do not
mix it with the all-signals `UseOtlpExporter()`: the OpenTelemetry SDK refuses to
start when that and a signal-specific exporter are both registered.

## Troubleshooting

- **Nothing arrives.** Check the port matches the protocol (`4317` gRPC, `4318`
  HTTP) and that the app can reach it. Metrics export every 60 seconds by
  default, so the first points take up to a minute.
- **Nothing arrives and a proxy in front of Flare logs `301` or `308`.** OpenTelemetry
  .NET 1.20.1 and later do not follow HTTP redirects, so a proxy that redirects
  `http://` to `https://` makes every export fail. Point the endpoint at the final
  `https://` address, or have the proxy serve the OTLP port without redirecting.
- **`401` from Flare.** The instance requires an ingest key; see
  [Use an ingest key](#use-an-ingest-key).
- **`ArgumentOutOfRangeException` at startup.** `TraceSampleRatio` must be
  between 0 and 1.
- **A span or log shows "Dropped attributes: N".** The app's OpenTelemetry SDK hit a
  count limit and discarded N items before sending, so Flare cannot show them.
  Raise the matching limit in the app: `OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT`,
  `OTEL_SPAN_EVENT_COUNT_LIMIT`, `OTEL_SPAN_LINK_COUNT_LIMIT` or
  `OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT` (each falls back to
  `OTEL_ATTRIBUTE_COUNT_LIMIT`, 128 by default). The counts need
  [migration 0091](../../../db/clickhouse/0091_dropped_counts.sql) on an existing
  ClickHouse; rows stored before it show nothing.
