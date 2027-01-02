using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Graticula.Platform.Secrets;

namespace Graticula.Host.Notifications;

/// <summary>How an organisation's mail leaves — ADR-400 §5.1. Kept as one JSON value under <see cref="Name"/>, one for each organisation.</summary>
/// <param name="Enabled">Whether mail is sent at all.</param>
/// <param name="Host">The mail server.</param>
/// <param name="Port">Its port.</param>
/// <param name="Security"><c>starttls</c>, <c>tls</c> or <c>none</c>.</param>
/// <param name="User">The name to sign in with, or null for a server that asks none.</param>
/// <param name="SealedPassword">The password as <see cref="SecretProtector"/> sealed it, base64, or null.</param>
/// <param name="KeyVersion">The key it is sealed with.</param>
/// <param name="From">The address mail comes from.</param>
/// <param name="FromName">The name beside it, or null for the organisation's.</param>
/// <param name="Address">This site's own address, which every link in a mail begins with. Never taken from a request.</param>
/// <param name="Reset">Whether a member who forgot their password may have a link sent.</param>
/// <param name="Outside">Whether a report may be sent to an address that is no member's (ADR-404 §5.5).</param>
internal sealed record MailSettings(
    bool Enabled = false, string Host = "", int Port = 587, string Security = "starttls", string? User = null, string? SealedPassword = null,
    int KeyVersion = 0, string From = "", string? FromName = null, string Address = "", bool Reset = true, bool Outside = false)
{
    /// <summary>The name the setting is kept under.</summary>
    public const string Name = "mail";

    /// <summary>How the connection may be kept from being read.</summary>
    public static readonly string[] Securities = ["starttls", "tls", "none"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Whether a mail can be sent.</summary>
    [JsonIgnore]
    public bool Ready => Enabled && Wrong is null;

    /// <summary>What is wrong with it, or null.</summary>
    [JsonIgnore]
    public string? Wrong => this switch
    {
        { Host.Length: 0 or > 253 } => "Enter the mail server's name.",
        _ when Uri.CheckHostName(Host) == UriHostNameType.Unknown => "The mail server's name is not a host name or an address.",
        { Port: < 1 or > 65535 } => "The port is 1 to 65535.",
        _ when !Securities.Contains(Security) => "The connection is secured with starttls, tls or none.",
        { Security: "none", User.Length: > 0 } => "A password is not sent over a connection that is not encrypted. Choose STARTTLS or TLS, or leave the user name empty.",
        _ when !IsAddress(From) => "Enter the address that e-mail comes from.",
        { FromName.Length: > 100 } => "The sender's name is at most 100 characters.",
        _ when !IsSite(Address) => "Enter this site's address, such as https://maps.example.com. Links in an e-mail begin with it.",
        _ => null,
    };

    /// <summary>Whether a text is one mail address and nothing else: what it holds goes into a mail's header.</summary>
    public static bool IsAddress(string? text) =>
        text is { Length: > 2 and <= 254 } && text.IndexOf('@', StringComparison.Ordinal) is > 0 and var at && at == text.LastIndexOf('@')
        && at < text.Length - 1 && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '(' or ')' or ',' or ';' or ':' or '"' or '\\' or '[' or ']');

    private static bool IsSite(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? site) && site.Scheme is "https" or "http" && site!.UserInfo.Length == 0 && site.Query.Length == 0
        && site.Fragment.Length == 0 && !text.EndsWith('/');

    /// <summary>What is kept, and off where nothing is or it cannot be read.</summary>
    public static MailSettings Parse(string? stored)
    {
        try
        {
            return string.IsNullOrWhiteSpace(stored) ? new MailSettings() : JsonSerializer.Deserialize<MailSettings>(stored, Json) ?? new MailSettings();
        }
        catch (JsonException)
        {
            return new MailSettings();
        }
    }

    /// <summary>The value to store.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The settings with a new password sealed in them, or with none.</summary>
    public MailSettings WithPassword(SecretProtector protector, string? password) => string.IsNullOrEmpty(password)
        ? this with { SealedPassword = null, KeyVersion = 0 }
        : this with { SealedPassword = Convert.ToBase64String(protector.Protect(password)), KeyVersion = protector.KeyVersion };

    /// <summary>The password, unsealed, or null.</summary>
    /// <exception cref="SecretProtectionException">It was sealed with a key this server does not hold.</exception>
    public string? Password(SecretProtector protector) =>
        SealedPassword is null ? null : protector.Unprotect(Convert.FromBase64String(SealedPassword), KeyVersion);
}
