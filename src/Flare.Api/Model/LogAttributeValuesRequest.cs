using MemoryPack;

namespace Flare.Api.Model;

/// <summary>
/// Request body for <c>POST /api/logs/attribute-values</c> - value autocomplete for
/// <see cref="AttributeFilter"/>'s value field (see
/// <c>Query.LogAttributeValuesQueryBuilder</c>). Unlike
/// <see cref="LogAttributeKeysRequest"/> (which enumerates numeric-looking keys for the
/// Value distribution chart), this enumerates the *values* actually observed for one
/// caller-supplied key, regardless of type - the Attribute filters builder's "suggest
/// values for this attribute key" affordance, same one <see cref="AttributeBag"/>
/// three-bag shape <see cref="AttributeFilter"/> already targets.
/// </summary>
[MemoryPackable]
[GenerateTypeScript]
public sealed partial record LogAttributeValuesRequest
{
    /// <summary>See <see cref="LogSearchRequest.Filter"/>'s doc comment - never null, for the same reason.</summary>
    public LogFilter Filter { get; init => field = value ?? new(); } = new();

    /// <summary>Which bag <see cref="Key"/> is looked up in - same three bags <see cref="AttributeFilter.Bag"/> targets.</summary>
    public AttributeBag Bag { get; init; } = AttributeBag.Log;

    /// <summary>The attribute key to enumerate observed values for. Ignored (may be empty) unless <see cref="Field"/> is <see cref="LogValuesField.Attribute"/>; for the <c>BodyJson*</c> fields it is a dot-separated JSON path.</summary>
    public string Key { get; init; } = "";

    /// <summary>
    /// Case-insensitive substring the caller has already typed, if any - narrows candidates
    /// server-side (<c>ILIKE '%text%'</c>, same operator <see cref="LogFilter.Search"/> uses)
    /// instead of shipping every distinct value for a high-cardinality key. Empty/null = no
    /// narrowing - every observed value is a candidate (still capped by <see cref="Limit"/>).
    /// </summary>
    public string? Prefix { get; init; }

    /// <summary>Max distinct values returned, most-observed first.</summary>
    public int Limit { get; init; } = 25;

    /// <summary>
    /// What to enumerate: an attribute (<see cref="Bag"/> + <see cref="Key"/>, the default)
    /// or one of the built-in columns - the Logs facet sidebar's Service/Severity sections.
    /// Appended last so older clients that never send it stay wire-compatible.
    /// </summary>
    public LogValuesField Field { get; init; } = LogValuesField.Attribute;

    /// <summary>
    /// Only for <see cref="LogValuesField.Attribute"/>: also count in-scope events that lack
    /// <see cref="Key"/>, under an empty <see cref="LogAttributeValueInfo.Value"/> (an event
    /// whose value is the empty string lands there too). Off by default, so autocomplete
    /// never suggests <c>""</c>. The dashboard's country map sets it to show how many logs
    /// have no country instead of silently dropping them (ADR-0294). Appended last for wire
    /// compatibility, like <see cref="Field"/>.
    /// </summary>
    public bool IncludeMissing { get; init; }
}

/// <summary>Source column for <see cref="LogAttributeValuesRequest.Field"/>.</summary>
public enum LogValuesField
{
    /// <summary><see cref="LogAttributeValuesRequest.Bag"/>[<see cref="LogAttributeValuesRequest.Key"/>].</summary>
    Attribute,

    /// <summary><c>ServiceName</c>.</summary>
    Service,

    /// <summary><c>SeverityNumber</c>, as its decimal string (<c>"0"</c>-<c>"24"</c>) - the caller buckets it.</summary>
    Severity,

    /// <summary>
    /// Child object keys under the <see cref="LogAttributeValuesRequest.Key"/> JSON path in
    /// <c>Body</c> (empty = top level), sampled from recent in-scope events - the Body JSON
    /// filters builder's path autocomplete. <see cref="LogAttributeValueInfo.Value"/> is the
    /// bare key, not the full path; <see cref="LogAttributeValuesRequest.Prefix"/> narrows it.
    /// </summary>
    BodyJsonPath,

    /// <summary>The scalar values at the <see cref="LogAttributeValuesRequest.Key"/> JSON path in <c>Body</c>, sampled from recent in-scope events.</summary>
    BodyJsonValue,
}

/// <summary>One distinct value observed for a <see cref="LogAttributeValuesRequest.Key"/>, with how many in-scope events carry it.</summary>
[MemoryPackable]
[GenerateTypeScript]
public sealed partial record LogAttributeValueInfo
{
    public required string Value { get; init; }

    public required long Count { get; init; }
}

/// <summary>Response body for <c>POST /api/logs/attribute-values</c>, ordered by <see cref="LogAttributeValueInfo.Count"/> descending.</summary>
[MemoryPackable]
[GenerateTypeScript]
public sealed partial record LogAttributeValuesResponse
{
    public required IReadOnlyList<LogAttributeValueInfo> Values { get; init; }
}
