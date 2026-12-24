using System.Text.Json;
using Flare.Api.Auditing;
using Flare.Api.Json;
using Flare.Api.Model;
using Flare.Api.Query;

namespace Flare.Api.Endpoints;

/// <summary>
/// Dashboard-controlled runtime settings (docs-internal/adr/0210-runtime-settings-pii-toggle.md): <c>/api/settings/pii-redaction</c>
/// and <c>/api/settings/ui-defaults</c>. Reading the PII override is open to members, who manage the pipeline rules this sits beside; changing it alters what every
/// future event stores, so <c>Program.cs</c> maps <see cref="MapRuntimeSettingsWriteEndpoints"/> onto the Admin-only group.
/// </summary>
public static class RuntimeSettingsEndpoints
{
    public static IEndpointRouteBuilder MapRuntimeSettingsReadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings/pii-redaction", HandleGetAsync);
        return endpoints;
    }

    public static IEndpointRouteBuilder MapRuntimeSettingsWriteEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/api/settings/pii-redaction", HandleSetAsync);
        endpoints.MapDelete("/api/settings/pii-redaction", HandleClearAsync);
        endpoints.MapPut("/api/settings/ui-defaults", HandleSetUiDefaultsAsync);
        endpoints.MapDelete("/api/settings/ui-defaults", HandleClearUiDefaultsAsync);
        return endpoints;
    }

    /// <summary>
    /// <c>GET /api/settings/ui-defaults</c> (docs-internal/adr/0291-instance-ui-defaults.md): every signed-in user's
    /// dashboard needs it, Viewers included, so it is mapped apart from the member-only reads.
    /// </summary>
    public static IEndpointRouteBuilder MapUiDefaultsReadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings/ui-defaults", HandleGetUiDefaultsAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleGetAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken) =>
        ApiSerialization.Write(http, await settings.GetPiiRedactionAsync(cancellationToken), RuntimeSettingsJsonContext.Default.PiiRedactionSetting);

    private static async Task<IResult> HandleSetAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken)
    {
        PiiRedactionSettingRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, RuntimeSettingsJsonContext.Default.PiiRedactionSettingRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return Results.Problem("Request body is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.Validate() is { } validationError)
        {
            return Results.Problem(validationError, statusCode: StatusCodes.Status400BadRequest);
        }

        var before = await settings.GetPiiRedactionAsync(cancellationToken);
        var saved = await settings.SetPiiRedactionAsync(request.Enabled!.Value, http.User.Identity?.Name ?? "", cancellationToken);
        AuditContext.SetChange(http, RuntimeSettingsJsonContext.Default.PiiRedactionSetting, before, saved);
        return ApiSerialization.Write(http, saved, RuntimeSettingsJsonContext.Default.PiiRedactionSetting);
    }

    private static async Task<IResult> HandleClearAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken)
    {
        var before = await settings.GetPiiRedactionAsync(cancellationToken);
        if (!await settings.ClearPiiRedactionAsync(http.User.Identity?.Name ?? "", cancellationToken))
        {
            return Results.NotFound();
        }

        AuditContext.SetChange(http, RuntimeSettingsJsonContext.Default.PiiRedactionSetting, before, new PiiRedactionSetting());
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetUiDefaultsAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken) =>
        ApiSerialization.Write(http, await settings.GetUiDefaultsAsync(cancellationToken), RuntimeSettingsJsonContext.Default.UiDefaultsSetting);

    private static async Task<IResult> HandleSetUiDefaultsAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken)
    {
        UiDefaultsRequest? request;
        try
        {
            request = await ApiSerialization.ReadAsync(http, RuntimeSettingsJsonContext.Default.UiDefaultsRequest, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return Results.Problem("Request body is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.Validate() is { } validationError)
        {
            return Results.Problem(validationError, statusCode: StatusCodes.Status400BadRequest);
        }

        var before = await settings.GetUiDefaultsAsync(cancellationToken);
        var saved = await settings.SetUiDefaultsAsync(request, http.User.Identity?.Name ?? "", cancellationToken);
        AuditContext.SetChange(http, RuntimeSettingsJsonContext.Default.UiDefaultsSetting, before, saved);
        return ApiSerialization.Write(http, saved, RuntimeSettingsJsonContext.Default.UiDefaultsSetting);
    }

    private static async Task<IResult> HandleClearUiDefaultsAsync(HttpContext http, IRuntimeSettingsQueryService settings, CancellationToken cancellationToken)
    {
        var before = await settings.GetUiDefaultsAsync(cancellationToken);
        if (!await settings.ClearUiDefaultsAsync(http.User.Identity?.Name ?? "", cancellationToken))
        {
            return Results.NotFound();
        }

        AuditContext.SetChange(http, RuntimeSettingsJsonContext.Default.UiDefaultsSetting, before, new UiDefaultsSetting());
        return Results.NoContent();
    }
}
