using System.Text.Json;
using Flare.Api.Json;
using Flare.Api.Model;
using Flare.Api.Query;

namespace Flare.Api.Endpoints;

/// <summary>
/// Continuous-profiling Query API: <c>POST /api/profiles/types</c> (which service/sample-type
/// series exist), <c>POST /api/profiles/flamegraph</c> (the merged call tree, optionally for
/// one span) and <c>POST /api/profiles/spans</c> (which spans of a trace have samples). Same POST+body convention as <see cref="ExternalApiEndpoints"/>. See
/// docs-internal/adr/0141-continuous-profiling-ingest.md.
/// </summary>
public static class ProfileEndpoints
{
    public static IEndpointRouteBuilder MapProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/profiles/types", HandleGetTypesAsync);
        endpoints.MapPost("/api/profiles/flamegraph", HandleGetFlameGraphAsync);
        endpoints.MapPost("/api/profiles/spans", HandleGetProfiledSpansAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleGetTypesAsync(
        HttpContext http,
        IProfileQueryService queryService,
        CancellationToken cancellationToken)
    {
        ProfileTypesRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, ProfileJsonContext.Default.ProfileTypesRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        var response = await queryService.GetTypesAsync(request ?? new ProfileTypesRequest(), cancellationToken);
        return ApiSerialization.Write(http, response, ProfileJsonContext.Default.ProfileTypesResponse);
    }

    private static async Task<IResult> HandleGetFlameGraphAsync(
        HttpContext http,
        IProfileQueryService queryService,
        CancellationToken cancellationToken)
    {
        FlameGraphRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, ProfileJsonContext.Default.FlameGraphRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null || request.Service is null || string.IsNullOrWhiteSpace(request.SampleType))
        {
            return Results.Problem("A request body with a service (empty for series without a service.name) and a sampleType is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var response = await queryService.GetFlameGraphAsync(request, cancellationToken);
        return ApiSerialization.Write(http, response, ProfileJsonContext.Default.FlameGraphResponse);
    }

    private static async Task<IResult> HandleGetProfiledSpansAsync(
        HttpContext http,
        IProfileQueryService queryService,
        CancellationToken cancellationToken)
    {
        ProfiledSpansRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, ProfileJsonContext.Default.ProfiledSpansRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null || !ProfileQueryBuilder.IsValid(request))
        {
            return Results.Problem("A request body with a traceId and a fromUnixMs/toUnixMs range is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var response = await queryService.GetProfiledSpansAsync(request, cancellationToken);
        return ApiSerialization.Write(http, response, ProfileJsonContext.Default.ProfiledSpansResponse);
    }
}
