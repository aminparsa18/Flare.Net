using MemoryPack;

namespace Flare.Api.Model;

/// <summary>
/// One service's OpenTelemetry SDK batch-processor counts for one signal over the window, read
/// from the SDK's own <c>otel.sdk.processor.span.processed</c>/<c>otel.sdk.processor.log.processed</c>
/// counters (see <see cref="Query.ClientDropsQueryBuilder"/>). Only apps that opted in send them
/// (<c>Flare.OpenTelemetry</c>/<c>Flare.Maui</c>'s <c>ReportDroppedTelemetry</c>, or any SDK app
/// that adds the <c>otel.sdk.experimental</c> meter). <see cref="Processed"/> is what the processor
/// handed to its exporter; <see cref="QueueFull"/> and <see cref="AlreadyShutdown"/> were dropped
/// in the app and never sent. Export failures after that point are not counted here.
/// </summary>
[MemoryPackable]
[GenerateTypeScript]
public sealed partial record ClientDropsEntry(
    string ServiceName,
    IngestionSignal Signal,
    long Processed,
    long QueueFull,
    long AlreadyShutdown);

/// <summary><c>GET /api/ingestion/client-drops?minutes=60</c> response, sorted by service then signal.</summary>
[MemoryPackable]
[GenerateTypeScript]
public sealed partial record ClientDropsResponse(int WindowMinutes, IReadOnlyList<ClientDropsEntry> Entries);
