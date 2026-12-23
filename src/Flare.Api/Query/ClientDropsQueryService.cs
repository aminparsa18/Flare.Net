using ClickHouse.Driver;
using Flare.Api.Model;
using Flare.ServiceDefaults.ClickHouseClients;
using Microsoft.Extensions.Options;

namespace Flare.Api.Query;

public interface IClientDropsQueryService
{
    Task<ClientDropsResponse> GetAsync(int minutes, CancellationToken cancellationToken);
}

/// <summary>Runs <see cref="ClientDropsQueryBuilder"/>'s query; the SQL and the folding are there.</summary>
public sealed class ClientDropsQueryService(
    [FromKeyedServices(FlareClickHouse.QueryConnectionName)] IClickHouseClient client,
    IOptions<QueryLimitsOptions> queryLimits,
    TimeProvider timeProvider) : IClientDropsQueryService
{
    public async Task<ClientDropsResponse> GetAsync(int minutes, CancellationToken cancellationToken)
    {
        var windowMinutes = ClientDropsQueryBuilder.ClampMinutes(minutes);
        var built = ClientDropsQueryBuilder.Build(windowMinutes, timeProvider.GetUtcNow());

        var rows = new List<ClientDropsQueryBuilder.Row>();
        await using (var reader = await client.ExecuteReaderAsync(built.Sql, built.Parameters, QuerySafety.Full(queryLimits.Value), cancellationToken))
        {
            while (reader.Read())
            {
                rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetDouble(3)));
            }
        }

        return new ClientDropsResponse(windowMinutes, ClientDropsQueryBuilder.Fold(rows));
    }
}
