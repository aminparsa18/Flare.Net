using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MaxMind.Db;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flare.ServiceDefaults.GeoIp;

/// <summary>Looks an IP address up in the configured <c>.mmdb</c> files.</summary>
public interface IGeoIpLookup
{
    /// <summary>The files loaded right now; empty when none is configured or none could be read.</summary>
    IReadOnlyList<GeoIpDatabaseInfo> Databases { get; }

    /// <summary>The attributes known for the address in <paramref name="value"/>, or <see langword="null"/> when it isn't an address or isn't in any file (private ranges never are).</summary>
    IReadOnlyDictionary<string, string>? Lookup(string? value);
}

/// <summary>One loaded file: its own type name (e.g. <c>GeoLite2-City</c>) and when its publisher built it.</summary>
public sealed record GeoIpDatabaseInfo(string Type, DateTimeOffset BuiltAt);

/// <summary>
/// <see cref="IGeoIpLookup"/> over the files in <see cref="GeoIpOptions"/>. Loads them before the host starts taking work,
/// then polls for a replaced file.
/// </summary>
/// <remarks>
/// A missing or unreadable file is logged and never stops the host: losing enrichment is better than losing telemetry.
/// The last good copy stays in use until a newer one loads. Files are read into memory rather than memory-mapped, so
/// overwriting one in place can't affect a running lookup.
/// </remarks>
public sealed class GeoIpLookup(IOptions<GeoIpOptions> options, ILogger<GeoIpLookup> logger) : BackgroundService, IGeoIpLookup
{
    /// <summary>Client addresses repeat heavily within a flush batch, and decoding a city record allocates its names in every language.</summary>
    private const int MaxCachedAddresses = 10_000;

    private readonly Source[] _sources =
    [
        .. new[] { options.Value.LocationDatabase, options.Value.AsnDatabase }
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal)
            .Select(path => new Source(path!)),
    ];

    private volatile State _state = State.Empty;

    public IReadOnlyList<GeoIpDatabaseInfo> Databases => _state.Databases;

    public IReadOnlyDictionary<string, string>? Lookup(string? value)
    {
        var state = _state;
        if (state.Readers.Count == 0 || GeoIpRecordMapper.ParseAddress(value) is not { } address)
        {
            return null;
        }

        if (state.Cache.TryGetValue(address, out var cached))
        {
            return cached;
        }

        var result = Find(state, address);
        if (state.Cache.Count >= MaxCachedAddresses)
        {
            state.Cache.Clear();
        }

        state.Cache[address] = result;
        return result;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        Reload();
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_sources.Length == 0)
        {
            return;
        }

        var interval = options.Value.ReloadInterval > TimeSpan.Zero ? options.Value.ReloadInterval : TimeSpan.FromMinutes(1);
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Reload();
        }
    }

    /// <summary>Loads every file that changed since the last call.</summary>
    internal void Reload()
    {
        var changed = false;
        foreach (var source in _sources)
        {
            changed |= TryReload(source);
        }

        if (changed)
        {
            // A new State also drops the cache. The old readers hold only managed memory, so a lookup still using them is safe.
            _state = new State([.. _sources.Select(s => s.Reader).OfType<Reader>()]);
        }
    }

    private bool TryReload(Source source)
    {
        try
        {
            var stamp = Stamp(source.Path);
            if (stamp == source.Stamp)
            {
                return false;
            }

            // Recorded before loading: a file that fails is reported once, not on every poll, and retried once it changes again.
            source.Stamp = stamp;
            if (stamp is null)
            {
                logger.LogWarning("GeoIP database {Path} was not found. {Consequence}", source.Path, Consequence(source));
                return false;
            }

            var reader = new Reader(source.Path, FileAccessMode.Memory);
            source.Reader = reader;
            logger.LogInformation("Loaded GeoIP database {Path}: {Type}, built {BuiltAt:yyyy-MM-dd}", source.Path, reader.Metadata.DatabaseType, reader.Metadata.BuildDate);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDatabaseException)
        {
            logger.LogError(ex, "GeoIP database {Path} could not be read. {Consequence}", source.Path, Consequence(source));
            return false;
        }
    }

    private static string Consequence(Source source) =>
        source.Reader is null ? "Its attributes are not added until the file is readable." : "The previously loaded copy stays in use.";

    /// <summary>Follows a symlink to its target, because a link's own timestamp doesn't change when the file behind it does.</summary>
    private static FileStamp? Stamp(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null)
        {
            file = file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;
        }

        return file.Exists ? new FileStamp(file.FullName, file.LastWriteTimeUtc, file.Length) : null;
    }

    private Dictionary<string, string>? Find(State state, IPAddress address)
    {
        Dictionary<string, string>? attributes = null;
        foreach (var reader in state.Readers)
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && reader.Metadata.IPVersion == 4)
            {
                continue;
            }

            try
            {
                if (reader.Find<Dictionary<string, object>>(address) is { } record)
                {
                    GeoIpRecordMapper.Map(record, attributes ??= []);
                }
            }
            catch (Exception ex) when (ex is InvalidDatabaseException or DeserializationException)
            {
                logger.LogDebug(ex, "GeoIP lookup failed in {Type}", reader.Metadata.DatabaseType);
            }
        }

        return attributes is { Count: > 0 } ? attributes : null;
    }

    private sealed record FileStamp(string FullName, DateTime LastWriteTimeUtc, long Length);

    private sealed class Source(string path)
    {
        // Differs from every real stamp and from null, so the first poll always reports the outcome.
        private static readonly FileStamp NeverChecked = new("", default, -1);

        public string Path { get; } = path;

        public FileStamp? Stamp { get; set; } = NeverChecked;

        public Reader? Reader { get; set; }
    }

    private sealed class State(IReadOnlyList<Reader> readers)
    {
        public static readonly State Empty = new([]);

        public IReadOnlyList<Reader> Readers { get; } = readers;

        public IReadOnlyList<GeoIpDatabaseInfo> Databases { get; } =
            [.. readers.Select(r => new GeoIpDatabaseInfo(r.Metadata.DatabaseType, new DateTimeOffset(DateTime.SpecifyKind(r.Metadata.BuildDate, DateTimeKind.Utc))))];

        public ConcurrentDictionary<IPAddress, IReadOnlyDictionary<string, string>?> Cache { get; } = new();
    }
}

public static class GeoIpExtensions
{
    /// <summary>Registers <see cref="IGeoIpLookup"/>. Costs nothing when no file is configured.</summary>
    public static IHostApplicationBuilder AddGeoIpLookup(this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<GeoIpOptions>(builder.Configuration.GetSection(GeoIpOptions.SectionName));
        builder.Services.AddSingleton<GeoIpLookup>();
        builder.Services.AddSingleton<IGeoIpLookup>(sp => sp.GetRequiredService<GeoIpLookup>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<GeoIpLookup>());
        return builder;
    }
}
