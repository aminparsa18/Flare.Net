namespace Flare.ServiceDefaults.GeoIp;

/// <summary>IP lookup files for the pipeline rules' <c>GeoIp</c> action (ADR-0293). Set the same values on Ingest, which enriches logs, and Api, which previews rules.</summary>
public sealed class GeoIpOptions
{
    public const string SectionName = "GeoIp";

    /// <summary>Path of a country or city <c>.mmdb</c> file, such as GeoLite2 City, DB-IP Lite or IPinfo Lite. Empty means no location attributes.</summary>
    public string? LocationDatabase { get; set; }

    /// <summary>Path of an ASN <c>.mmdb</c> file, such as GeoLite2 ASN. Not needed when the location file already has ASN fields, as IPinfo Lite does.</summary>
    public string? AsnDatabase { get; set; }

    /// <summary>How often the files are checked for changes. A replaced file is loaded without a restart.</summary>
    public TimeSpan ReloadInterval { get; set; } = TimeSpan.FromMinutes(1);
}
