using ClickHouse.Driver.ADO.Parameters;
using ClickHouse.Driver.Utility;
using Flare.Api.Model;

namespace Flare.Api.Query;

/// <summary>Fully-built <c>SELECT</c> for the database statements view.</summary>
public sealed record DbStatementSql(string Sql, ClickHouseParameterCollection Parameters);

/// <summary>
/// Pure SQL builder for <c>POST /api/traces/db-statements</c>: every database span in a window
/// grouped by service, system and normalized statement, with rate, errors and percentiles.
/// </summary>
/// <remarks>
/// Fills the gap between its neighbours: <see cref="NPlusOneQueryBuilder"/> only sees statements
/// one parent repeated many times, so a slow query that runs once per request never shows there,
/// and <see cref="ServiceCallBreakdownQueryBuilder"/> stops at system + operation. Computed from
/// <c>spans</c> at query time like the N+1 list, not pre-aggregated: a statement is unbounded
/// cardinality (any app that inlines something the normalizer misses), which is a poor rollup key.
/// Counts and percentiles are weighted by <c>SampleWeight</c> (ADR-0122).
/// </remarks>
public static class DbStatementQueryBuilder
{
    public const int MaxRows = 100;

    /// <summary>
    /// <see cref="NPlusOneQueryBuilder.StatementExpr"/>, else the operation alone (a Redis
    /// <c>GET</c> has no text or collection), else the span name, which the semantic conventions
    /// keep low-cardinality. Unlike the N+1 list, nothing is dropped for lacking query text.
    /// </summary>
    public const string StatementExpr =
        $"multiIf({NPlusOneQueryBuilder.StatementExpr} != '', {NPlusOneQueryBuilder.StatementExpr}, " +
        $"{ServiceCallBreakdownQueryBuilder.DbOperationExpr} != '', {ServiceCallBreakdownQueryBuilder.DbOperationExpr}, Name)";

    /// <summary>
    /// Columns: ServiceName, System, Statement, CallCount, ErrorCount, Quantiles (p50/p95/p99
    /// nanoseconds), TotalDurationMs, SlowestTraceId, SlowestSpanId. Up to
    /// <see cref="MaxRows"/> + 1 rows, so the caller can tell the list was cut.
    /// </summary>
    public static DbStatementSql Build(DbStatementsRequest request, int windowMinutes, DateTimeOffset end)
    {
        var parameters = new ClickHouseParameterCollection();
        var clauses = BaseClauses(parameters, windowMinutes, end);
        parameters.AddParameter("limit", (uint)(MaxRows + 1));

        if (!string.IsNullOrWhiteSpace(request.Service))
        {
            parameters.AddParameter("service", request.Service);
            clauses.Add("ServiceName = {service:String}");
        }

        if (!string.IsNullOrWhiteSpace(request.System))
        {
            parameters.AddParameter("system", request.System);
            clauses.Add($"{ServiceCallBreakdownQueryBuilder.DbSystemExpr} = {{system:String}}");
        }

        var having = "";
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            parameters.AddParameter("search", request.Search.Trim());
            having = "HAVING positionCaseInsensitiveUTF8(Statement, {search:String}) > 0\n";
        }

        var sql =
            "SELECT\n" +
            "    ServiceName,\n" +
            $"    {ServiceCallBreakdownQueryBuilder.DbSystemExpr} AS System,\n" +
            $"    {StatementExpr} AS Statement,\n" +
            "    sum(SampleWeight) AS CallCount,\n" +
            "    sumIf(SampleWeight, StatusCode = 'STATUS_CODE_ERROR') AS ErrorCount,\n" +
            "    CAST(quantilesTDigestWeighted(0.5, 0.95, 0.99)(DurationNano, SampleWeight), 'Array(Float64)') AS Quantiles,\n" +
            "    sum(toFloat64(DurationNano) * SampleWeight) / 1e6 AS TotalDurationMs,\n" +
            "    argMax(TraceId, DurationNano) AS SlowestTraceId,\n" +
            "    argMax(SpanId, DurationNano) AS SlowestSpanId\n" +
            "FROM spans\n" +
            "WHERE " + string.Join(" AND ", clauses) + "\n" +
            "GROUP BY ServiceName, System, Statement\n" +
            having +
            $"ORDER BY {OrderExpr(request.SortBy)} DESC, ServiceName, System, Statement\n" +
            "LIMIT {limit:UInt32}";

        return new DbStatementSql(sql, parameters);
    }

    /// <summary>One row of two sorted arrays, Services and Systems: the pickers' options, ignoring the request's own filters so choosing one doesn't hide the rest.</summary>
    public static DbStatementSql BuildFacets(int windowMinutes, DateTimeOffset end)
    {
        var parameters = new ClickHouseParameterCollection();
        var clauses = BaseClauses(parameters, windowMinutes, end);
        var sql =
            "SELECT\n" +
            "    arraySort(groupUniqArray(1000)(ServiceName)) AS Services,\n" +
            $"    arraySort(groupUniqArray(100)({ServiceCallBreakdownQueryBuilder.DbSystemExpr})) AS Systems\n" +
            "FROM spans\n" +
            "WHERE " + string.Join(" AND ", clauses);

        return new DbStatementSql(sql, parameters);
    }

    private static string OrderExpr(DbStatementSort sort) => sort switch
    {
        DbStatementSort.TotalDuration => "TotalDurationMs",
        DbStatementSort.CallCount => "CallCount",
        DbStatementSort.ErrorCount => "ErrorCount",
        _ => "Quantiles[2]",
    };

    private static List<string> BaseClauses(ClickHouseParameterCollection parameters, int windowMinutes, DateTimeOffset end)
    {
        parameters.AddParameter("from", end.AddMinutes(-windowMinutes).UtcDateTime);
        parameters.AddParameter("to", end.UtcDateTime);

        var clauses = new List<string>
        {
            "StartTime >= {from:DateTime64(9)}",
            "StartTime < {to:DateTime64(9)}",
            // Lets idx_span_attr_key skip granules with no database span; the next clause decides.
            "(mapContains(SpanAttributes, 'db.system.name') OR mapContains(SpanAttributes, 'db.system'))",
            $"{ServiceCallBreakdownQueryBuilder.DbSystemExpr} != ''",
        };
        ServiceScope.Append(clauses, parameters);
        return clauses;
    }
}
