using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using OpenTelemetry.AutoInstrumentation.PluginApi.ContinuousProfiling;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>
/// Receives the native profiler's buffers on the auto-instrumentation's export thread, maps each
/// batch to one OTLP profiles request and posts it, gzip-compressed, to Flare's
/// <c>/v1development/profiles</c>. A failed export drops that batch: profiles are sampled data,
/// and blocking or buffering would only make the native buffers overflow (its "escape hatch").
/// Nothing here throws into the host application.
/// </summary>
internal sealed class FlareProfilerExporter : IContinuousProfilerExporter, IDisposable
{
    private static readonly MediaTypeHeaderValue Protobuf = new("application/x-protobuf");
    private static readonly TimeSpan ErrorLogInterval = TimeSpan.FromMinutes(1);

    private readonly FlareProfilerSettings _settings;
    private readonly Func<IEnumerable<KeyValuePair<string, object>>> _resourceAttributes;
    private readonly HttpClient _httpClient;
    private readonly Action<string> _log;
    private readonly string? _version = ScopeVersion();
    private DateTime _lastErrorLogged = DateTime.MinValue;

    public FlareProfilerExporter(
        FlareProfilerSettings settings,
        Func<IEnumerable<KeyValuePair<string, object>>> resourceAttributes,
        HttpMessageHandler? handler = null,
        Action<string>? log = null)
    {
        _settings = settings;
        _resourceAttributes = resourceAttributes;
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.Timeout = settings.ExportTimeout;
        _log = log ?? (message => Console.Error.WriteLine("[Flare profiler] " + message));
    }

    /// <summary>Requests that reached Flare and were accepted; for tests and diagnostics.</summary>
    public int ExportedRequests { get; private set; }

    public void ExportThreadSamples(byte[] buffer, int read, uint samplingInterval, CancellationToken cancellationToken)
    {
        var samples = Parse(buffer, read, NativeSampleParser.ParseThreadSamples);
        Export(samples, ProfileKind.ThreadSamples, samplingInterval * 1_000_000L, cancellationToken);
    }

    public void ExportAllocationSamples(byte[] buffer, int read, CancellationToken cancellationToken)
    {
        var samples = Parse(buffer, read, NativeSampleParser.ParseAllocationSamples);
        Export(samples, ProfileKind.Allocations, 0, cancellationToken);
    }

    public void Dispose() => _httpClient.Dispose();

    private static List<ThreadSample> Parse(byte[] buffer, int read, ParseBuffer parse) =>
        buffer is null || read <= 0 ? [] : parse(buffer.AsSpan(0, Math.Min(read, buffer.Length)));

    private delegate List<ThreadSample> ParseBuffer(ReadOnlySpan<byte> buffer);

    private void Export(List<ThreadSample> samples, ProfileKind kind, long periodNanoseconds, CancellationToken cancellationToken)
    {
        if (samples.Count == 0)
        {
            return;
        }

        try
        {
            var payload = ProfileRequestEncoder.Encode(samples, kind, periodNanoseconds, _resourceAttributes(), _version);
            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.Endpoint)
            {
                Content = Gzip(payload),
            };
            foreach (var (key, value) in _settings.Headers)
            {
                request.Headers.TryAddWithoutValidation(key, value);
            }

            using var response = _httpClient.Send(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                ExportedRequests++;
            }
            else
            {
                LogError($"export to {_settings.Endpoint} failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown or export timeout: the batch is dropped.
        }
        catch (Exception ex)
        {
            LogError($"export to {_settings.Endpoint} failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static ByteArrayContent Gzip(byte[] payload)
    {
        using var output = new MemoryStream(payload.Length / 4 + 64);
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(payload);
        }
        var content = new ByteArrayContent(output.ToArray());
        content.Headers.ContentType = Protobuf;
        content.Headers.ContentEncoding.Add("gzip");
        return content;
    }

    /// <summary>At most one message a minute: a down endpoint would otherwise log twice a second.</summary>
    private void LogError(string message)
    {
        var now = DateTime.UtcNow;
        if (now - _lastErrorLogged < ErrorLogInterval)
        {
            return;
        }
        _lastErrorLogged = now;
        try
        {
            _log(message);
        }
        catch
        {
            // Logging must not break the export thread either.
        }
    }

    private static string? ScopeVersion()
    {
        var version = typeof(FlareProfilerExporter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version?.Split('+')[0];
    }
}
