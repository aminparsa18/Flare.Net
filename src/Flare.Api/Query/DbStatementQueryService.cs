using ClickHouse.Driver;
using Flare.Api.Model;
using Flare.ServiceDefaults.ClickHouseClients;
using Microsoft.Extensions.Options;

namespace Flare.Api.Query;

public interface IDbStatementQueryService
{
    Task<DbStatementsResponse> GetStatementsAsync(DbStatementsRequest request, CancellationToken cancellationToken);
}

/// <summary>The one component holding an <see cref="IClickHouseClient"/> for the database statements view - see <see cref="DbStatementQueryBuilder"/> for the SQL.</summary>
public sealed class DbStatementQueryService([FromKeyedServices(FlareClickHouse.QueryConnectionName)] IClickHouseClient client, IOptions<QueryLimitsOptions> queryLimits, TimeProvider timeProvider) : IDbStatementQueryService
{
    public async Task<DbStatementsResponse> GetStatementsAsync(DbStatementsRequest request, CancellationToken cancellationToken)
    {
        var windowMinutes = NPlusOneQueryBuilder.ClampWindowMinutes(request.WindowMinutes);
        var end = HostInventoryQueryBuilder.ResolveWindowEnd(request.EndUnixMs, timeProvider.GetUtcNow());
        var seconds = windowMinutes * 60.0;

        var statements = new List<DbStatementStats>();
        var truncated = false;
        var built = DbStatementQueryBuilder.Build(request, windowMinutes, end);
        await using (var reader = await client.ExecuteReaderAsync(built.Sql, built.Parameters, QuerySafety.Full(queryLimits.Value), cancellationToken))
        {
            while (reader.Read())
            {
                if (statements.Count == DbStatementQueryBuilder.MaxRows)
                {
                    truncated = true;
                    break;
                }

                var callCount = reader.GetFieldValue<ulong>(3);
                var quantiles = reader.GetFieldValue<double[]>(5);
                statements.Add(new DbStatementStats
                {
                    ServiceName = reader.GetString(0),
                    System = reader.GetString(1),
                    Statement = reader.GetString(2),
                    CallCount = callCount,
                    ErrorCount = reader.GetFieldValue<ulong>(4),
                    PerSecond = callCount / seconds,
                    P50Ms = quantiles[0] / 1e6,
                    P95Ms = quantiles[1] / 1e6,
                    P99Ms = quantiles[2] / 1e6,
                    TotalDurationMs = reader.GetDouble(6),
                    SlowestTraceId = reader.GetString(7),
                    SlowestSpanId = reader.GetString(8),
                });
            }
        }

        string[] services = [];
        string[] systems = [];
        var facets = DbStatementQueryBuilder.BuildFacets(windowMinutes, end);
        await using (var reader = await client.ExecuteReaderAsync(facets.Sql, facets.Parameters, QuerySafety.Full(queryLimits.Value), cancellationToken))
        {
            if (reader.Read())
            {
                services = reader.GetFieldValue<string[]>(0);
                systems = reader.GetFieldValue<string[]>(1);
            }
        }

        return new DbStatementsResponse
        {
            WindowMinutes = windowMinutes,
            Statements = statements,
            Truncated = truncated,
            Services = services,
            Systems = systems,
        };
    }
}
