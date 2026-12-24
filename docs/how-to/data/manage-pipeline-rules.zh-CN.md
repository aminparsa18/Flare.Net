# 如何在摄取时提取或脱敏字段

设置**管道规则**——在日志写入存储之前，应用基于正则表达式的提取和脱敏，以及 JSON 正文解析。使用
提取功能，将日志消息中的结构化字段（如用户 ID 或状态码）转换为真正可查询的
属性。使用脱敏功能，遮盖敏感数据（如信用卡号或电子邮件地址），使其永远不会
以明文形式存储。有关设计背景，请参阅
[ADR-0033](../../../docs-internal/adr/0033-pipeline-rules-extraction-redaction.md)
和[ADR-0034](../../../docs-internal/adr/0034-pipeline-rules-preview.md)（预览模式）。

管道规则仅在摄取时执行一次——在 Drain 的模式聚类之前，也在任何数据写入
ClickHouse 之前。保存规则前先预览它（见下文[保存前预览规则](#保存前预览规则)），
确认其行为符合预期，而不要盲目保存。

## 前提条件

- 一个可以在浏览器中访问的正在运行的 Flare 实例（[独立部署](../deploy/run-standalone.zh-CN.md)、
  [Aspire](../deploy/run-with-aspire.zh-CN.md) 或 [CLI](../deploy/run-with-cli.zh-CN.md) 均可），
  且已有数据流入。

## 创建脱敏规则

![管道规则列表：脱敏、提取和解析 JSON 规则，其中一条已停用](../../screenshots/manage-pipeline-rules-ch.webp)

1. 打开右上角的 **⋯** 菜单，选择 **Pipeline Rules**。
2. 点击 **New rule**，为其命名（例如「脱敏信用卡号」）。
3. 在 **Applies to** 下，可选择将规则限定到特定服务或日志级别，或保持
   不受限制（见下文[限定规则范围](#限定规则范围不要让它不受限制)）。
4. 在 **Actions** 下，选择 **Redact** 并输入要匹配的正则表达式（例如
   `\d{16}` 匹配 16 位银行卡号）。将来源字段留空以脱敏 `Body`，或输入
   属性键以改为脱敏该属性的值。替换文本默认为 `***`。
5. 点击 **Create rule**。

从此以后，任何匹配此规则的日志在写入前都会替换匹配到的文本——包括 Drain
日志聚类功能计算的模式模板，这样脱敏后的正文也不会泄漏到聚类模板中。

![编辑屏蔽银行卡号的脱敏规则](../../screenshots/manage-pipeline-rules-2-ch.webp)

规则名称唯一（不区分大小写）：保存与其他规则同名的规则会被拒绝并返回 409，因此工具可以按名称定位规则。

## 创建提取规则

1. 打开 **Pipeline Rules** → **New rule**。
2. 在 **Actions** 下，选择 **Extract fields** 并输入带有**命名捕获组**的
   正则表达式——分组名称将直接成为新的属性键。例如，`user_id=(?<user_id>\d+)`
   应用于类似「...for user_id=42...」的正文，会添加一个 `user_id: "42"`
   日志属性。
3. 点击 **Create rule**。

提取出的属性与其他日志属性一样显示——可在 Logs Explorer 中过滤，可用作
告警规则条件，与源应用程序直接设置的属性完全相同。

## 将 JSON 日志正文转换为属性

如果应用把 JSON 字符串作为日志正文输出（Serilog 的 JSON 格式化器、.NET
控制台 JSON 格式化器、大多数 Node 和 Python 结构化日志库），只需一条规则
就能把每个字段都变成日志属性，无需编写正则表达式。

1. 打开 **Pipeline Rules** → **New rule**，并将规则限定到输出 JSON 的服务。
2. 在 **Actions** 下选择 **Parse JSON**。源字段留空表示解析 `Body`，或者
   输入一个值为 JSON 的属性键。
3. 可选设置：
   - **Key prefix** —— 加在每个键前面（例如 `json.` 会得到
     `json.user.id`）。不设前缀时，解析出的键会覆盖同名属性。
   - **Max depth** —— 展平多少层对象（默认 5，最多 10）。
   - **Max keys** —— 每条日志最多写入多少个属性（默认 100，最多 500）。
4. 点击 **Create rule**。

形如 `{"msg":"login","user":{"id":7,"name":"ada"},"tags":["a","b"]}` 的
正文会添加 `msg=login`、`user.id=7`、`user.name=ada` 和
`tags=["a","b"]`。嵌套键用 `.` 连接。数组以及超过 **Max depth** 的对象
会作为 JSON 文本整体保留。`null` 值会被跳过。不是 JSON 对象的正文不会被
处理，正文本身也永远不会被修改。设计背景参见
[ADR-0070](../../../docs-internal/adr/0070-pipeline-rules-parse-json.md)。

## 根据 IP 地址添加国家和网络信息

IP 地址本身不包含所在位置或所属网络，这种对应关系来自查询文件。Flare 不附带
此类文件，请先下载一个 `.mmdb` 文件，例如 GeoLite2（MaxMind）、DB-IP Lite 或
IPinfo Lite，并查看其许可条款。

1. 为 `Flare.Ingest`（负责丰富日志）和 `Flare.Api`（负责预览）都配置文件路径，
   然后重启它们。使用 Docker Compose 时：

   ```yaml
   # docker-compose.override.yml
   services:
     ingest:
       volumes: ["./geoip:/geoip:ro"]
       environment: &geoip
         GeoIp__LocationDatabase: /geoip/GeoLite2-City.mmdb
         GeoIp__AsnDatabase: /geoip/GeoLite2-ASN.mmdb
     api:
       volumes: ["./geoip:/geoip:ro"]
       environment: *geoip
   ```

   可以只设置其中一个文件，也可以两个都设置。如果一个文件同时包含两类数据（如
   IPinfo Lite），只需设置 `GeoIp__LocationDatabase`。在 Kubernetes 上，请使用
   `ingest` 和 `api` 下的 `extraVolumes`、`extraVolumeMounts` 和 `extraEnv`
   （参见[使用 Helm 部署](../deploy/deploy-with-helm.zh-CN.md)）。
2. 打开 **Pipeline Rules** → **New rule**。在 **Actions** 下选择
   **Look up IP (GeoIP)**，并输入保存地址的属性，例如 `client.address`。
3. 可选设置 **key prefix**：`client.` 会得到 `client.geo.country.iso_code`。
4. 点击 **Create rule**。

![针对 client.address 的 GeoIP 操作，预览显示每条抽样日志将获得的国家、地区和城市](../../screenshots/manage-pipeline-rules-4-ch.webp)

要查看日志来自哪里，可将仪表板中的 Logs 面板显示为
[国家地图](../dashboards/build-custom-dashboards.zh-CN.md#将-logs-面板显示为国家地图)。

规则会添加文件中有数据的属性：
`geo.continent.code`、`geo.country.iso_code`、`geo.region.iso_code`、
`geo.locality.name`、`as.number`、`as.organization.name`。
`10.0.0.1` 之类的私有地址不会添加任何属性。如果属性是 `X-Forwarded-For` 列表，
则使用第一项；客户端可以伪造该项，因此不要将其用于安全决策。

如果只想存储国家而不存储地址，请在查询之后为同一属性添加一个 **Redact** 操作，
模式为 `.+`。

文件可以随时替换。Flare 每分钟检查一次（`GeoIp__ReloadInterval`），无需重启。
此前已存储的日志不会改变。设计背景参见
[ADR-0293](../../../docs-internal/adr/0293-pipeline-rules-geoip.md)。

## 保存前预览规则

![预览：抽样的 20 条日志中有 20 条会发生变化，并显示每条日志变化前后的文本](../../screenshots/manage-pipeline-rules-3-ch.webp)

在创建/编辑对话框中随时点击 **Preview**——无需先保存规则。Flare 会拉取
最多 20 条已经匹配该规则 **Applies to** 条件的最新日志，并在进程内对每
条日志运行你已配置的动作，不会保存任何内容，也不会影响真实的摄取流量。
你会看到一条摘要（「抽样的 20 条日志中有 N 条会发生变化」），以及每条
抽样日志的前后文本，发生变化的会被标记出来。

预览始终针对对话框当前、尚未保存的字段值运行——即使正在编辑一条已保存
的规则也是如此——因此它反映的是你正在输入的模式，而不是上次保存的版本。
如果当前没有日志匹配该条件，预览会明确提示，而不是显示空列表；可以尝试
放宽条件，或选择一个你确定正在活跃写日志的服务。

## 限定规则范围（不要让它不受限制）

未设置服务、级别或搜索过滤条件的规则将匹配**所有**日志——创建/编辑表单会
在此情况下显示明确的警告横幅，因此这是一个有意做出的决定，而不是意外发生
的情况。建议将规则限定到该模式实际适用的特定服务，尤其是在你还未确认新
模式的行为符合预期之前。

## 多条规则适用时的执行顺序

规则按创建顺序执行，每条规则都会看到前一条规则的输出结果。如果需要在另一
条规则脱敏之前，从*原始*正文中提取字段，请先创建提取规则。

## 禁用规则而不删除它

在创建/编辑对话框中关闭 **Enabled**（该规则在表格中的行会显示 **Disabled**
标记）。禁用的规则仍会保存，但不再被应用——便于在排查问题期间暂停某条规则
而不丢失其配置。

## 启用托管 PII 脱敏

除了手写正则规则，`Flare.Ingest` 还内置了一组检测器，可对电子邮件地址、
银行卡号（Luhn 校验）、IBAN（mod-97 校验）、JWT、`Bearer` 令牌和 PEM 私钥
进行脱敏。默认关闭。通过 `Flare.Ingest` 的配置启用（需要重启），或在仪表板中启用（见下文）：

```
PipelineRules__Pii__Enabled=true
# 可选：缩小检测器范围（默认全部）
PipelineRules__Pii__Detectors=Email,CreditCard,Jwt
```

可用的检测器有 `Email`、`CreditCard`、`Iban`、`Jwt`、`BearerToken` 和
`PrivateKey`。每个匹配项会被替换为带标签的掩码，例如 `[REDACTED:email]`。
扫描范围是每条日志的正文和日志属性值（不包括资源或作用域属性，也不包括
指标），在您自己的规则之前、模式聚类之前运行。未通过校验和的数字
串（如订单号和时间戳）保持不变。这是尽力而为的模式匹配，不提供保证；
针对您数据特有的内容请继续使用自定义规则。将 `PipelineRules__Enabled=false`
同样会关闭托管脱敏。

Span 同样被覆盖：span 属性、状态消息，以及 span 事件和链接的属性（`exception.message` 和 `exception.stacktrace` 所在位置）都会以相同方式脱敏。span 名称不会被扫描。

启用之前，可在 Pipeline Rules 页面点击 **预览 PII 脱敏**。它会扫描最多 500 条最近的日志（或在 **跨度** 标签页扫描跨度）并显示将被屏蔽的内容，不会写入任何数据。

同一对话框中还有 **扫描字段中的 PII**，这是一个只读扫描，按检测器列出看起来像 PII 的日志正文或属性字段，并给出计数和一个已屏蔽的示例。可用它在决定启用哪些检测器之前，先弄清 PII 位于何处。

### 从仪表板切换

管理员可以无需重启就覆盖配置值。在 **Settings > Pipeline rules** 中，
*托管 PII 脱敏*卡片提供 **遵循配置**（无覆盖，默认）、**开启** 和 **关闭**。
`Flare.Ingest` 每 30 秒（`PipelineRules__RefreshInterval`）轮询一次已保存的选择，
因此更改会在大约这段时间内在每个副本上生效。该选择优先于
`PipelineRules__Pii__Enabled`；检测器列表仍只能通过配置设置。
脱敏不会追溯：切换之前已存储的事件保留原始值。如果无法读取该设置，
`Flare.Ingest` 会保留它看到的最后一个值。成员可以看到该卡片；只有管理员可以更改，
每次更改都会写入审计日志（`pii-redaction-setting`）。

## 更改生效需要一点时间

新建、编辑或禁用的规则最多需要 30 秒才能生效——`Flare.Ingest` 按此间隔轮询
规则变更，而不是立即收到通知。该间隔是固定的，目前无法在仪表盘中配置。
