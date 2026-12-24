# ADR-0290: Span-linked .NET profiles through an auto-instrumentation plugin

Status: Accepted

Date: 2026-12-24

## Context

[ADR-0141](0141-continuous-profiling-ingest.md) stores each profile sample's linked `TraceId`/`SpanId`, and the
span panel's **View profile** link filters the flame graph by them. No sender fills those ids for .NET. The eBPF
profiler reads the active span only from processes that publish it in the OTEP 4947 thread-local, and the
OpenTelemetry .NET SDK doesn't publish it yet (opentelemetry-dotnet#7404).

OpenTelemetry .NET Automatic Instrumentation has a continuous profiler that already records the span per sample.
It samples every managed thread's stack and, optionally, allocations. It ships no exporter of its own: a plugin
(`IContinuousProfilerPlugin`, `OpenTelemetry.AutoInstrumentation.PluginApi` 1.21.0) supplies one, which receives
the native profiler's raw buffers. Upstream's only OTLP example lives in its integration-test app.

## Decision

**A new package, `Flare.AutoInstrumentation.Profiler` (`src/Flare.AutoInstrumentation.Profiler`), whose
`FlareProfilerPlugin` maps those buffers to OTLP profiles and posts them to Flare's `/v1development/profiles`.**
You load it with `OTEL_DOTNET_AUTO_PLUGINS`, so the app's code doesn't change.

- **Target `net10.0`**, not the repo's `net11.0`. The plugin API ships only `net10.0` and `net462`, and the
  profiler needs .NET 10. .NET Framework isn't targeted.
- **The protobuf is written by hand** (`ProtoWriter`, about 150 lines). The plugin runs in a process where the
  auto-instrumentation has already loaded its own Google.Protobuf and OpenTelemetry. Bringing a second
  Google.Protobuf risks a version clash for a few message types. Its only dependency is the plugin API. Tests
  decode the output with Flare.Ingest's generated parser and `OtlpProfilesMapper`, so a field-number mistake
  fails a test.
- **Trace ids are written big-endian.** The managed side passes each 16-hex-character half of the W3C id to native
  code as its numeric value. Upstream's test exporter uses `BitConverter.GetBytes`, which reverses each half on
  little-endian machines. That produces links that never match a real trace.
- **Resource:** the plugin keeps the `ResourceBuilder` the auto-instrumentation configures (`ITelemetryPlugin`),
  so profiles get the same `service.name` as the spans they link to. It builds the resource at the first export.
- **Configuration** comes from the environment. The standard `OTEL_EXPORTER_OTLP_[PROFILES_]ENDPOINT` and
  `_HEADERS` variables apply, so the ingest key set for traces also covers profiles. Sampling uses `FLARE_PROFILER_*`.
  Thread sampling runs every 1000 ms by default, upstream's lowest recommended interval (its example uses 10 s,
  which seldom lands inside a short request). Allocation sampling is off by default.
- **One OTLP profile per native batch.** Thread samples are `samples`/`count` with period type `cpu`/`nanoseconds`
  and the batch's own interval, as upstream's example sends them. Allocations are `allocations`/`bytes`. Every
  sample carries its own timestamp and a `thread.name` attribute.
- **Failures drop the batch.** The export runs synchronously on the profiler's reader thread. Retrying or
  buffering would only fill the native buffers, which then discard data anyway. Parsing is bounds-checked, nothing
  throws into the host app, and errors go to stderr at most once a minute.

## Consequences

- Linked .NET profiles work today for apps run under the auto-instrumentation. Apps that only use the SDK
  (including `Flare.OpenTelemetry`) still wait for opentelemetry-dotnet#7404 and the eBPF path.
- The plugin API is experimental and must match the auto-instrumentation release. Each upstream release means
  re-checking the plugin contract and the native buffer format (thread batch version 2). The parser rejects an
  unknown batch version rather than guessing.
- The thread sampler captures every managed thread, blocked ones included. In practice, then, `samples` is closer
  to wall-clock time than to CPU time, though the period type follows upstream and says `cpu`.
- Selective sampling (`ISelectiveSamplerPlugin`, high-frequency sampling of chosen traces) isn't wired up.
- Unit tests cover parsing, encoding and the HTTP export. The native profiler itself was verified by hand: a
  .NET 10 ASP.NET Core app under auto-instrumentation 1.21.0 (Linux x64 container, plugin from the packed `.nupkg`)
  sending to the Compose stack. Every linked thread sample joined to the real `GET /work` span by
  `(TraceId, SpanId)`. Stacks ran from Kestrel down to the endpoint lambda. `/api/profiles/flamegraph` with the span's
  ids returned its samples, and allocation samples arrived as `allocations`/`bytes`. Leaf frames are often
  `Thread.PollGC`, the safe point where the runtime suspended the thread for the sample.
