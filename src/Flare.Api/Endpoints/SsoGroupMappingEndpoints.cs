using System.Text.Json;
using Flare.Api.Auditing;
using Flare.Api.Json;
using Flare.Api.Model;
using Flare.Identity.Projects;
using Flare.Identity.SsoGroups;

namespace Flare.Api.Endpoints;

/// <summary>
/// SSO group mapping rules under <c>/api/settings/sso-group-mappings</c> (ADR-0292), mapped on the Admin group.
/// A rule is immutable: changing one is a delete and a create, so each step is its own audit event.
/// </summary>
public static class SsoGroupMappingEndpoints
{
    public static IEndpointRouteBuilder MapSsoGroupMappingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings/sso-group-mappings", HandleListAsync);
        endpoints.MapPost("/api/settings/sso-group-mappings", HandleCreateAsync);
        endpoints.MapDelete("/api/settings/sso-group-mappings/{id:guid}", HandleDeleteAsync);
        return endpoints;
    }

    internal static async Task<IResult> HandleListAsync(HttpContext http, ISsoGroupMappingStore store, CancellationToken cancellationToken)
    {
        var mappings = await store.ListAsync(cancellationToken: cancellationToken);
        return ApiSerialization.Write(
            http,
            new SsoGroupMappingListResponse { Mappings = [.. mappings.Select(m => m.ToDto())] },
            SsoGroupMappingsJsonContext.Default.SsoGroupMappingListResponse);
    }

    internal static async Task<IResult> HandleCreateAsync(HttpContext http, ISsoGroupMappingStore store, IProjectStore projects, CancellationToken cancellationToken)
    {
        SsoGroupMappingDto? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, SsoGroupMappingsJsonContext.Default.SsoGroupMappingDto, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return Results.Problem("Request body is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.Validate() is { } error)
        {
            return Results.Problem(error, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.ProjectId is { } projectId && await projects.GetAsync(projectId, cancellationToken) is null)
        {
            return Results.Problem("That project doesn't exist.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var created = (await store.CreateAsync(request.Provider, request.GroupName.Trim(), request.ProjectId, request.Role, cancellationToken)).ToDto();
            AuditContext.SetResourceId(http, created.Id);
            AuditContext.SetChange(http, SsoGroupMappingsJsonContext.Default.SsoGroupMappingDto, null, created);
            return ApiSerialization.Write(http, created, SsoGroupMappingsJsonContext.Default.SsoGroupMappingDto, statusCode: StatusCodes.Status201Created);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    internal static async Task<IResult> HandleDeleteAsync(Guid id, HttpContext http, ISsoGroupMappingStore store, CancellationToken cancellationToken)
    {
        if (await store.DeleteAsync(id, cancellationToken) is not { } deleted)
        {
            return Results.NotFound();
        }

        AuditContext.SetChange(http, SsoGroupMappingsJsonContext.Default.SsoGroupMappingDto, deleted.ToDto(), null);
        return Results.NoContent();
    }
}
