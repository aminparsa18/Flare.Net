using System.Text.RegularExpressions;
using MemoryPack;

namespace Flare.Api.Model;

/// <summary>
/// The dashboard override of managed PII redaction (ADR-0199, ADR-0210). <see cref="Enabled"/> is
/// <see langword="null"/> when nothing is saved, meaning <c>Flare.Ingest</c> follows its own
/// <c>PipelineRules__Pii__Enabled</c> configuration - which this process cannot see, so there is no
/// "effective value" here.
/// </summary>
[MemoryPackable]
public sealed partial record PiiRedactionSetting
{
    public bool? Enabled { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";
}

[MemoryPackable]
public sealed partial record PiiRedactionSettingRequest
{
    public bool? Enabled { get; init; }

    /// <summary>An error message, or null when valid.</summary>
    public string? Validate() => Enabled is null ? "Enabled is required." : null;
}

/// <summary>
/// Instance-wide starting values for a user's dashboard preferences (ADR-0291), applied by the dashboard
/// only to users with no saved preferences. A <see langword="null"/> field means the dashboard's own default.
/// </summary>
[MemoryPackable]
public sealed partial record UiDefaultsSetting
{
    public string? Theme { get; init; }

    public string? NavLayout { get; init; }

    public string? Density { get; init; }

    public string? ContentWidth { get; init; }

    /// <summary>An IANA zone name, <c>UTC</c>, or <c>local</c> for each browser's own zone.</summary>
    public string? TimeZone { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";
}

/// <summary>The writable part of <see cref="UiDefaultsSetting"/>; also the shape stored in <c>runtime_settings.ValueJson</c>.</summary>
[MemoryPackable]
public sealed partial record UiDefaultsRequest
{
    private static readonly string[] Themes = ["light", "dark", "system"];
    private static readonly string[] NavLayouts = ["top", "sidebar"];
    private static readonly string[] Densities = ["comfortable", "compact"];
    private static readonly string[] ContentWidths = ["full", "centered"];

    public string? Theme { get; init; }

    public string? NavLayout { get; init; }

    public string? Density { get; init; }

    public string? ContentWidth { get; init; }

    public string? TimeZone { get; init; }

    /// <summary>
    /// An error message, or null when valid. The time zone is only checked for shape: whether a name exists
    /// depends on the browser's tz data, not this host's, and the dashboard ignores one its browser doesn't know.
    /// </summary>
    public string? Validate()
    {
        if (Theme is null && NavLayout is null && Density is null && ContentWidth is null && TimeZone is null)
        {
            return "Set at least one default, or DELETE to clear them all.";
        }

        return Check("theme", Theme, Themes)
            ?? Check("navLayout", NavLayout, NavLayouts)
            ?? Check("density", Density, Densities)
            ?? Check("contentWidth", ContentWidth, ContentWidths)
            ?? (TimeZone is null || (TimeZone.Length <= 64 && ZoneName().IsMatch(TimeZone)) ? null : "timeZone must be an IANA zone name, UTC or local.");
    }

    private static string? Check(string field, string? value, string[] allowed) =>
        value is null || allowed.Contains(value) ? null : $"{field} must be one of: {string.Join(", ", allowed)}.";

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_+\-]*(/[A-Za-z0-9_+\-]+)*\z")]
    private static partial Regex ZoneName();
}
