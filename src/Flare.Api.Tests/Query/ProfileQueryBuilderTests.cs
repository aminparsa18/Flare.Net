using Flare.Api.Model;
using Flare.Api.Query;
using Xunit;

namespace Flare.Api.Tests.Query;

public class ProfileQueryBuilderTests
{
    private static readonly DateTimeOffset End = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, ProfileQueryBuilder.DefaultWindowMinutes)]
    [InlineData(0, ProfileQueryBuilder.DefaultWindowMinutes)]
    [InlineData(15, 15)]
    [InlineData(100_000, ProfileQueryBuilder.MaxWindowMinutes)]
    public void ClampWindowMinutes_ClampsAndDefaults(int? requested, int expected)
    {
        Assert.Equal(expected, ProfileQueryBuilder.ClampWindowMinutes(requested));
    }

    [Fact]
    public void BuildFlameGraph_FiltersServiceAndSampleType_AsBoundParameters()
    {
        var built = ProfileQueryBuilder.BuildFlameGraph(new FlameGraphRequest { Service = "checkout'; DROP", SampleType = "cpu" }, 60, End);

        Assert.Contains("ServiceName = {service:String}", built.Sql);
        Assert.Contains("SampleType = {sampleType:String}", built.Sql);
        Assert.DoesNotContain("DROP", built.Sql);
        Assert.DoesNotContain("TraceId", built.Sql);
    }

    [Fact]
    public void BuildFlameGraph_EmptyService_StillFiltersToTheSeriesWithoutAServiceName()
    {
        var built = ProfileQueryBuilder.BuildFlameGraph(new FlameGraphRequest { Service = "", SampleType = "cpu" }, 60, End);

        Assert.Contains("ServiceName = {service:String}", built.Sql);
    }

    [Fact]
    public void BuildFlameGraph_NarrowsToTheSpan_WhenTraceAndSpanAreGiven()
    {
        var built = ProfileQueryBuilder.BuildFlameGraph(
            new FlameGraphRequest { Service = "s", SampleType = "cpu", TraceId = "ABC", SpanId = "DEF" }, 60, End);

        Assert.Contains("TraceId = {traceId:String}", built.Sql);
        Assert.Contains("SpanId = {spanId:String}", built.Sql);
    }

    [Fact]
    public void BuildFlameGraph_GroupsByStack_HeaviestFirst_AndFetchesOneRowOverTheCap()
    {
        var built = ProfileQueryBuilder.BuildFlameGraph(new FlameGraphRequest { Service = "s", SampleType = "cpu" }, 60, End);

        Assert.Contains("GROUP BY StackHash, Stack", built.Sql);
        Assert.Contains("ORDER BY Total DESC", built.Sql);
        Assert.Contains("LIMIT {limit:UInt32}", built.Sql);
    }

    [Fact]
    public void BuildTypes_GroupsBySeries_WithoutAServiceFilter()
    {
        var built = ProfileQueryBuilder.BuildTypes(60, End);

        Assert.Contains("GROUP BY Service, SampleType, SampleUnit", built.Sql);
        Assert.DoesNotContain("{service:String}", built.Sql);
    }

    [Fact]
    public void BuildProfiledSpans_FiltersByTrace_InThePaddedRange_AndSkipsUnlinkedSamples()
    {
        var ms = End.ToUnixTimeMilliseconds();
        var built = ProfileQueryBuilder.BuildProfiledSpans(new ProfiledSpansRequest { TraceId = "ABC", FromUnixMs = ms, ToUnixMs = ms + 1000 });

        Assert.Contains("TraceId = {traceId:String}", built.Sql);
        Assert.Contains("SpanId != ''", built.Sql);
        Assert.Contains("GROUP BY SpanId, Service, SampleType, SampleUnit", built.Sql);
        var values = built.Parameters.Cast<System.Data.Common.DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value);
        Assert.Equal("abc", values["traceId"]);
        Assert.Equal((End - ProfileQueryBuilder.SpansPadding).UtcDateTime, values["from"]);
        Assert.Equal((End.AddSeconds(1) + ProfileQueryBuilder.SpansPadding).UtcDateTime, values["to"]);
    }

    [Theory]
    [InlineData("abc", 1000L, 1000L, true)]
    [InlineData("", 1000L, 2000L, false)]
    [InlineData("abc", null, 2000L, false)]
    [InlineData("abc", 1000L, null, false)]
    [InlineData("abc", 2000L, 1000L, false)]
    [InlineData("abc", 1000L, long.MaxValue, false)]
    public void IsValid_NeedsATraceAndAnOrderedRange(string traceId, long? from, long? to, bool expected)
    {
        Assert.Equal(expected, ProfileQueryBuilder.IsValid(new ProfiledSpansRequest { TraceId = traceId, FromUnixMs = from, ToUnixMs = to }));
    }

    [Fact]
    public void Where_AppliesTheProjectScope()
    {
        ServiceScope.Current = ["checkout", "web-*"];
        try
        {
            var built = ProfileQueryBuilder.BuildTypes(60, End);

            Assert.Contains("scopeExact", built.Sql);
        }
        finally
        {
            ServiceScope.Current = null;
        }
    }
}
