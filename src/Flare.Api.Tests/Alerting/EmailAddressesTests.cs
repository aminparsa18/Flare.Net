using Flare.Api.Alerting;
using Flare.Api.Model;
using Microsoft.Extensions.Options;
using Xunit;

namespace Flare.Api.Tests.Alerting;

/// <summary>
/// Covers <see cref="EmailAddresses"/> and the early, I/O-free rejection in <see cref="EmailAlertNotifier"/>: an address
/// MimeKit can't parse (since 5.1 that includes a bare mailbox without a domain) is reported as a Failed result
/// rather than thrown before the notifier's own catch.
/// </summary>
public class EmailAddressesTests
{
    [Theory]
    [InlineData("oncall@example.com")]
    [InlineData("On Call <oncall@example.com>")]
    [InlineData("alerts@localhost")]
    public void IsValid_AcceptsAddressesWithADomain(string address) =>
        Assert.True(EmailAddresses.IsValid(address));

    [Theory]
    [InlineData("oncall")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("not an address")]
    [InlineData("a@")]
    public void IsValid_RejectsAddressesWithoutADomain(string? address) =>
        Assert.False(EmailAddresses.IsValid(address));

    [Fact]
    public void ValidateRecipients_AllValid_ReturnsNull() =>
        Assert.Null(EmailAddresses.ValidateRecipients("a@example.com; b@example.com", "emailTo"));

    [Fact]
    public void ValidateRecipients_NamesTheBadEntry()
    {
        var error = EmailAddresses.ValidateRecipients("a@example.com, oncall", "emailTo");

        Assert.NotNull(error);
        Assert.Contains("emailTo", error);
        Assert.Contains("'oncall'", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ,; ")]
    public void ValidateRecipients_EmptyList_IsInvalid(string recipients) =>
        Assert.NotNull(EmailAddresses.ValidateRecipients(recipients, "emailTo"));

    [Fact]
    public async Task Notifier_DomainlessRecipient_FailsWithoutConnecting()
    {
        var result = await Notifier(from: "flare@example.com").SendAsync(Rule(), Channel("oncall"), 1, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("'oncall'", result.Error);
    }

    [Fact]
    public async Task Notifier_InvalidFrom_FailsWithoutConnecting()
    {
        var result = await Notifier(from: "flare").SendAsync(Rule(), Channel("oncall@example.com"), 1, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("Email:From", result.Error);
    }

    private static EmailAlertNotifier Notifier(string from) => new(
        Options.Create(new EmailOptions { Host = "smtp.invalid", From = from }),
        Options.Create(new AlertLinkOptions()));

    private static NotificationChannel Channel(string emailTo) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Email",
        Type = NotificationChannelType.Email,
        EmailTo = emailTo,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    private static AlertRule Rule()
    {
        var now = DateTimeOffset.UtcNow;
        return new AlertRule
        {
            Id = Guid.NewGuid(),
            Name = "test rule",
            Condition = new LogFilter(),
            Threshold = new AlertThreshold { Count = 1 },
            WindowSeconds = 300,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }
}
