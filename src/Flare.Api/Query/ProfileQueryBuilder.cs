using ClickHouse.Driver.ADO.Parameters;
using ClickHouse.Driver.Utility;
using Flare.Api.Model;

namespace Flare.Api.Query;

/// <summary>Fully-built <c>SELECT</c> for a profiles query, ready for <see cref="ProfileQueryService"/>.</summary>
public sealed record ProfileSql(string Sql, ClickHouseParameterCollection Parameters);

/// <summary>
/// Pure SQL builder over <c>profile_samples</c> (<c>db/clickhouse/0065_profile_samples.sql</c>).
/// A flame graph is one <c>GROUP BY Stack</c>; the tree itself is assembled by
/// <see cref="FlameGraphBuilder"/>. See docs-internal/adr/0141-continuous-profiling-ingest.md.
/// </summary>
public static class ProfileQueryBuilder
{
    public const int DefaultWindowMinutes = 60;
    public const int MinWindowMinutes = 1;
    public const int MaxWindowMinutes = 1440;

    /// <summary>
    /// Cap on distinct stacks merged into one flame graph. The heaviest are kept; the query asks
    /// for one more so the caller can tell the cap was hit.
    /// </summary>
    public const int MaxStacks = 5000;

    /// <summary>Row cap for the types listing.</summary>
    public const int MaxTypes = 500;

    /// <summary>Row cap for the profiled-spans lookup; spans with the most samples are kept.</summary>
    public const int MaxProfiledSpans = 10_000;

    /// <summary>
    /// Added to both ends of a trace's range when looking up its samples. A sample without its own
    /// timestamp is stored at its profile's start, before the span; and a large trace is loaded
    /// partially, so the range the client knows can fall short. The range only prunes partitions
    /// and granules - the trace id decides what matches.
    /// </summary>
    public static readonly TimeSpan SpansPadding = TimeSpan.FromHours(1);

    public static int ClampWindowMinutes(int? requested) =>
        requested is > 0 ? Math.Clamp(requested.Value, MinWindowMinutes, MaxWindowMinutes) : DefaultWindowMinutes;

    public static DateTimeOffset ResolveWindowEnd(long? endUnixMs, DateTimeOffset now) =>
        HostInventoryQueryBuilder.ResolveWindowEnd(endUnixMs, now);

    /// <summary>Columns: Service, SampleType, SampleUnit, SampleCount, LastSeenUnixMs.</summary>
    public static ProfileSql BuildTypes(int windowMinutes, DateTimeOffset end)
    {
        var parameters = new ClickHouseParameterCollection();
        var where = Where(parameters, windowMinutes, end, service: null, sampleType: null, traceId: null, spanId: null);
        parameters.AddParameter("limit", (uint)MaxTypes);

        var sql = "SELECT\n" +
            "    ServiceName AS Service,\n" +
            "    SampleType,\n" +
            "    SampleUnit,\n" +
            "    count() AS SampleCount,\n" +
            "    toUnixTimestamp64Milli(max(Timestamp)) AS LastSeenUnixMs\n" +
            "FROM clickhousedb.profile_samples\n" +
            $"WHERE {where}\n" +
            "GROUP BY Service, SampleType, SampleUnit\n" +
            "ORDER BY Service, SampleType, SampleUnit\n" +
            "LIMIT {limit:UInt32}";
        return new ProfileSql(sql, parameters);
    }

    /// <summary>Columns: Stack (root first), Total, SampleUnit - heaviest stack first.</summary>
    public static ProfileSql BuildFlameGraph(FlameGraphRequest request, int windowMinutes, DateTimeOffset end)
    {
        var parameters = new ClickHouseParameterCollection();
        var where = Where(parameters, windowMinutes, end, request.Service, request.SampleType, request.TraceId, request.SpanId);
        parameters.AddParameter("limit", (uint)(MaxStacks + 1));

        var sql = "SELECT\n" +
            "    Stack,\n" +
            "    sum(Value) AS Total,\n" +
            "    any(SampleUnit) AS SampleUnit\n" +
            "FROM clickhousedb.profile_samples\n" +
            $"WHERE {where}\n" +
            "GROUP BY StackHash, Stack\n" +
            "ORDER BY Total DESC\n" +
            "LIMIT {limit:UInt32}";
        return new ProfileSql(sql, parameters);
    }

