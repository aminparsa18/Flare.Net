# Flare.AutoInstrumentation.Profiler

A plugin for [OpenTelemetry .NET Automatic Instrumentation](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation)
that sends its continuous profiler's samples to [Flare](https://github.com/aminparsa18/Flare.Net) as OTLP
profiles. Each sample carries the trace and span that were active on the thread, so a span's **View profile**
link in Flare shows the code that ran during it. You don't change the app's code.

Requires .NET 10 or later and OpenTelemetry .NET Automatic Instrumentation **1.21.0** (the plugin API is
experimental, so the plugin must match that release).

## Use

Add the package to the app, so the plugin assembly is deployed with it:

```bash
dotnet add package Flare.AutoInstrumentation.Profiler
```

Run the app under the auto-instrumentation with the plugin enabled:

```bash
export OTEL_DOTNET_AUTO_PLUGINS="Flare.AutoInstrumentation.Profiler.FlareProfilerPlugin, Flare.AutoInstrumentation.Profiler"
export OTEL_SERVICE_NAME=checkout
export OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318
# With ingest API keys:
# export OTEL_EXPORTER_OTLP_HEADERS="Authorization=Bearer%20<ingest key>"
. $HOME/.otel-dotnet-auto/instrument.sh && dotnet run
```

Profiles always go over OTLP/HTTP to `<OTEL_EXPORTER_OTLP_ENDPOINT>/v1development/profiles`, gzip-compressed.
If your traces use gRPC on 4317, set `OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT` to the full HTTP URL.

| Variable | Default | Meaning |
| --- | --- | --- |
| `OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT` | | Full URL for profiles; wins over the base endpoint |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://localhost:4318` | Base URL; the profiles path is appended |
| `OTEL_EXPORTER_OTLP_PROFILES_HEADERS`, `OTEL_EXPORTER_OTLP_HEADERS` | | `key=value,...`, values URL-encoded |
| `FLARE_PROFILER_THREAD_SAMPLING` | `true` | Sample every managed thread's stack periodically |
| `FLARE_PROFILER_INTERVAL_MS` | `1000` | Thread sampling interval (at least 100) |
| `FLARE_PROFILER_ALLOCATIONS` | `false` | Also sample allocations |
| `FLARE_PROFILER_ALLOCATIONS_PER_MINUTE` | `200` | Allocation samples per minute |
| `FLARE_PROFILER_EXPORT_TIMEOUT_MS` | `5000` | Timeout of one export |

In Flare, thread samples are the `samples` type (a count per thread per interval) and allocations the
`allocations` type (bytes). A failed export drops that batch and logs to stderr at most once a minute.

## Tests

`src/Flare.AutoInstrumentation.Profiler.Tests` writes buffers in the native profiler's format, runs them
through the parser and encoder, and reads the request back with Flare.Ingest's generated protobuf parser
and `OtlpProfilesMapper`. It doesn't run the native profiler: that was checked end to end by hand against a
Compose stack (see ADR-0290, Consequences).
