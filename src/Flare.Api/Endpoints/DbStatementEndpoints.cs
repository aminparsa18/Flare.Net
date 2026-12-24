using System.Text.Json;
using Flare.Api.Json;
using Flare.Api.Model;
using Flare.Api.Query;

namespace Flare.Api.Endpoints;

/// <summary>
/// Database statements: <c>POST /api/traces/db-statements</c> ranks normalized statements by
/// p95, total time, calls or errors. POST for the body, same convention as
/// <see cref="NPlusOneEndpoints"/>.
/// </summary>
public static class DbStatementEndpoints
{
    public static IEndpointRouteBuilder MapDbStatementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/traces/db-statements", HandleAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http,
        IDbStatementQueryService queryService,
        CancellationToken cancellationToken)
    {
        DbStatementsRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, DbStatementJsonContext.Default.DbStatementsRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        var response = await queryService.GetStatementsAsync(request ?? new DbStatementsRequest(), cancellationToken);
        return ApiSerialization.Write(http, response, DbStatementJsonContext.Default.DbStatementsResponse);
    }
}
