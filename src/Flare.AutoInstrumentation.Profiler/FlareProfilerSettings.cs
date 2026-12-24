using System.Globalization;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>
/// Plugin settings, read from environment variables because the auto-instrumentation loads the
/// plugin before any app configuration exists. The endpoint and headers follow the standard
/// OTLP exporter variables, so one <c>OTEL_EXPORTER_OTLP_*</c> setup covers traces and profiles.
/// </summary>
internal sealed record FlareProfilerSettings
{
    public const string DefaultEndpoint = "http://localhost:4318/v1development/profiles";
    public const string ProfilesPath = "/v1development/profiles";

    /// <summary>The lowest interval the upstream profiler documents as supported is 1000 ms; below 100 ms is refused.</summary>
    public const uint MinimumIntervalMilliseconds = 100;

    public Uri Endpoint { get; init; } = new(DefaultEndpoint);

    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    public bool ThreadSamplingEnabled { get; init; } = true;

    public uint ThreadSamplingIntervalMilliseconds { get; init; } = 1000;

    public bool AllocationSamplingEnabled { get; init; }

    public uint MaxAllocationSamplesPerMinute { get; init; } = 200;

    public TimeSpan ExportInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan ExportTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public static FlareProfilerSettings FromEnvironment() => From(Environment.GetEnvironmentVariable);

    public static FlareProfilerSettings From(Func<string, string?> env)
    {
        var defaults = new FlareProfilerSettings();
        return new FlareProfilerSettings
        {
            Endpoint = ResolveEndpoint(env),
            Headers = ParseHeaders(NonEmpty(env("OTEL_EXPORTER_OTLP_PROFILES_HEADERS")) ?? env("OTEL_EXPORTER_OTLP_HEADERS")),
            ThreadSamplingEnabled = Bool(env("FLARE_PROFILER_THREAD_SAMPLING"), defaults.ThreadSamplingEnabled),
            ThreadSamplingIntervalMilliseconds = Math.Max(
                MinimumIntervalMilliseconds,
                UInt(env("FLARE_PROFILER_INTERVAL_MS"), defaults.ThreadSamplingIntervalMilliseconds)),
            AllocationSamplingEnabled = Bool(env("FLARE_PROFILER_ALLOCATIONS"), defaults.AllocationSamplingEnabled),
            MaxAllocationSamplesPerMinute = Math.Max(
                1u,
                UInt(env("FLARE_PROFILER_ALLOCATIONS_PER_MINUTE"), defaults.MaxAllocationSamplesPerMinute)),
            ExportTimeout = TimeSpan.FromMilliseconds(Math.Max(
                100u,
                UInt(env("FLARE_PROFILER_EXPORT_TIMEOUT_MS"), (uint)defaults.ExportTimeout.TotalMilliseconds))),
        };
    }

    /// <summary>
    /// <c>OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT</c> is the full URL, as the per-signal variables are
    /// for traces/metrics/logs; otherwise <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is a base the profiles
    /// path is appended to. Profiles always go over OTLP/HTTP.
    /// </summary>
    internal static Uri ResolveEndpoint(Func<string, string?> env)
    {
        if (NonEmpty(env("OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT")) is { } full
            && Uri.TryCreate(full, UriKind.Absolute, out var fullUri))
        {
            return fullUri;
        }
        if (NonEmpty(env("OTEL_EXPORTER_OTLP_ENDPOINT")) is { } baseEndpoint
            && Uri.TryCreate(baseEndpoint.TrimEnd('/') + ProfilesPath, UriKind.Absolute, out var baseUri))
        {
            return baseUri;
        }
        return new Uri(DefaultEndpoint);
    }

    /// <summary>The OTLP header format: <c>key1=value1,key2=value2</c>, values URL-encoded.</summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> ParseHeaders(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var headers = new List<KeyValuePair<string, string>>();
        foreach (var pair in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }
            var key = pair[..separator].Trim();
            var value = Uri.UnescapeDataString(pair[(separator + 1)..].Trim());
            if (key.Length > 0)
            {
                headers.Add(new(key, value));
            }
        }
        return headers;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool Bool(string? value, bool fallback) =>
        bool.TryParse(value?.Trim(), out var parsed) ? parsed : fallback;

    private static uint UInt(string? value, uint fallback) =>
        uint.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;
}
