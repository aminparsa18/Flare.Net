using System.Text.Json;
using ClickHouse.Driver;
using ClickHouse.Driver.ADO.Parameters;
using ClickHouse.Driver.ADO.Readers;
using ClickHouse.Driver.Utility;
using Flare.Api.Json;
using Flare.Api.Model;
using Microsoft.Extensions.Options;

namespace Flare.Api.Query;

/// <summary>Reads and writes the <c>runtime_settings</c> table (ADR-0210).</summary>
public interface IRuntimeSettingsQueryService
{
    Task<PiiRedactionSetting> GetPiiRedactionAsync(CancellationToken cancellationToken);

    Task<PiiRedactionSetting> SetPiiRedactionAsync(bool enabled, string updatedBy, CancellationToken cancellationToken);

    /// <summary>Tombstones the override so Ingest follows its configuration again. False when none was saved.</summary>
    Task<bool> ClearPiiRedactionAsync(string updatedBy, CancellationToken cancellationToken);

    /// <summary>Dashboard preference defaults for users who saved none (ADR-0291); all-null when unset.</summary>
    Task<UiDefaultsSetting> GetUiDefaultsAsync(CancellationToken cancellationToken);

    Task<UiDefaultsSetting> SetUiDefaultsAsync(UiDefaultsRequest defaults, string updatedBy, CancellationToken cancellationToken);

    /// <summary>Tombstones the defaults. False when none were saved.</summary>
    Task<bool> ClearUiDefaultsAsync(string updatedBy, CancellationToken cancellationToken);
}

/// <summary>
/// One fixed <c>Id</c> per key, so saving again is a new version of the same row (same singleton shape as
/// <see cref="TelemetryExportQueryService.ArchiveId"/>). <c>Flare.Ingest</c> polls the same row through its own
/// mirrored query (<c>ClickHousePipelineRuleStore</c>); it never reads <see cref="UiDefaultsKey"/>, which is dashboard-only.
/// </summary>
public sealed class RuntimeSettingsQueryService(IClickHouseClient client, IOptions<QueryLimitsOptions> queryLimits, TimeProvider timeProvider) : IRuntimeSettingsQueryService
{
    private const string Columns = "ValueJson, UpdatedBy, UpdatedAt";
    public const string PiiEnabledKey = "pii.enabled";

    public static readonly Guid PiiEnabledId = new("d6f0c5a1-0000-4000-8000-00000000f11e");

    public const string UiDefaultsKey = "ui.defaults";

    public static readonly Guid UiDefaultsId = new("d6f0c5a1-0000-4000-8000-00000000f11f");

    public async Task<PiiRedactionSetting> GetPiiRedactionAsync(CancellationToken cancellationToken)
    {
        await using var reader = await SelectAsync(PiiEnabledId, cancellationToken);
        return reader.Read() ? Read(reader) : new PiiRedactionSetting();
    }

    public async Task<PiiRedactionSetting> SetPiiRedactionAsync(bool enabled, string updatedBy, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await InsertAsync(PiiEnabledId, PiiEnabledKey, JsonSerializer.Serialize(enabled), isDeleted: false, updatedBy, now, cancellationToken);
        return new PiiRedactionSetting { Enabled = enabled, UpdatedAt = now, UpdatedBy = updatedBy };
    }

    public async Task<bool> ClearPiiRedactionAsync(string updatedBy, CancellationToken cancellationToken)
    {
        if ((await GetPiiRedactionAsync(cancellationToken)).Enabled is null)
        {
            return false;
        }

        await InsertAsync(PiiEnabledId, PiiEnabledKey, "null", isDeleted: true, updatedBy, timeProvider.GetUtcNow(), cancellationToken);
        return true;
    }

    public async Task<UiDefaultsSetting> GetUiDefaultsAsync(CancellationToken cancellationToken)
    {
        await using var reader = await SelectAsync(UiDefaultsId, cancellationToken);
        return reader.Read()
            ? ToSetting(ParseUiDefaults(reader.GetString(0)), reader.GetString(1), ReadUpdatedAt(reader))
            : new UiDefaultsSetting();
    }

