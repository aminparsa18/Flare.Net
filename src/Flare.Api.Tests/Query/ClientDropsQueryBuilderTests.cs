using Flare.Api.Model;
using Flare.Api.Query;
using Xunit;

namespace Flare.Api.Tests.Query;

public class ClientDropsQueryBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Build_scans_from_the_baseline_but_sums_only_the_window()
    {
        var built = ClientDropsQueryBuilder.Build(60, Now);

        Assert.Equal(Now.AddMinutes(-60).UtcDateTime, built.Parameters["from"].Value);
        Assert.Equal(Now.AddMinutes(-75).UtcDateTime, built.Parameters["scanFrom"].Value);
        Assert.Contains("Time >= {scanFrom:DateTime64(9)}", built.Sql);
        Assert.Contains("WHERE Time >= {from:DateTime64(9)}", built.Sql);
        // One series per app instance, not per service.
        Assert.Contains("toString(ResourceAttributes)", built.Sql);
        Assert.Contains("'otel.sdk.processor.span.processed'", built.Sql);
        Assert.Contains("'otel.sdk.processor.log.processed'", built.Sql);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-5, 60)]
    [InlineData(5000, 1440)]
    [InlineData(15, 15)]
    public void ClampMinutes_defaults_and_caps(int requested, int expected) =>
        Assert.Equal(expected, ClientDropsQueryBuilder.ClampMinutes(requested));

    [Fact]
    public void Fold_splits_by_error_type_per_service_and_signal()
    {
        var entries = ClientDropsQueryBuilder.Fold(
        [
            new("checkout", ClientDropsQueryBuilder.SpanMetric, "", 1000),
            new("checkout", ClientDropsQueryBuilder.SpanMetric, "queue_full", 42),
            new("checkout", ClientDropsQueryBuilder.LogMetric, "", 300.4),
            new("checkout", ClientDropsQueryBuilder.LogMetric, "already_shutdown", 3),
            new("api", ClientDropsQueryBuilder.SpanMetric, "", 10),
        ]);

        Assert.Equal(
        [
            new ClientDropsEntry("api", IngestionSignal.Traces, 10, 0, 0),
            new ClientDropsEntry("checkout", IngestionSignal.Logs, 300, 0, 3),
            new ClientDropsEntry("checkout", IngestionSignal.Traces, 1000, 42, 0),
        ], entries);
    }

    [Fact]
    public void Fold_skips_unknown_metrics_and_bad_values_and_ignores_unknown_error_types()
    {
        var entries = ClientDropsQueryBuilder.Fold(
        [
            new("a", "some.other.metric", "", 5),
            new("a", ClientDropsQueryBuilder.SpanMetric, "", double.NaN),
            new("a", ClientDropsQueryBuilder.SpanMetric, "export_failed", 7),
            new("a", ClientDropsQueryBuilder.SpanMetric, "queue_full", -2),
        ]);

        Assert.Equal([new ClientDropsEntry("a", IngestionSignal.Traces, 0, 0, 0)], entries);
    }
}
