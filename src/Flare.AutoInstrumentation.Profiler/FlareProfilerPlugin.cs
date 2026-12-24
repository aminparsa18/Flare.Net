using OpenTelemetry.AutoInstrumentation.PluginApi;
using OpenTelemetry.AutoInstrumentation.PluginApi.ContinuousProfiling;
using OpenTelemetry.AutoInstrumentation.PluginApi.Telemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>
/// OpenTelemetry .NET Automatic Instrumentation plugin that sends the continuous profiler's
/// thread and allocation samples to Flare as OTLP profiles, each linked to the span that was
/// active when it was taken. Load it with
/// <c>OTEL_DOTNET_AUTO_PLUGINS="Flare.AutoInstrumentation.Profiler.FlareProfilerPlugin, Flare.AutoInstrumentation.Profiler"</c>.
/// See ADR-0290.
/// </summary>
public sealed class FlareProfilerPlugin : IPlugin, IContinuousProfilerPlugin, ITelemetryPlugin
{
    private readonly FlareProfilerSettings _settings = FlareProfilerSettings.FromEnvironment();
    private ResourceBuilder? _resourceBuilder;
    private KeyValuePair<string, object>[]? _resourceAttributes;

    /// <inheritdoc />
    public void Initializing()
    {
    }

    /// <inheritdoc />
    public void Initialized()
    {
    }

    /// <inheritdoc />
    public ContinuousProfilerConfiguration GetFirstContinuousProfilerConfiguration() => new()
    {
        ThreadSamplingEnabled = _settings.ThreadSamplingEnabled,
        ThreadSamplingInterval = _settings.ThreadSamplingIntervalMilliseconds,
        AllocationSamplingEnabled = _settings.AllocationSamplingEnabled,
        MaxMemorySamplesPerMinute = _settings.MaxAllocationSamplesPerMinute,
        ExportInterval = _settings.ExportInterval,
        ExportTimeout = _settings.ExportTimeout,
        Exporter = new FlareProfilerExporter(_settings, ResourceAttributes),
    };

    /// <summary>
    /// Keeps the builder the auto-instrumentation configures for traces, so profiles carry the
    /// same <c>service.name</c> (and the rest of the resource) as the spans they link to.
    /// </summary>
    public ResourceBuilder ConfigureResource(ResourceBuilder builder)
    {
        _resourceBuilder = builder;
        return builder;
    }

    /// <inheritdoc />
    public TracerProviderBuilder BeforeConfigureTracerProvider(TracerProviderBuilder builder) => builder;

    /// <inheritdoc />
    public TracerProviderBuilder AfterConfigureTracerProvider(TracerProviderBuilder builder) => builder;

    /// <inheritdoc />
    public MeterProviderBuilder BeforeConfigureMeterProvider(MeterProviderBuilder builder) => builder;

    /// <inheritdoc />
    public MeterProviderBuilder AfterConfigureMeterProvider(MeterProviderBuilder builder) => builder;

    /// <inheritdoc />
    public void TracerProviderInitialized(TracerProvider tracerProvider)
    {
    }

    /// <inheritdoc />
    public void MeterProviderInitialized(MeterProvider meterProvider)
    {
    }

    /// <summary>
    /// Built on the first export, after every plugin and detector has added to the builder. Without
    /// one (tracing disabled), the SDK default still reads <c>OTEL_SERVICE_NAME</c> and
    /// <c>OTEL_RESOURCE_ATTRIBUTES</c>.
    /// </summary>
    private IEnumerable<KeyValuePair<string, object>> ResourceAttributes() =>
        _resourceAttributes ??= [.. (_resourceBuilder ?? ResourceBuilder.CreateDefault()).Build().Attributes];
}
