# 如何使用持续性能剖析

性能剖析（profiles）显示代码的 CPU 时间或内存花在了哪些函数上。Flare 在与日志、链路和指标相同的 OTLP 端口上接收 OpenTelemetry 的 **profiles** 信号，连同调用栈存储每个样本，并把合并后的结果绘制成火焰图。在某个链路 span 期间采集的样本带有该 span 的 ID，因此你可以从一个慢 span 直接跳到当时正在运行的代码。

OTLP profiles 在 OpenTelemetry 中仍处于 **Alpha** 阶段。传输格式在版本之间仍可能变化，升级发送端后请重新检查。

## 向 Flare 发送性能剖析数据

把 OTLP profiles 发送端指向你已在使用的端点：

| 传输 | 地址 |
| --- | --- |
| gRPC | `localhost:4317`（`ProfilesService/Export`） |
| HTTP | `POST http://localhost:4318/v1development/profiles`（protobuf 或 JSON） |

性能剖析数据与其他信号使用相同的摄取密钥认证、请求大小上限和每密钥限额。**Ingestion** 和 **Pipeline** 页面会把 Profiles 与 Logs、Traces、Metrics 并列显示。

OTLP profiles 还很新，目前发送端不多。OpenTelemetry Collector 可以转发它收到的性能剖析数据：启动时加上 `--feature-gates=service.profilesSupport`，并在其 `otlp_http` 导出器上设置 `profiles_endpoint: http://localhost:4318/v1development/profiles`。如果你启用了[摄取 API 密钥](../admin/configure-authentication.zh-CN.md#摄取-api-密钥)，请把密钥加到导出器的 `headers` 中。压缩（gzip）的请求体会被接受。

Collector 的 `pprof` 接收器（v0.162，Alpha）可以读取 pprof 文件和 Go 的 `/debug/pprof` 端点，但目前发出的样本不带调用栈，因此据此生成的火焰图只有根节点。出现这种情况时 Flare 会提示你。

### 用 eBPF profiler 分析整台主机

目前实用的发送端是 OpenTelemetry 的 **eBPF profiler**。它无需改动代码即可分析 Linux 主机上的每个进程，并发送调用栈，包括 Python、Java、.NET、Go 和原生帧。Flare 已用 `otel/opentelemetry-collector-ebpf-profiler` 镜像 **0.163.2** 验证。由于 profiles 仍是 Alpha，请使用你测试过的版本，并在每次升级后重新检查。

容器需要 `--privileged` 和 `--pid=host`，以及带 BTF 的内核（任何较新的发行版都可以）。profiler 不知道你的服务名，所以下面的配置把可执行文件名复制到 `service.name`；没有它，profiles 会归入 **（无服务）**。

保存为 `ebpf-profiler.yaml`：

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

在 Flare 旁边运行它（把 `endpoint` 指向你的 Flare.Ingest 主机；如果启用了[摄取 API 密钥](../admin/configure-authentication.zh-CN.md#摄取-api-密钥)，取消 `headers` 的注释）：

```bash
docker run -d --name flare-ebpf --privileged --pid=host --network host \
  -v /sys/kernel/debug:/sys/kernel/debug -v /sys/kernel/tracing:/sys/kernel/tracing \
  -v $PWD/ebpf-profiler.yaml:/etc/otel/config.yaml:ro \
  otel/opentelemetry-collector-ebpf-profiler:0.163.2 \
  --config=/etc/otel/config.yaml --feature-gates=+service.profilesSupport
```

在 **Docker Desktop** 上，Linux 虚拟机没有挂载 debugfs 和 tracefs，profiler 会报错 `neither debugfs nor tracefs are mounted`。每次虚拟机启动后挂载一次：

```bash
docker run --rm --privileged --pid=host alpine nsenter -t 1 -m -- sh -c \
  'mount -t debugfs none /sys/kernel/debug; mount -t tracefs none /sys/kernel/tracing'
```

打开 **Profiles**，选择例如 `python3.12` 的服务和 `samples` 类型。解释器（Python、Java、.NET 等）的帧会显示名称；原生帧仍为 `module+0xaddress`。

### 剖析 .NET 应用并关联 span

eBPF profiler 无法得知 .NET 线程当时在执行哪个 span，所以它的样本没有链路 ID。对于在
[OpenTelemetry .NET Automatic Instrumentation](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation) 下运行的 .NET 应用，
请改用 `Flare.AutoInstrumentation.Profiler` 插件。它把自动插桩的持续性能剖析器采集的样本发送到 Flare，
每个样本都记录了其线程上当时活动的 span，因此 span 上的 **View profile** 可以使用。

需要 .NET 10 或更高版本，以及自动插桩 **1.21.0**。插件 API 仍是实验性的，请使用与你的自动插桩版本对应的插件版本。

1. 把包添加到应用中，让插件随应用一起部署：

   ```bash
   dotnet add package Flare.AutoInstrumentation.Profiler
   ```

2. 在自动插桩下启动应用时加载插件：

   ```bash
   export OTEL_DOTNET_AUTO_PLUGINS="Flare.AutoInstrumentation.Profiler.FlareProfilerPlugin, Flare.AutoInstrumentation.Profiler"
   export OTEL_SERVICE_NAME=checkout
   export OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318
   . $HOME/.otel-dotnet-auto/instrument.sh && dotnet run
   ```

   如果你使用了[摄取 API 密钥](../admin/configure-authentication.zh-CN.md#摄取-api-密钥)，为链路设置的密钥同样适用于剖析数据：
   `OTEL_EXPORTER_OTLP_HEADERS="Authorization=Bearer%20<密钥>"`。

剖析数据始终通过 OTLP/HTTP 发送到 `<OTEL_EXPORTER_OTLP_ENDPOINT>/v1development/profiles`。如果你的链路通过 gRPC
发送到 4317 端口，请设置 `OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT=http://localhost:4318/v1development/profiles`。

默认每秒对每个托管线程的调用栈采样一次。在 Flare 中这是 `samples` 类型：每个线程每次采样计数一次。
阻塞和等待中的线程也会被采样，所以它显示的是时间花在哪里，而不仅是 CPU。可调整的设置：

| 变量 | 默认值 | 含义 |
| --- | --- | --- |
| `FLARE_PROFILER_INTERVAL_MS` | `1000` | 调用栈采样的间隔。更小可以捕捉更短的 span，但应用暂停得更频繁。 |
| `FLARE_PROFILER_THREAD_SAMPLING` | `true` | 关闭调用栈采样，例如只发送内存分配。 |
| `FLARE_PROFILER_ALLOCATIONS` | `false` | 同时采样内存分配，类型为 `allocations`，单位为字节。 |
| `FLARE_PROFILER_ALLOCATIONS_PER_MINUTE` | `200` | 每分钟采样的内存分配数。 |

比采样间隔短的 span 往往没有任何样本，因此没有 **View profile** 按钮。如果发送失败，插件会丢弃这一批数据，
并向应用的 stderr 写一行日志，每分钟最多一次。

### 用 curl 试一试

下面的请求发送一份包含两个调用栈的性能剖析数据。每个样本按索引指向一个调用栈，调用栈从叶子开始列出栈帧。每张表的索引 0 都是空条目。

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

打开 **Profiles**，选择 `checkout` 服务和 `cpu` 样本类型，即可看到 `main` > `handle` > `db.Exec`。

## 打开 Profiles 页面

1. 在 **More** 菜单中打开 **Profiles**。
2. 选择**服务**、**样本类型**（例如 `cpu` 或 `alloc_space`）和时间窗口。序列按服务和样本类型列出，因为不同类型的值不能相加。
3. 火焰图合并窗口内的所有样本。栈帧的宽度是其占总量的比例。悬停在栈帧上可查看总计、百分比和 **self** 值（花在该栈帧本身、而非它所调用函数上的部分）。
4. 点击栈帧可放大。**Reset zoom** 返回完整图。

Flare 最多合并 5,000 个不同的调用栈。超出时页面会显示 **Truncated**，并省略最轻的调用栈。

## 剖析单个 span

1. 打开一条链路。在瀑布图中，有性能剖析样本的 span 名称旁会显示火焰图标。
2. 点击该图标，或点击 span 后在 span 面板中点击 **View profile**。

Profiles 页面打开后只包含该 span 期间采集的样本，并且时间窗口会定位到样本的采集时间，因此对较早的链路同样有效。如果该 span 有多种样本类型，会先打开衡量时间的类型；可用**样本类型**选择器切换。子 span 中的工作属于子 span 自身，请分别打开它们的剖析。

没有样本时，不会显示图标和按钮。发送端必须在每个样本上记录当时活动的 span（剖析数据指向 `trace_id` 和 `span_id` 的链接），上文介绍的 .NET 插件就是这样做的。eBPF 剖析器目前还不会为 .NET 记录它。点击 **Clear** 可返回当前的整个服务的火焰图。

## 查询 API

```bash
# 过去一小时有哪些序列？
curl -s -X POST http://localhost:8080/api/profiles/types \
  -H 'Content-Type: application/json' -d '{"windowMinutes":60}'

# 某个序列合并后的调用树，可选限定到某个 span
curl -s -X POST http://localhost:8080/api/profiles/flamegraph \
  -H 'Content-Type: application/json' \
  -d '{"service":"checkout","sampleType":"cpu","windowMinutes":60,"traceId":"<hex>","spanId":"<hex>"}'

# 链路中哪些 span 有样本？传入链路的开始和结束时间
curl -s -X POST http://localhost:8080/api/profiles/spans \
  -H 'Content-Type: application/json' \
  -d '{"traceId":"<hex>","fromUnixMs":1700000000000,"toUnixMs":1700000005000}'
```

火焰图响应是挂在合成根节点 `all` 下的 `{ name, total, self, children }` 树。`sampleUnit` 说明数值单位是纳秒、字节还是普通计数。

## 限制

- 性能剖析数据暂时没有自己的保留策略，与 span 相同。所有信号的保留策略由路线图中的同一项统一跟踪。
- 未符号化的原生栈帧显示为 `module+0x地址`。
