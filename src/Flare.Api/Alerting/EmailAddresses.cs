using MimeKit;

namespace Flare.Api.Alerting;

/// <summary>
/// The one email-address check shared by every place Flare accepts an address it will later send to
/// (alert email channels, dashboard report recipients). Since MimeKit 5.1, <see cref="MailboxAddress.TryParse(string, out MailboxAddress)"/>
/// rejects a bare mailbox without a domain (<c>oncall</c>) by default; the explicit <c>@</c> check keeps
/// that rule here rather than depending on a parser default.
/// </summary>
public static class EmailAddresses
{
    public static bool IsValid(string? address) =>
        !string.IsNullOrWhiteSpace(address) && MailboxAddress.TryParse(address, out var mailbox) && mailbox.Address.Contains('@');

    /// <summary>
    /// Validates a comma/semicolon-separated recipient list (see <see cref="EmailAlertNotifier.SplitRecipients"/>).
    /// Returns an error message naming <paramref name="field"/>, or null when every entry is a valid address.
    /// </summary>
    public static string? ValidateRecipients(string? recipients, string field)
    {
        var list = EmailAlertNotifier.SplitRecipients(recipients ?? "");
        if (list.Count == 0)
        {
            return $"{field} must list at least one email address.";
        }

        var invalid = list.FirstOrDefault(r => !IsValid(r));
        return invalid is null ? null : $"{field} contains '{invalid}', which is not a valid email address (name@domain).";
    }
}