    /// <summary>Whether the request names a trace and a usable time range.</summary>
    public static bool IsValid(ProfiledSpansRequest request) =>
        !string.IsNullOrWhiteSpace(request.TraceId)
        && request.FromUnixMs is > 0
        && request.ToUnixMs >= request.FromUnixMs
        && request.ToUnixMs <= MaxUnixMs;

    // DateTime64(9) ends in 2262; stay a year inside it so the padding can't overflow.
    private static readonly long MaxUnixMs = new DateTimeOffset(2261, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    /// <summary>
    /// Columns: SpanId, Service, SampleType, SampleUnit, SampleCount, FirstSeenUnixMs, LastSeenUnixMs.
    /// The request must pass <see cref="IsValid"/>.
    /// </summary>
    public static ProfileSql BuildProfiledSpans(ProfiledSpansRequest request)
    {
        var parameters = new ClickHouseParameterCollection();
        var from = DateTimeOffset.FromUnixTimeMilliseconds(request.FromUnixMs!.Value) - SpansPadding;
        var to = DateTimeOffset.FromUnixTimeMilliseconds(request.ToUnixMs!.Value) + SpansPadding;
        var where = Where(parameters, from, to, service: null, sampleType: null, request.TraceId, spanId: null);
        parameters.AddParameter("limit", (uint)MaxProfiledSpans);

        var sql = "SELECT\n" +
            "    SpanId,\n" +
            "    ServiceName AS Service,\n" +
            "    SampleType,\n" +
            "    SampleUnit,\n" +
            "    count() AS SampleCount,\n" +
            "    toUnixTimestamp64Milli(min(Timestamp)) AS FirstSeenUnixMs,\n" +
            "    toUnixTimestamp64Milli(max(Timestamp)) AS LastSeenUnixMs\n" +
            "FROM clickhousedb.profile_samples\n" +
            $"WHERE {where} AND SpanId != ''\n" +
            "GROUP BY SpanId, Service, SampleType, SampleUnit\n" +
            "ORDER BY SampleCount DESC, SpanId, Service, SampleType\n" +
            "LIMIT {limit:UInt32}";
        return new ProfileSql(sql, parameters);
    }

    private static string Where(
        ClickHouseParameterCollection parameters,
        int windowMinutes,
        DateTimeOffset end,
        string? service,
        string? sampleType,
        string? traceId,
        string? spanId) =>
        Where(parameters, end.AddMinutes(-windowMinutes), end, service, sampleType, traceId, spanId);

    private static string Where(
        ClickHouseParameterCollection parameters,
        DateTimeOffset from,
        DateTimeOffset to,
        string? service,
        string? sampleType,
        string? traceId,
        string? spanId)
    {
        parameters.AddParameter("from", from.UtcDateTime);
        parameters.AddParameter("to", to.UtcDateTime);

        var clauses = new List<string>
        {
            "Timestamp >= {from:DateTime64(9)}",
            "Timestamp < {to:DateTime64(9)}",
        };

        // Empty is a real value: profiles without a service.name are stored under ''.
        if (service is not null)
        {
            parameters.AddParameter("service", service);
            clauses.Add("ServiceName = {service:String}");
        }

        if (!string.IsNullOrWhiteSpace(sampleType))
        {
            parameters.AddParameter("sampleType", sampleType);
            clauses.Add("SampleType = {sampleType:String}");
        }

        if (!string.IsNullOrWhiteSpace(traceId))
        {
            parameters.AddParameter("traceId", traceId.ToLowerInvariant());
            clauses.Add("TraceId = {traceId:String}");
        }

        if (!string.IsNullOrWhiteSpace(spanId))
        {
            parameters.AddParameter("spanId", spanId.ToLowerInvariant());
            clauses.Add("SpanId = {spanId:String}");
        }

        ServiceScope.Append(clauses, parameters);
        return string.Join(" AND ", clauses);
    }
}
