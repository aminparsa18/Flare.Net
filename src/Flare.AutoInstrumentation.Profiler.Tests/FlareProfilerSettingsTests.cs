using Xunit;

namespace Flare.AutoInstrumentation.Profiler.Tests;

public class FlareProfilerSettingsTests
{
    private static FlareProfilerSettings From(params (string Key, string Value)[] env)
    {
        var map = env.ToDictionary(e => e.Key, e => e.Value);
        return FlareProfilerSettings.From(key => map.GetValueOrDefault(key));
    }

    [Fact]
    public void Defaults_ThreadSamplingEverySecondToLocalFlare()
    {
        var settings = From();

        Assert.Equal(new Uri("http://localhost:4318/v1development/profiles"), settings.Endpoint);
        Assert.True(settings.ThreadSamplingEnabled);
        Assert.Equal(1000u, settings.ThreadSamplingIntervalMilliseconds);
        Assert.False(settings.AllocationSamplingEnabled);
        Assert.Empty(settings.Headers);
    }

    [Theory]
    [InlineData("http://flare:4318", "http://flare:4318/v1development/profiles")]
    [InlineData("https://flare.example.com/otlp/", "https://flare.example.com/otlp/v1development/profiles")]
    public void BaseEndpoint_GetsTheProfilesPath(string configured, string expected)
    {
        Assert.Equal(new Uri(expected), From(("OTEL_EXPORTER_OTLP_ENDPOINT", configured)).Endpoint);
    }

    [Fact]
    public void ProfilesEndpoint_IsUsedAsIsAndWinsOverTheBase()
    {
        var settings = From(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4317"),
            ("OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT", "http://flare:4318/v1development/profiles"));

        Assert.Equal(new Uri("http://flare:4318/v1development/profiles"), settings.Endpoint);
    }

    [Fact]
    public void Headers_FollowTheOtlpFormat_AndPerSignalHeadersWin()
    {
        Assert.Equal(
            [new("Authorization", "Bearer flr_x"), new("X-Scope", "a=b")],
            From(("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=Bearer%20flr_x, X-Scope=a=b,broken")).Headers);

        Assert.Equal(
            [new("Authorization", "Bearer profiles")],
            From(("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=Bearer all"),
                 ("OTEL_EXPORTER_OTLP_PROFILES_HEADERS", "Authorization=Bearer profiles")).Headers);
    }

    [Fact]
    public void FlareVariables_TuneSampling_WithFloorsAndBadValuesIgnored()
    {
        var settings = From(
            ("FLARE_PROFILER_INTERVAL_MS", "10"),
            ("FLARE_PROFILER_ALLOCATIONS", "true"),
            ("FLARE_PROFILER_ALLOCATIONS_PER_MINUTE", "nope"),
            ("FLARE_PROFILER_THREAD_SAMPLING", "false"));

        Assert.Equal(FlareProfilerSettings.MinimumIntervalMilliseconds, settings.ThreadSamplingIntervalMilliseconds);
        Assert.True(settings.AllocationSamplingEnabled);
        Assert.Equal(200u, settings.MaxAllocationSamplesPerMinute);
        Assert.False(settings.ThreadSamplingEnabled);
    }
}
