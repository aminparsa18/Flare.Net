using Flare.ServiceDefaults.GeoIp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Flare.Ingest.Tests.GeoIp;

/// <summary>Reads MaxMind's own test files (TestData/README.md).</summary>
public sealed class GeoIpLookupTests : IDisposable
{
    private static readonly string City = TestFile("GeoLite2-City-Test.mmdb");
    private static readonly string Asn = TestFile("GeoLite2-ASN-Test.mmdb");

    private readonly string _directory = Directory.CreateTempSubdirectory("flare-geoip").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Lookup_City_WritesSemanticConventionNames()
    {
        using var lookup = Load(City);

        var result = lookup.Lookup("81.2.69.142");

        Assert.Equal(new Dictionary<string, string>
        {
            ["geo.continent.code"] = "EU",
            ["geo.country.iso_code"] = "GB",
            ["geo.region.iso_code"] = "GB-ENG",
            ["geo.locality.name"] = "London",
        }, result);
        Assert.Same(result, lookup.Lookup("81.2.69.142:443")); // Same address, served from the cache.
    }

    [Fact]
    public void Lookup_BothFiles_FillsAsnAttributesToo()
    {
        using var lookup = Load(City, Asn);

        var result = lookup.Lookup("1.128.0.0");

        Assert.NotNull(result);
        Assert.Equal("1221", result["as.number"]);
        Assert.Equal("Telstra Pty Ltd", result["as.organization.name"]);
        Assert.Equal(2, lookup.Databases.Count);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("not an address")]
    [InlineData(null)]
    public void Lookup_UnknownOrInvalid_ReturnsNull(string? value)
    {
        using var lookup = Load(City, Asn);

        Assert.Null(lookup.Lookup(value));
    }

    [Fact]
    public void Lookup_NothingConfigured_ReturnsNull()
    {
        using var lookup = Load(null);

        Assert.Null(lookup.Lookup("81.2.69.142"));
        Assert.Empty(lookup.Databases);
    }

    [Fact]
    public void Reload_PicksUpAFileThatAppears_AndKeepsTheLastGoodCopy()
    {
        var path = Path.Combine(_directory, "db.mmdb");
        using var lookup = Load(path);
        Assert.Empty(lookup.Databases); // Missing at startup: no exception, nothing loaded.

        File.Copy(City, path);
        lookup.Reload();
        Assert.Equal("GB", lookup.Lookup("81.2.69.142")?["geo.country.iso_code"]);

        File.WriteAllText(path, "half-written");
        lookup.Reload();
        Assert.Equal("GB", lookup.Lookup("81.2.69.142")?["geo.country.iso_code"]);

        File.Delete(path);
        lookup.Reload();
        Assert.Single(lookup.Databases);

        File.Copy(Asn, path);
        lookup.Reload();
        Assert.Null(lookup.Lookup("81.2.69.142")?.GetValueOrDefault("geo.country.iso_code")); // The cached city answer went with the old file.
        Assert.Equal("1221", lookup.Lookup("1.128.0.0")?["as.number"]);
    }

    [Fact]
    public void Reload_FollowsASymlinkThatIsRepointed()
    {
        // How Kubernetes updates a mounted volume.
        var link = Path.Combine(_directory, "current.mmdb");
        File.CreateSymbolicLink(link, City);
        using var lookup = Load(link);

        File.Delete(link);
        File.CreateSymbolicLink(link, Asn);
        lookup.Reload();

        Assert.Equal("1221", lookup.Lookup("1.128.0.0")?["as.number"]);
    }

    private static GeoIpLookup Load(string? location, string? asn = null)
    {
        var lookup = new GeoIpLookup(
            Options.Create(new GeoIpOptions { LocationDatabase = location, AsnDatabase = asn }),
            NullLogger<GeoIpLookup>.Instance);
        lookup.Reload();
        return lookup;
    }

    private static string TestFile(string name) => Path.Combine(AppContext.BaseDirectory, "GeoIp", "TestData", name);
}
