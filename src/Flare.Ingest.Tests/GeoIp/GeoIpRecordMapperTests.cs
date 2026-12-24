using Flare.ServiceDefaults.GeoIp;
using Xunit;

namespace Flare.Ingest.Tests.GeoIp;

public class GeoIpRecordMapperTests
{
    [Theory]
    [InlineData("81.2.69.142", "81.2.69.142")]
    [InlineData(" 81.2.69.142 ", "81.2.69.142")]
    [InlineData("81.2.69.142:51234", "81.2.69.142")]
    [InlineData("81.2.69.142, 10.0.0.1", "81.2.69.142")]
    [InlineData("::ffff:81.2.69.142", "81.2.69.142")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("[2001:db8::1]:443", "2001:db8::1")]
    public void ParseAddress_AcceptsWhatClientAddressAttributesHold(string value, string expected) =>
        Assert.Equal(expected, GeoIpRecordMapper.ParseAddress(value)?.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("42")] // .NET would read these two as 0.0.0.42 and 1.0.0.2.
    [InlineData("1.2")]
    [InlineData("unknown")]
    [InlineData("www.example.co.uk")]
    [InlineData("***")]
    public void ParseAddress_RejectsEverythingElse(string? value) => Assert.Null(GeoIpRecordMapper.ParseAddress(value));

    [Fact]
    public void Map_IpinfoLiteLayout()
    {
        var into = new Dictionary<string, string>();

        GeoIpRecordMapper.Map(new Dictionary<string, object>
        {
            ["country"] = "United States",
            ["country_code"] = "US",
            ["continent"] = "North America",
            ["continent_code"] = "NA",
            ["asn"] = "AS15169",
            ["as_name"] = "Google LLC",
        }, into);

        Assert.Equal(new Dictionary<string, string>
        {
            ["geo.continent.code"] = "NA",
            ["geo.country.iso_code"] = "US",
            ["as.number"] = "15169",
            ["as.organization.name"] = "Google LLC",
        }, into);
    }

    [Fact]
    public void Map_SubdivisionWithoutIsoCode_AddsNoRegion()
    {
        // DB-IP's free city file has region names only.
        var into = new Dictionary<string, string>();

        GeoIpRecordMapper.Map(new Dictionary<string, object>
        {
            ["country"] = new Dictionary<string, object> { ["iso_code"] = "FR" },
            ["subdivisions"] = new List<object> { new Dictionary<string, object> { ["names"] = new Dictionary<string, object> { ["en"] = "Normandy" } } },
        }, into);

        Assert.Equal(["geo.country.iso_code"], into.Keys);
    }
}
