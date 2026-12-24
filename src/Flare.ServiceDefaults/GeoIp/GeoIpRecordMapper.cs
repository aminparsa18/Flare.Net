using System.Globalization;
using System.Net;

namespace Flare.ServiceDefaults.GeoIp;

/// <summary>
/// Pure half of the GeoIP lookup: reads an address out of an attribute value, and maps a raw <c>.mmdb</c> record to
/// attributes. Understands the two layouts in use - MaxMind's nested one (also DB-IP's) and IPinfo's flat one.
/// </summary>
/// <remarks>
/// <c>geo.*</c> names follow OpenTelemetry's semantic conventions; those have no ASN attributes, so <c>as.*</c> follows
/// Elastic Common Schema. Coordinates and postal codes are deliberately not written (ADR-0293).
/// </remarks>
public static class GeoIpRecordMapper
{
    public const string ContinentCode = "geo.continent.code";
    public const string CountryIsoCode = "geo.country.iso_code";
    public const string RegionIsoCode = "geo.region.iso_code";
    public const string LocalityName = "geo.locality.name";
    public const string AsNumber = "as.number";
    public const string AsOrganizationName = "as.organization.name";

    /// <summary>
    /// Accepts a bare address, one with a port (<c>1.2.3.4:80</c>, <c>[::1]:80</c>), or an <c>X-Forwarded-For</c>-style
    /// comma-separated list, whose first entry is used. IPv4-mapped IPv6 comes back as IPv4.
    /// </summary>
    public static IPAddress? ParseAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var span = value.AsSpan();
        var comma = span.IndexOf(',');
        span = (comma < 0 ? span : span[..comma]).Trim();

        // .NET also parses "42" and "1.2" as IPv4 addresses; a plain number in an attribute isn't one.
        if (!span.Contains(':') && span.Count('.') != 3)
        {
            return null;
        }

        if (!IPEndPoint.TryParse(span, out var endpoint))
        {
            return null;
        }

        return endpoint.Address.IsIPv4MappedToIPv6 ? endpoint.Address.MapToIPv4() : endpoint.Address;
    }

    /// <summary>Adds whatever <paramref name="record"/> has to <paramref name="into"/>; a key that is already there is kept.</summary>
    public static void Map(IReadOnlyDictionary<string, object> record, IDictionary<string, string> into)
    {
        // "country" is an object in MaxMind's layout and a plain name (or, in older IPinfo files, a code) in IPinfo's.
        var country = Text(Child(record, "country"), "iso_code") ?? Text(record, "country_code") ?? TwoLetter(Text(record, "country"));
        Add(into, ContinentCode, Text(Child(record, "continent"), "code") ?? Text(record, "continent_code"));
        Add(into, CountryIsoCode, country);

        if (country is not null
            && record.TryGetValue("subdivisions", out var value) && value is IEnumerable<object> subdivisions
            && Text(subdivisions.FirstOrDefault() as IReadOnlyDictionary<string, object>, "iso_code") is { } region)
        {
            Add(into, RegionIsoCode, $"{country}-{region}"); // ISO 3166-2, which the convention asks for.
        }

        Add(into, LocalityName, Text(Child(Child(record, "city"), "names"), "en") ?? Text(record, "city"));

        var asn = Text(record, "autonomous_system_number") ?? Text(record, "asn");
        Add(into, AsNumber, asn is not null && asn.StartsWith("AS", StringComparison.OrdinalIgnoreCase) ? asn[2..] : asn);
        Add(into, AsOrganizationName, Text(record, "autonomous_system_organization") ?? Text(record, "as_name"));
    }

    private static void Add(IDictionary<string, string> into, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            into.TryAdd(key, value);
        }
    }

    private static IReadOnlyDictionary<string, object>? Child(IReadOnlyDictionary<string, object>? record, string key) =>
        record is not null && record.TryGetValue(key, out var value) ? value as IReadOnlyDictionary<string, object> : null;

    private static string? Text(IReadOnlyDictionary<string, object>? record, string key) =>
        record is not null && record.TryGetValue(key, out var value)
            ? value switch
            {
                string text => text,
                int or long or uint or ulong => Convert.ToString(value, CultureInfo.InvariantCulture),
                _ => null,
            }
            : null;

    private static string? TwoLetter(string? value) => value is { Length: 2 } ? value : null;
}
