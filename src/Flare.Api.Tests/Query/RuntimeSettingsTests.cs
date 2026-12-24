using Flare.Api.Model;
using Flare.Api.Query;
using Xunit;

namespace Flare.Api.Tests.Query;

public class RuntimeSettingsTests
{
    [Fact]
    public void Request_requires_enabled()
    {
        Assert.NotNull(new PiiRedactionSettingRequest().Validate());
        Assert.Null(new PiiRedactionSettingRequest { Enabled = false }.Validate());
        Assert.Null(new PiiRedactionSettingRequest { Enabled = true }.Validate());
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", null)]
    [InlineData("\"yes\"", null)]
    [InlineData("not json", null)]
    public void Stored_value_reads_only_json_booleans(string json, bool? expected) =>
        Assert.Equal(expected, RuntimeSettingsQueryService.ParseBool(json));

    [Fact]
    public void Ui_defaults_request_requires_at_least_one_field()
    {
        Assert.NotNull(new UiDefaultsRequest().Validate());
        Assert.Null(new UiDefaultsRequest { Theme = "dark" }.Validate());
    }

    [Fact]
    public void Ui_defaults_request_rejects_unknown_choices()
    {
        Assert.NotNull(new UiDefaultsRequest { Theme = "Dark" }.Validate());
        Assert.NotNull(new UiDefaultsRequest { NavLayout = "left" }.Validate());
        Assert.NotNull(new UiDefaultsRequest { Density = "" }.Validate());
        Assert.NotNull(new UiDefaultsRequest { ContentWidth = "wide" }.Validate());
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("UTC", true)]
    [InlineData("Europe/Berlin", true)]
    [InlineData("America/Argentina/Buenos_Aires", true)]
    [InlineData("Etc/GMT+3", true)]
    [InlineData("", false)]
    [InlineData("Europe/", false)]
    [InlineData("Europe Berlin", false)]
    [InlineData("UTC\n", false)]
    public void Ui_defaults_time_zone_is_checked_for_shape(string zone, bool valid) =>
        Assert.Equal(valid, new UiDefaultsRequest { TimeZone = zone }.Validate() is null);

    [Fact]
    public void Stored_ui_defaults_that_do_not_validate_read_as_none()
    {
        Assert.Equal(new UiDefaultsRequest { Theme = "dark", TimeZone = "UTC" }, RuntimeSettingsQueryService.ParseUiDefaults("""{"theme":"dark","timeZone":"UTC"}"""));
        Assert.Equal(new UiDefaultsRequest(), RuntimeSettingsQueryService.ParseUiDefaults("""{"theme":"neon"}"""));
        Assert.Equal(new UiDefaultsRequest(), RuntimeSettingsQueryService.ParseUiDefaults("null"));
        Assert.Equal(new UiDefaultsRequest(), RuntimeSettingsQueryService.ParseUiDefaults("not json"));
    }
}