    public async Task<UiDefaultsSetting> SetUiDefaultsAsync(UiDefaultsRequest defaults, string updatedBy, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var json = JsonSerializer.Serialize(defaults, RuntimeSettingsJsonContext.Default.UiDefaultsRequest);
        await InsertAsync(UiDefaultsId, UiDefaultsKey, json, isDeleted: false, updatedBy, now, cancellationToken);
        return ToSetting(defaults, updatedBy, now);
    }

    public async Task<bool> ClearUiDefaultsAsync(string updatedBy, CancellationToken cancellationToken)
    {
        if ((await GetUiDefaultsAsync(cancellationToken)).UpdatedAt is null)
        {
            return false;
        }

        await InsertAsync(UiDefaultsId, UiDefaultsKey, "null", isDeleted: true, updatedBy, timeProvider.GetUtcNow(), cancellationToken);
        return true;
    }

    /// <summary>A stored value that cannot be read, or no longer validates, reads as "no defaults".</summary>
    internal static UiDefaultsRequest ParseUiDefaults(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, RuntimeSettingsJsonContext.Default.UiDefaultsRequest) is { } parsed && parsed.Validate() is null
                ? parsed
                : new UiDefaultsRequest();
        }
        catch (JsonException)
        {
            return new UiDefaultsRequest();
        }
    }

    private static UiDefaultsSetting ToSetting(UiDefaultsRequest defaults, string updatedBy, DateTimeOffset updatedAt) => new()
    {
        Theme = defaults.Theme,
        NavLayout = defaults.NavLayout,
        Density = defaults.Density,
        ContentWidth = defaults.ContentWidth,
        TimeZone = defaults.TimeZone,
        UpdatedBy = updatedBy,
        UpdatedAt = updatedAt,
    };

    private async Task<ClickHouseDataReader> SelectAsync(Guid id, CancellationToken cancellationToken)
    {
        var parameters = new ClickHouseParameterCollection();
        parameters.AddParameter("id", id);
        var sql = LatestVersionSql.Select("runtime_settings", Columns, idWhere: "Id = {id:UUID}");
        return await client.ExecuteReaderAsync(sql, parameters, QuerySafety.Full(queryLimits.Value), cancellationToken);
    }

    private static DateTimeOffset ReadUpdatedAt(ClickHouseDataReader reader) =>
        new(DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc));

    /// <summary>A stored value that is not a JSON boolean reads as "no override", matching Ingest.</summary>
    internal static bool? ParseBool(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<bool?>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PiiRedactionSetting Read(ClickHouseDataReader reader) => new()
    {
        Enabled = ParseBool(reader.GetString(0)),
        UpdatedBy = reader.GetString(1),
        UpdatedAt = ReadUpdatedAt(reader),
    };

    private async Task InsertAsync(Guid id, string key, string valueJson, bool isDeleted, string updatedBy, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var parameters = new ClickHouseParameterCollection();
        parameters.AddParameter("id", id);
        parameters.AddParameter("key", key);
        parameters.AddParameter("valueJson", valueJson);
        parameters.AddParameter("isDeleted", isDeleted ? (byte)1 : (byte)0);
        parameters.AddParameter("updatedBy", updatedBy);
        parameters.AddParameter("updatedAt", updatedAt.UtcDateTime);

        const string sql = """
            INSERT INTO runtime_settings (Id, Key, ValueJson, IsDeleted, UpdatedBy, UpdatedAt)
            VALUES ({id:UUID}, {key:String}, {valueJson:String}, {isDeleted:UInt8}, {updatedBy:String}, {updatedAt:DateTime64(3)})
            """;

        await client.ExecuteNonQueryAsync(sql, parameters, QuerySafety.Full(queryLimits.Value), cancellationToken);
    }
}
