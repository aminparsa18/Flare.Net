# How to explore continuous profiles

Profiles show which functions your code spends its CPU time or memory in. Flare accepts the OpenTelemetry **profiles** signal on the same OTLP ports as logs, traces and metrics, stores every sample with its call stack, and draws the merged result as a flame graph. Samples taken during a traced span carry that span's ids, so you can jump from a slow span to the code that was running.

OTLP profiles is **Alpha** in OpenTelemetry. The wire format can still change between releases, so expect to re-check your sender after upgrading it.

## Send profiles to Flare

Point an OTLP profiles sender at the endpoints you already use:

| Transport | Address |
| --- | --- |
| gRPC | `localhost:4317` (`ProfilesService/Export`) |
| HTTP | `POST http://localhost:4318/v1development/profiles` (protobuf or JSON) |

Profiles go through the same ingest-key authentication, request size cap and per-key limits as the other signals. The **Ingestion** and **Pipeline** pages list Profiles next to Logs, Traces and Metrics.

OTLP profiles is new, so few senders exist yet. The OpenTelemetry Collector can forward profiles it receives: start it with `--feature-gates=service.profilesSupport` and set `profiles_endpoint: http://localhost:4318/v1development/profiles` on its `otlp_http` exporter. If you've enabled [ingest API keys](../admin/configure-authentication.md#ingest-api-keys), add the key to the exporter's `headers`. Compressed (gzip) request bodies are accepted.

The Collector's `pprof` receiver (v0.162, Alpha) reads pprof files and Go `/debug/pprof` endpoints, but it currently emits samples without call stacks, so a flame graph built from it has only the root. Flare tells you when that happens.

### Profile a whole host with the eBPF profiler

The practical sender today is the OpenTelemetry **eBPF profiler**. It profiles every process on a Linux host with no change to your code, and it sends the call stacks, including Python, Java, .NET, Go and native frames. Flare was verified against the `otel/opentelemetry-collector-ebpf-profiler` image at **0.163.2**. Because profiles is Alpha, use a version you have tested and re-check after each upgrade.

The container needs `--privileged` and `--pid=host`, plus a kernel with BTF (any recent distribution). The profiler doesn't know your service names, so the config below copies the executable name into `service.name`; without it, profiles land under **(no service)**.

Save this as `ebpf-profiler.yaml`:

```yaml
receivers:
  profiling:
    samples_per_second: 20
processors:
  transform/service:
    profile_statements:
      - context: resource
        statements:
          - set(attributes["service.name"], attributes["process.executable.name"]) where attributes["service.name"] == nil and attributes["process.executable.name"] != nil
exporters:
  otlp_grpc:
    endpoint: localhost:4317
    tls:
      insecure: true
    # headers:
    #   Authorization: Bearer <ingest key>
service:
  pipelines:
    profiles:
      receivers: [profiling]
      processors: [transform/service]
      exporters: [otlp_grpc]
```

