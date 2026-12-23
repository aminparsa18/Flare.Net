using ClickHouse.Driver.ADO.Parameters;
using ClickHouse.Driver.Utility;
using Flare.Api.Model;

namespace Flare.Api.Query;

/// <summary>The SQL and parameters for one client-drops read.</summary>
public sealed record ClientDropsSql(string Sql, ClickHouseParameterCollection Parameters);

/// <summary>
/// Pure SQL for the Ingestion page's "Dropped in the app" table: per service and signal, the
/// window's increase of the OpenTelemetry .NET SDK's batch-processor counters, split by their
/// <c>error.type</c> attribute (none = handed to the exporter, <c>queue_full</c>,
/// <c>already_shutdown</c>).
/// </summary>
/// <remarks>
/// <para>
/// The metric names are the SDK's experimental self-observability ones (meter
/// <c>otel.sdk.experimental</c>, OpenTelemetry .NET 1.18 and later). Re-check them on each SDK bump,
/// together with <c>Flare.OpenTelemetry</c>'s and <c>Flare.Maui</c>'s meter name.
/// </para>
/// <para>
/// Same reset-aware increase as <see cref="MetricAlertConditionQueryBuilder"/>'s Sum branch, with two
/// differences. A series is one app instance, so the window partitions by the whole resource as well
/// as the data point attributes: two replicas of a service send the same <c>otel.component.name</c>,
/// and interleaving their cumulative values would read as resets. And the scan starts
/// <see cref="BaselineLookback"/> before the window. A series' first point in the window then has an
/// earlier point to subtract from when the app was already running, and when it has none the series
/// is new (the SDK exports every cumulative series on every collection, so a missing earlier point
/// means the counter first moved since the previous export) and its whole value counts. Without
/// this, the first <c>queue_full</c> burst of an app would read as zero: that series only appears
/// when the first record is dropped.
/// </para>
/// </remarks>
public static class ClientDropsQueryBuilder
{
    public const string SpanMetric = "otel.sdk.processor.span.processed";
    public const string LogMetric = "otel.sdk.processor.log.processed";
    public const string QueueFull = "queue_full";
    public const string AlreadyShutdown = "already_shutdown";

    /// <summary>How far before the window the scan reaches for each series' baseline point; well over the SDK's 60-second default export interval.</summary>
    public static readonly TimeSpan BaselineLookback = TimeSpan.FromMinutes(15);

    /// <summary>Same default and range as <c>/api/ingestion/stats</c> and <c>/api/ingestion/pipeline</c>.</summary>
    public static int ClampMinutes(int requested) => Math.Clamp(requested <= 0 ? 60 : requested, 1, 1440);

    /// <summary>
    /// Columns: <c>ServiceName</c>, <c>MetricName</c>, <c>ErrorType</c> (empty for success),
    /// <c>Increase</c> (Float64). One row per combination that had any point in the window.
    /// </summary>
    public static ClientDropsSql Build(int windowMinutes, DateTimeOffset now)
    {
        var parameters = new ClickHouseParameterCollection();
        var from = now - TimeSpan.FromMinutes(windowMinutes);
        parameters.AddParameter("from", from.UtcDateTime);
        parameters.AddParameter("scanFrom", (from - BaselineLookback).UtcDateTime);
        parameters.AddParameter("to", now.UtcDateTime);

        const string sql =
            "WITH ranked AS (\n" +
            "  SELECT ServiceName, MetricName, DataPointAttributes['error.type'] AS ErrorType,\n" +
            "    Time, Value, AggregationTemporality,\n" +
            "    row_number() OVER w AS SeriesRowNum,\n" +
            "    Value - lagInFrame(Value) OVER w AS RawDelta\n" +
            "  FROM metrics_sum\n" +
            $"  WHERE MetricName IN ('{SpanMetric}', '{LogMetric}')\n" +
            "    AND Time >= {scanFrom:DateTime64(9)} AND Time < {to:DateTime64(9)}\n" +
            "  WINDOW w AS (PARTITION BY ServiceName, MetricName, toString(ResourceAttributes), toString(DataPointAttributes) ORDER BY Time)\n" +
            ")\n" +
            "SELECT ServiceName, MetricName, ErrorType, sum(multiIf(\n" +
            "    AggregationTemporality = 'AGGREGATION_TEMPORALITY_DELTA', Value,\n" +
            "    SeriesRowNum = 1, Value,\n" +
            "    RawDelta < 0, Value,\n" +
            "    RawDelta\n" +
            "  )) AS Increase\n" +
            "FROM ranked\n" +
            "WHERE Time >= {from:DateTime64(9)}\n" +
            "GROUP BY ServiceName, MetricName, ErrorType\n" +
            "ORDER BY ServiceName, MetricName";

        return new ClientDropsSql(sql, parameters);
    }

    /// <summary>One <see cref="Build"/> result row.</summary>
    public readonly record struct Row(string ServiceName, string MetricName, string ErrorType, double Increase);

    /// <summary>
    /// Folds rows into one entry per service and signal. An unknown <c>error.type</c> counts as
    /// neither drop column (the SDK only sends the two above today); an unknown metric name is skipped.
    /// </summary>
    public static IReadOnlyList<ClientDropsEntry> Fold(IEnumerable<Row> rows)
    {
        var entries = new Dictionary<(string Service, IngestionSignal Signal), ClientDropsEntry>();
        foreach (var row in rows)
        {
            IngestionSignal? signal = row.MetricName switch
            {
                SpanMetric => IngestionSignal.Traces,
                LogMetric => IngestionSignal.Logs,
                _ => null,
            };
            if (signal is not { } s || !double.IsFinite(row.Increase))
            {
                continue;
            }

            var count = (long)Math.Round(Math.Max(0, row.Increase));
            var key = (row.ServiceName, s);
            var entry = entries.GetValueOrDefault(key) ?? new ClientDropsEntry(row.ServiceName, s, 0, 0, 0);
            entries[key] = row.ErrorType switch
            {
                "" => entry with { Processed = entry.Processed + count },
                QueueFull => entry with { QueueFull = entry.QueueFull + count },
                AlreadyShutdown => entry with { AlreadyShutdown = entry.AlreadyShutdown + count },
                _ => entry,
            };
        }

        return [.. entries.Values.OrderBy(e => e.ServiceName, StringComparer.Ordinal).ThenBy(e => e.Signal)];
    }
}
