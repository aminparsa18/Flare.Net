using MemoryPack;

namespace Flare.Api.Model;

/// <summary>What <c>POST /api/traces/db-statements</c> ranks by, always highest first.</summary>
public enum DbStatementSort
{
    P95 = 0,

    /// <summary>Summed duration - what the database spends most time on.</summary>
    TotalDuration = 1,
    CallCount = 2,
    ErrorCount = 3,
}

/// <summary>
/// Request body for <c>POST /api/traces/db-statements</c> - normalized database statements over
/// a window, ranked. See <see cref="Query.DbStatementQueryBuilder"/>.
/// </summary>
[MemoryPackable]
public sealed partial record DbStatementsRequest
{
    /// <summary>Lookback window; null/non-positive = <see cref="Query.NPlusOneQueryBuilder.DefaultWindowMinutes"/>, clamped server-side.</summary>
    public int? WindowMinutes { get; init; }

    /// <summary>Where the window ends, as Unix epoch milliseconds; null = now.</summary>
    public long? EndUnixMs { get; init; }

    /// <summary>Exact <c>ServiceName</c> of the calling span. Null/empty = all services.</summary>
    public string? Service { get; init; }

    /// <summary>Exact database system (e.g. <c>postgresql</c>). Null/empty = all systems.</summary>
    public string? System { get; init; }

    /// <summary>Case-insensitive substring of the normalized statement. Null/empty = no narrowing.</summary>
    public string? Search { get; init; }

    public DbStatementSort SortBy { get; init; }
}

/// <summary>One normalized statement, as run by one service against one database system.</summary>
[MemoryPackable]
public sealed partial record DbStatementStats
{
    public required string ServiceName { get; init; }

    public required string System { get; init; }

    /// <summary>The normalized statement, else the operation (and collection), else the span name - see <see cref="Query.DbStatementQueryBuilder.StatementExpr"/>.</summary>
    public required string Statement { get; init; }

    /// <summary>Weighted by <c>SampleWeight</c>, like every count here (ADR-0122).</summary>
    public required ulong CallCount { get; init; }

    public required ulong ErrorCount { get; init; }

    /// <summary>Calls per second, averaged over the window.</summary>
    public required double PerSecond { get; init; }

    public required double P50Ms { get; init; }

    public required double P95Ms { get; init; }

    public required double P99Ms { get; init; }

    public required double TotalDurationMs { get; init; }

    /// <summary>The trace and span of the slowest stored call, for the drill-down link.</summary>
    public required string SlowestTraceId { get; init; }

    public required string SlowestSpanId { get; init; }
}

/// <summary>Response body for <c>POST /api/traces/db-statements</c>.</summary>
[MemoryPackable]
public sealed partial record DbStatementsResponse
{
    public required int WindowMinutes { get; init; }

    /// <summary>Ranked by the requested <see cref="DbStatementSort"/>, at most <see cref="Query.DbStatementQueryBuilder.MaxRows"/>.</summary>
    public required IReadOnlyList<DbStatementStats> Statements { get; init; }

    /// <summary>More statements matched than were returned.</summary>
    public required bool Truncated { get; init; }

    /// <summary>Every service with a database span in the window, whatever the other filters - the service picker.</summary>
    public required IReadOnlyList<string> Services { get; init; }

    /// <summary>Every database system seen in the window, whatever the other filters.</summary>
    public required IReadOnlyList<string> Systems { get; init; }
}