Run it next to Flare (point `endpoint` at your Flare.Ingest host; if you use [ingest API keys](../admin/configure-authentication.md#ingest-api-keys), uncomment `headers`):

```bash
docker run -d --name flare-ebpf --privileged --pid=host --network host \
  -v /sys/kernel/debug:/sys/kernel/debug -v /sys/kernel/tracing:/sys/kernel/tracing \
  -v $PWD/ebpf-profiler.yaml:/etc/otel/config.yaml:ro \
  otel/opentelemetry-collector-ebpf-profiler:0.163.2 \
  --config=/etc/otel/config.yaml --feature-gates=+service.profilesSupport
```

On **Docker Desktop**, the Linux VM doesn't mount debugfs and tracefs, and the profiler fails with `neither debugfs nor tracefs are mounted`. Mount them once per VM start:

```bash
docker run --rm --privileged --pid=host alpine nsenter -t 1 -m -- sh -c \
  'mount -t debugfs none /sys/kernel/debug; mount -t tracefs none /sys/kernel/tracing'
```

Open **Profiles**, pick a service such as `python3.12` and the `samples` type. Frames from interpreters (Python, Java, .NET and others) appear by name; native frames stay as `module+0xaddress`.

### Profile a .NET app with span links

The eBPF profiler can't tell which span a .NET thread was running, so its samples have no trace ids. For .NET apps
that run under [OpenTelemetry .NET Automatic Instrumentation](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation),
use the `Flare.AutoInstrumentation.Profiler` plugin instead. It sends the auto-instrumentation's continuous profiler
samples to Flare, and each one records the span that was active on its thread, so **View profile** on a span works.

It needs .NET 10 or later and auto-instrumentation **1.21.0**. The plugin API is experimental, so use the plugin
release that matches your auto-instrumentation version.

1. Add the package to the app, so the plugin is deployed with it:

   ```bash
   dotnet add package Flare.AutoInstrumentation.Profiler
   ```

2. Load the plugin when you start the app under the auto-instrumentation:

   ```bash
   export OTEL_DOTNET_AUTO_PLUGINS="Flare.AutoInstrumentation.Profiler.FlareProfilerPlugin, Flare.AutoInstrumentation.Profiler"
   export OTEL_SERVICE_NAME=checkout
   export OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318
   . $HOME/.otel-dotnet-auto/instrument.sh && dotnet run
   ```

   If you use [ingest API keys](../admin/configure-authentication.md#ingest-api-keys), the key you already set for
   traces covers profiles too: `OTEL_EXPORTER_OTLP_HEADERS="Authorization=Bearer%20<ingest key>"`.

Profiles always go over OTLP/HTTP, to `<OTEL_EXPORTER_OTLP_ENDPOINT>/v1development/profiles`. If your traces use gRPC
on port 4317, set `OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT=http://localhost:4318/v1development/profiles`.

Every managed thread's stack is sampled once a second by default. In Flare this is the `samples` type: one count per
thread per sample. Blocked and waiting threads are sampled too, so it shows where time goes, not only CPU. To tune it:

| Variable | Default | Meaning |
| --- | --- | --- |
| `FLARE_PROFILER_INTERVAL_MS` | `1000` | How often stacks are sampled. Lower catches shorter spans but pauses the app more often. |
| `FLARE_PROFILER_THREAD_SAMPLING` | `true` | Turn stack sampling off, for example to send allocations only. |
| `FLARE_PROFILER_ALLOCATIONS` | `false` | Also sample allocations, as the `allocations` type in bytes. |
| `FLARE_PROFILER_ALLOCATIONS_PER_MINUTE` | `200` | How many allocations are sampled per minute. |

A span shorter than the interval often gets no sample, so it has no **View profile** button. If the export
fails, the plugin drops that batch and writes a line to the app's stderr, at most once a minute.

### Try it with curl

This sends one profile with two stacks. Each sample points at a stack by index, and a stack lists its frames leaf first. Index 0 of every table is the empty entry.

```bash
curl -s -X POST http://localhost:4318/v1development/profiles \
  -H 'Content-Type: application/json' \
  -d '{
  "resourceProfiles": [{
    "resource": {"attributes": [{"key": "service.name", "value": {"stringValue": "checkout"}}]},
    "scopeProfiles": [{
      "profiles": [{
        "sampleType": {"typeStrindex": 1, "unitStrindex": 2},
        "timeUnixNano": "'"$(date +%s)"'000000000",
        "durationNano": "10000000000",
        "samples": [
          {"stackIndex": 1, "values": ["70000000"]},
          {"stackIndex": 2, "values": ["30000000"]}
        ]
      }]
    }]
  }],
  "dictionary": {
    "stringTable": ["", "cpu", "nanoseconds", "main", "handle", "db.Exec"],
    "functionTable": [{}, {"nameStrindex": 3}, {"nameStrindex": 4}, {"nameStrindex": 5}],
    "locationTable": [{}, {"lines": [{"functionIndex": 1}]}, {"lines": [{"functionIndex": 2}]}, {"lines": [{"functionIndex": 3}]}],
    "stackTable": [{}, {"locationIndices": [3, 2, 1]}, {"locationIndices": [2, 1]}]
  }
}'
```

Open **Profiles**, pick the `checkout` service and the `cpu` sample type, and you'll see `main` > `handle` > `db.Exec`.

## Open the Profiles page

1. Open **Profiles** from the **More** menu.
2. Pick a **service**, a **sample type** (for example `cpu` or `alloc_space`) and a time window. Series are listed per service and sample type because values of different types can't be added together.
3. The flame graph merges every sample in the window. A frame's width is its share of the total. Hover a frame to see its total, its percentage and its **self** value, the part spent in that frame and not in the functions it calls.
4. Click a frame to zoom into it. **Reset zoom** returns to the whole graph.

Flare merges up to 5,000 distinct stacks. When there are more, the page says **Truncated** and leaves out the lightest stacks.

## Profile one span

1. Open a trace. Spans that have profile samples show a flame icon next to their name in the waterfall.
2. Click the icon, or click the span and then **View profile** in the span panel.

The Profiles page opens with only the samples taken during that span, and with its time window set to when they were taken, so it works for old traces too. If the span has several sample types, a time-based one opens first; switch with the **sample type** picker. Work done in child spans belongs to those spans, so open their profiles separately.

Without samples there is no icon and no button. The sender has to record the active span on each sample (the profile's link to `trace_id` and `span_id`), as the [.NET plugin](#profile-a-net-app-with-span-links) does. The eBPF profiler doesn't record it for .NET yet. Click **Clear** to go back to the current service-wide graph.

## Query the API

```bash
# Which series exist in the last hour?
curl -s -X POST http://localhost:8080/api/profiles/types \
  -H 'Content-Type: application/json' -d '{"windowMinutes":60}'

# The merged call tree for one series, optionally narrowed to a span
curl -s -X POST http://localhost:8080/api/profiles/flamegraph \
  -H 'Content-Type: application/json' \
  -d '{"service":"checkout","sampleType":"cpu","windowMinutes":60,"traceId":"<hex>","spanId":"<hex>"}'

# Which spans of a trace have samples? Pass the trace's start and end
curl -s -X POST http://localhost:8080/api/profiles/spans \
  -H 'Content-Type: application/json' \
  -d '{"traceId":"<hex>","fromUnixMs":1700000000000,"toUnixMs":1700000005000}'
```

The flame graph response is a tree of `{ name, total, self, children }` under a synthetic `all` root. `sampleUnit` tells you whether values are nanoseconds, bytes or a plain count.

## Limits

- Profile data has no retention policy of its own yet, the same as spans. Retention for all signals is tracked as one roadmap item.
- Native frames that aren't symbolized appear as `module+0xaddress`.
