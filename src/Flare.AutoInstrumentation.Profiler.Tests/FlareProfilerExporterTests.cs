using System.IO.Compression;
using System.Net;
using OpenTelemetry.Proto.Collector.Profiles.V1Development;
using Xunit;

namespace Flare.AutoInstrumentation.Profiler.Tests;

public class FlareProfilerExporterTests
{
    private static readonly KeyValuePair<string, object>[] Resource = [new("service.name", "checkout")];

    private static byte[] OneBatch() => new NativeBuffer()
        .StartBatch(1_766_000_000_000)
        .ThreadSample("worker", "0af7651916cd43dd8448eb211c80319c", "b7ad6b7169203331", "Work", "Main")
        .EndBatch()
        .ToArray();

    [Fact]
    public void ThreadBatch_IsPostedGzippedWithHeadersAndTheBatchInterval()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        var settings = new FlareProfilerSettings
        {
            Endpoint = new Uri("http://flare:4318/v1development/profiles"),
            Headers = [new("Authorization", "Bearer flr_ingest_test")],
        };
        using var exporter = new FlareProfilerExporter(settings, () => Resource, handler);

        // A larger buffer than the filled length, as the native side hands over.
        var batch = OneBatch();
        var buffer = new byte[batch.Length + 64];
        batch.CopyTo(buffer, 0);
        exporter.ExportThreadSamples(buffer, batch.Length, 2_000, CancellationToken.None);

        Assert.Equal(1, exporter.ExportedRequests);
        Assert.Equal(new Uri("http://flare:4318/v1development/profiles"), handler.Uri);
        Assert.Equal("Bearer flr_ingest_test", handler.Authorization);
        Assert.Equal("gzip", handler.ContentEncoding);
        Assert.Equal("application/x-protobuf", handler.ContentType);

        var request = ExportProfilesServiceRequest.Parser.ParseFrom(Gunzip(handler.Body!));
        var profile = request.ResourceProfiles[0].ScopeProfiles[0].Profiles[0];
        Assert.Equal(2_000_000_000, profile.Period);
        Assert.Single(profile.Samples);
    }

    [Fact]
    public void EmptyOrUnparseableBuffers_SendNothing()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        using var exporter = new FlareProfilerExporter(new FlareProfilerSettings(), () => Resource, handler);

        exporter.ExportThreadSamples([], 0, 1_000, CancellationToken.None);
        exporter.ExportThreadSamples([0xFF, 0x00], 2, 1_000, CancellationToken.None);
        exporter.ExportAllocationSamples(new byte[16], 16, CancellationToken.None);

        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void Failures_NeverThrow_AndAreLoggedAtMostOnceAMinute()
    {
        var logged = new List<string>();
        var failing = new CapturingHandler(HttpStatusCode.Unauthorized);
        using var rejected = new FlareProfilerExporter(new FlareProfilerSettings(), () => Resource, failing, logged.Add);

        rejected.ExportThreadSamples(OneBatch(), OneBatch().Length, 1_000, CancellationToken.None);
        rejected.ExportThreadSamples(OneBatch(), OneBatch().Length, 1_000, CancellationToken.None);

        Assert.Equal(2, failing.Calls);
        Assert.Equal(0, rejected.ExportedRequests);
        Assert.Contains("401", Assert.Single(logged));

        logged.Clear();
        using var unreachable = new FlareProfilerExporter(
            new FlareProfilerSettings(), () => Resource, new ThrowingHandler(), logged.Add);
        unreachable.ExportThreadSamples(OneBatch(), OneBatch().Length, 1_000, CancellationToken.None);
        Assert.Contains("HttpRequestException", Assert.Single(logged));

        logged.Clear();
        using var badResource = new FlareProfilerExporter(
            new FlareProfilerSettings(), () => throw new InvalidOperationException("detector failed"), failing, logged.Add);
        badResource.ExportThreadSamples(OneBatch(), OneBatch().Length, 1_000, CancellationToken.None);
        Assert.Contains("detector failed", Assert.Single(logged));
    }

    private static byte[] Gunzip(byte[] body)
    {
        using var input = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>The exporter sends synchronously on the profiler thread, so the handler overrides Send.</summary>
    private sealed class CapturingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Authorization { get; private set; }
        public string? ContentEncoding { get; private set; }
        public string? ContentType { get; private set; }
        public byte[]? Body { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Uri = request.RequestUri;
            Authorization = request.Headers.TryGetValues("Authorization", out var auth) ? auth.Single() : null;
            ContentEncoding = string.Join(",", request.Content!.Headers.ContentEncoding);
            ContentType = request.Content.Headers.ContentType?.MediaType;
            using var stream = new MemoryStream();
            request.Content.CopyTo(stream, null, cancellationToken);
            Body = stream.ToArray();
            return new HttpResponseMessage(status);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }
}
