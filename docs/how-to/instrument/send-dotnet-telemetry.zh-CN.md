# 如何将 .NET 应用的遥测发送到 Flare

使用 `Flare.OpenTelemetry` 包，只需一次调用，就能把 ASP.NET Core 应用或 Worker 服务的日志、
追踪和指标发送到 Flare。它是标准 OpenTelemetry .NET SDK 之上的一层薄封装：无需代理，也没有
专有格式，你仍然可以在它旁边添加任何其他 OpenTelemetry 配置。

如果你的应用运行在 .NET Aspire AppHost 内，请改用
[`Flare.Aspire`](../deploy/run-with-aspire.zh-CN.md)，它会读取 `.WithReference(flare)` 注入的
地址。本页适用于所有其他 .NET 应用。

## 前提条件

- 一个正在运行的 Flare 实例（[独立部署](../deploy/run-standalone.zh-CN.md)、
  [CLI](../deploy/run-with-cli.zh-CN.md) 或 [Aspire](../deploy/run-with-aspire.zh-CN.md)），
  且你的应用能访问它的 OTLP 端口：gRPC 为 `4317`，HTTP 为 `4318`。
- 一个 .NET 11 应用。

## 添加包和调用

```bash
dotnet add package Flare.OpenTelemetry
```

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddFlareTelemetry("http://localhost:4317");
```

这就是全部配置。它会注册：

- 用于日志、追踪和指标的 OTLP 导出器。
- ASP.NET Core 和 `HttpClient` 插桩：请求和出站调用会成为 span，并导出相应的指标。
- .NET 运行时指标：垃圾回收、线程池、异常。

通过 `ILogger` 写出的日志会带上当前请求的 trace ID 和 span ID，因此你可以在 Flare 中从日志行
跳转到它的追踪，也可以反向跳转。

## 配置

每个设置都有默认值，只需设置你需要的：

```csharp
builder.AddFlareTelemetry(o =>
{
    o.Endpoint = new Uri("https://flare.example.com:4318");
    o.Protocol = OtlpExportProtocol.HttpProtobuf;
    o.ApiKey = "<摄取密钥>";
    o.ServiceName = "orders";
    o.TraceSampleRatio = 0.1;
    o.ActivitySources.Add("MyApp.Orders");
    o.Meters.Add("MyApp.Orders");
});
```

| 选项 | 默认值 | 含义 |
| --- | --- | --- |
| `Endpoint` | `http://localhost:4317` | Flare.Ingest 的 OTLP 地址。 |
| `Protocol` | `Grpc` | 在 gRPC 被阻断的网络中使用 `HttpProtobuf`。请使用 HTTP 端口（`4318`）；`/v1/traces`、`/v1/logs` 和 `/v1/metrics` 路径会自动补上。 |
| `ApiKey` | 无 | 以 `Authorization: Bearer` 发送。参见[摄取密钥](#使用摄取密钥)。 |
| `ServiceName`、`ServiceVersion` | 应用现有的资源 | `service.name` 和 `service.version` 属性。 |
| `TraceSampleRatio` | `1` | 保留新追踪的比例，取值 0 到 1。 |
| `RetryFailedExports` | `true` | 在内存中重试失败的导出。参见[重试失败的导出](#重试失败的导出)。 |
| `ReportDroppedTelemetry` | `false` | 导出 SDK 对其丢弃的 span 和日志记录的计数。参见[查看应用丢弃的遥测数据](#查看应用丢弃的遥测数据)。 |
| `InstrumentAspNetCore`、`InstrumentHttpClient`、`InstrumentRuntime` | `true` | 关闭某个内置插桩。 |
| `ActivitySources`、`Meters` | 空 | 要导出的你自己的 `ActivitySource` 和 `Meter` 名称。 |

相同的设置也可以从 `Flare` 配置节绑定，因此部署时可以用环境变量设置，代码仍然是
`builder.AddFlareTelemetry()`：

```bash
Flare__Endpoint=http://flare:4317
Flare__ApiKey=<摄取密钥>
Flare__TraceSampleRatio=0.1
```

在委托中设置的值会覆盖配置节中的值。

## 对追踪采样

`TraceSampleRatio` 小于 `1` 时，会安装一个基于父级的比例采样器。发起追踪的服务决定是否保留它，
加入该追踪的每个服务都遵循这一决定，因此被保留的追踪不会缺少下游服务的 span。要做到这一点，
请让路径上的每个服务都使用同一个辅助方法，或等效的基于父级的采样器。

该采样器是一致概率采样器：它会把采样率以 `ot=th:…` 的形式写入每个被保留 span 的 `tracestate`，
因此 Flare 会把每个被保留的 span 按它所代表的 span 数量来计数，Services、服务地图和 SLO 显示的是真实流量，
而不是被采样的那一部分（[ADR-0280](../../../docs-internal/adr/0280-flare-opentelemetry-consistent-probability-sampler.md)）。
如果你自己配置 SDK 的采样器，请选用会写入 `th` 的采样器；OpenTelemetry .NET 的 `TraceIdRatioBasedSampler`
不会写入，因此这类计数会偏低。

这是应用内的头部采样。Flare 也可以在摄取时采样；如果你希望集中做决定，请参阅
[采样、聚类与成本](../../explanation/sampling-clustering-and-cost.zh-CN.md)。

## 使用摄取密钥

如果你的 Flare 实例
[要求摄取 API 密钥](../admin/configure-authentication.zh-CN.md#摄取-api-密钥)，
请把密钥作为第二个参数传入，或设置 `Flare__ApiKey`：

```csharp
builder.AddFlareTelemetry("http://flare:4317", apiKey);
```

不要把密钥放进源码管理：请从配置或密钥存储中读取。

## 重试失败的导出

该辅助方法默认开启 OpenTelemetry 导出器的内存重试：在 Flare.Ingest 重启期间失败的批次，或收到 `503`、gRPC `UNAVAILABLE` 的批次，会被重新发送，而不是丢弃（[ADR-0288](../../../docs-internal/adr/0288-flare-opentelemetry-in-memory-export-retry.md)）。它的做法是：如果应用没有设置 `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY`，就在应用的配置中把它设为 `in_memory`。由此有两点：

- **它对应用中的所有 OTLP 导出器生效**，包括发往其他后端的导出器。SDK 对整个应用只读取一次该设置。
- **以您自己的值为准。** 把 `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY` 设为 `disk`（并设置 `OTEL_DOTNET_EXPERIMENTAL_OTLP_DISK_RETRY_DIRECTORY_PATH`）可把失败的批次保存到磁盘，设为空值则关闭重试。`o.RetryFailedExports = false`（或 `Flare__RetryFailedExports=false`）同样不开启重试。

重试的等待时间不会超过导出超时（默认 10 秒）。这对[摄取密钥限制](../admin/configure-authentication.zh-CN.md#摄取-api-密钥)很重要：密钥超过每分钟上限时，Flare 会要求应用等到下一分钟；超过每日上限时则等到 UTC 午夜。如果需要等待的时间超过剩余时间，批次会立即被丢弃，因此内存重试只能在一分钟的最后几秒挽救被限流的批次。如果被限流的批次必须保留，请使用磁盘重试，或用 `OTEL_EXPORTER_OTLP_TIMEOUT`（毫秒）调大导出器的超时，但导出线程也会等待同样长的时间。

## 查看应用丢弃的遥测数据

缺少 span 或日志记录时，它们可能根本没有离开应用：OpenTelemetry SDK 的批处理器在队列已满（默认 2048）时以及应用开始关闭后会丢弃记录。开启 `ReportDroppedTelemetry`（或设置 `Flare__ReportDroppedTelemetry=true`），该辅助方法就会导出 SDK 为此记录的计数器，来自其 `otel.sdk.experimental` meter：

```csharp
builder.AddFlareTelemetry(o => o.ReportDroppedTelemetry = true);
```

之后，**摄取**页面的**应用内丢弃**部分会列出每个上报这些计数的服务：在页面所选时间窗口内，有多少 span 和日志记录交给了导出器，又有多少因队列已满或在关闭后被丢弃。不上报这些计数的应用不会列出。

计数止于导出器。导出器已发送但被 Flare.Ingest 拒绝的批次会显示在同一页面该信号的错误中，而因导出失败丢失的批次不会被计入任何地方。SDK 将这些指标标记为实验性，因此其名称可能在之后的 OpenTelemetry 版本中改变。不使用本包、直接使用 SDK 的应用，自行添加该 meter 即可得到同样的表格：`metrics.AddMeter("otel.sdk.experimental")`。

## 与其他导出器一起使用

该辅助方法用各自独立的名称（`flare-logs`、`flare-traces`、`flare-metrics`）注册导出器，
因此它是在应用已有的导出器（例如发送到另一个后端的导出器）之外追加，而不是替换它。不要把它与
面向所有信号的 `UseOtlpExporter()` 混用：当两者同时注册时，OpenTelemetry SDK 会拒绝启动。

## 故障排查

- **什么都没收到。** 检查端口与协议匹配（gRPC 为 `4317`，HTTP 为 `4318`），并确认应用能访问它。
  指标默认每 60 秒导出一次，因此第一批数据点最多要等一分钟。
- **什么都没收到，且 Flare 前面的代理记录了 `301` 或 `308`。** OpenTelemetry .NET 1.20.1 及更高版本不会跟随 HTTP 重定向，因此把 `http://` 重定向到 `https://` 的代理会让每次导出都失败。请把端点指向最终的 `https://` 地址，或让代理在 OTLP 端口上直接提供服务而不重定向。
- **Flare 返回 `401`。** 该实例要求摄取密钥；参见[使用摄取密钥](#使用摄取密钥)。
- **启动时出现 `ArgumentOutOfRangeException`。** `TraceSampleRatio` 必须在 0 到 1 之间。
- **某个 span 或日志显示"已丢弃的属性：N"。** 应用的 OpenTelemetry SDK 达到了数量上限，
  在发送前丢弃了 N 项，因此 Flare 无法显示它们。请在应用中调高对应的上限：
  `OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT`、`OTEL_SPAN_EVENT_COUNT_LIMIT`、
  `OTEL_SPAN_LINK_COUNT_LIMIT` 或 `OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT`（未设置时都回退到
  `OTEL_ATTRIBUTE_COUNT_LIMIT`，默认 128）。已有的 ClickHouse 需要执行
  [迁移 0091](../../../db/clickhouse/0091_dropped_counts.sql) 才有这些计数；在此之前存储的行不显示任何内容。
