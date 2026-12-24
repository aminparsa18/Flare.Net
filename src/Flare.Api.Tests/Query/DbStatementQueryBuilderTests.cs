using Flare.Api.Model;
using Flare.Api.Query;
using Xunit;

namespace Flare.Api.Tests.Query;

public class DbStatementQueryBuilderTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Build_Default_GroupsByServiceSystemStatement_SlowestP95First()
    {
        var result = DbStatementQueryBuilder.Build(new DbStatementsRequest(), 60, End);

        Assert.Contains("GROUP BY ServiceName, System, Statement", result.Sql);
        Assert.Contains("ORDER BY Quantiles[2] DESC", result.Sql);
        Assert.Contains("sum(SampleWeight) AS CallCount", result.Sql);
        Assert.DoesNotContain("HAVING", result.Sql);
        Assert.DoesNotContain("{service:String}", result.Sql);
        Assert.DoesNotContain("{system:String}", result.Sql);

        var parameters = result.Parameters.ToDictionary();
        Assert.Equal(End.AddHours(-1).UtcDateTime, parameters["from"]);
        Assert.Equal((uint)DbStatementQueryBuilder.MaxRows + 1, parameters["limit"]);
    }

    [Theory]
    [InlineData(DbStatementSort.TotalDuration, "ORDER BY TotalDurationMs DESC")]
    [InlineData(DbStatementSort.CallCount, "ORDER BY CallCount DESC")]
    [InlineData(DbStatementSort.ErrorCount, "ORDER BY ErrorCount DESC")]
    public void Build_SortBy_PicksOrderColumn(DbStatementSort sort, string expected) =>
        Assert.Contains(expected, DbStatementQueryBuilder.Build(new DbStatementsRequest { SortBy = sort }, 60, End).Sql);

    [Fact]
    public void Build_Filters_AreBoundAsParameters()
    {
        var result = DbStatementQueryBuilder.Build(
            new DbStatementsRequest { Service = "orders-api", System = "postgresql", Search = " o'rders " }, 60, End);

        Assert.Contains("ServiceName = {service:String}", result.Sql);
        Assert.Contains("= {system:String}", result.Sql);
        Assert.Contains("HAVING positionCaseInsensitiveUTF8(Statement, {search:String}) > 0", result.Sql);
        Assert.DoesNotContain("o'rders", result.Sql);

        var parameters = result.Parameters.ToDictionary();
        Assert.Equal("orders-api", parameters["service"]);
        Assert.Equal("postgresql", parameters["system"]);
        Assert.Equal("o'rders", parameters["search"]);
    }

    [Fact]
    public void Build_AndFacets_ApplyTheProjectServiceScope()
    {
        ServiceScope.Current = ["team-a"];
        try
        {
            Assert.Contains("scopeExact", DbStatementQueryBuilder.Build(new DbStatementsRequest(), 60, End).Sql);
            Assert.Contains("scopeExact", DbStatementQueryBuilder.BuildFacets(60, End).Sql);
        }
        finally
        {
            ServiceScope.Current = null;
        }
    }

    [Fact]
    public void StatementExpr_FallsBackToOperationThenSpanName() =>
        Assert.EndsWith($"{ServiceCallBreakdownQueryBuilder.DbOperationExpr}, Name)", DbStatementQueryBuilder.StatementExpr);
}
