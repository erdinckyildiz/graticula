using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Graticula.Host.Pki;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-315 §5.2–§5.4 without a server: the fields a certificate names an account by, the shapes a proxy forwards it in,
/// and the settings that refuse to start.
/// </summary>
public sealed class ACertificateIsReadByItsFieldTests
{
    [Fact]
    public void Each_field_is_read_from_where_the_certificate_keeps_it()
    {
        using TestPki pki = new("Field CA");
        using X509Certificate2 card = pki.Issue("Ada Lovelace", email: "ada@example.test", upn: "alovelace@corp.example.test");

        Assert.Equal("Ada Lovelace", ClientCertificates.Field(card, "cn"));
        Assert.Equal("ada@example.test", ClientCertificates.Field(card, "email"));
        Assert.Equal("alovelace@corp.example.test", ClientCertificates.Field(card, "upn"));

        using X509Certificate2 bare = pki.Issue(null);
        Assert.Null(ClientCertificates.Field(bare, "cn"));
        Assert.Null(ClientCertificates.Field(bare, "email"));
        Assert.Null(ClientCertificates.Field(bare, "upn"));
    }

    [Theory]
    [InlineData("Ada Lovelace", "Ada.Lovelace")]
    [InlineData("ada@example.test", "ada")]
    [InlineData("  Jane   Q  Public ", "Jane.Q.Public")]
    public void An_account_name_is_the_part_before_an_at_with_spaces_as_dots(string value, string expected) =>
        Assert.Equal(expected, ClientCertificates.AccountName(value));

    [Fact]
    public void A_forwarded_certificate_is_read_as_der_pem_or_url_encoded_pem()
    {
        using TestPki pki = new("Header CA");
        using X509Certificate2 card = pki.Issue("Grace Hopper");

        foreach (string forwarded in new[]
        {
            Convert.ToBase64String(card.RawData),
            card.ExportCertificatePem(),
            Uri.EscapeDataString(card.ExportCertificatePem()),
        })
        {
            using X509Certificate2? read = ClientCertificates.FromHeader(forwarded);
            Assert.NotNull(read);
            Assert.Equal(card.Thumbprint, read.Thumbprint);
        }

        Assert.Null(ClientCertificates.FromHeader("not a certificate"));
        Assert.Null(ClientCertificates.FromHeader(""));
    }

    /// <summary>
    /// The header is read from a trusted proxy and nobody else; and Caddy's placeholder, left as written when the client
    /// presented no certificate (Caddy 2.10.2, measured 2026-11-23), is no certificate rather than a broken one.
    /// </summary>
    [Fact]
    public async Task The_header_is_a_trusted_proxys_and_an_unreplaced_placeholder_is_none()
    {
        using TestPki pki = new("Presented CA");
        using X509Certificate2 card = pki.Issue("Grace Hopper");
        ClientCertificates reader = new(
            new ClientCertificateSettings(ClientCertificateMode.Off, [pki.Authority], "X-Client-Cert", RevocationPolicy.Off, null),
            CallerAddress.Trusted("127.0.0.1"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ClientCertificates>.Instance);

        async Task<(X509Certificate2? Certificate, string? Ignored)> FromAsync(string peer, string value)
        {
            Microsoft.AspNetCore.Http.DefaultHttpContext context = new();
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(peer);
            context.Request.Headers["X-Client-Cert"] = value;
            return await reader.PresentedAsync(context);
        }

        (X509Certificate2? trusted, _) = await FromAsync("127.0.0.1", Convert.ToBase64String(card.RawData));
        Assert.Equal(card.Thumbprint, trusted?.Thumbprint);
        Assert.Null(reader.Refusal(trusted!));

        (X509Certificate2? stranger, string? ignored) = await FromAsync("10.1.2.3", Convert.ToBase64String(card.RawData));
        Assert.Null(stranger);
        Assert.Contains("not a trusted proxy", ignored, StringComparison.Ordinal);

        (X509Certificate2? placeholder, string? said) = await FromAsync("127.0.0.1", "{http.request.tls.client.certificate_der_base64}");
        Assert.Null(placeholder);
        Assert.Null(said);
    }

    /// <summary>
    /// D-486: an authority set from the admin API is believed as soon as the node uses it, beside the file's, and is not
    /// once it is taken away; the file's stays throughout.
    /// </summary>
    [Fact]
    public void An_authority_set_from_the_admin_api_is_believed_beside_the_files_and_until_it_is_removed()
    {
        using TestPki file = new("File CA");
        using TestPki added = new("Added CA");
        using X509Certificate2 fromFile = file.Issue("Ada Lovelace");
        using X509Certificate2 fromAdded = added.Issue("Grace Hopper");

        ClientCertificates reader = new(
            new ClientCertificateSettings(ClientCertificateMode.Off, [file.Authority], "X-Client-Cert", RevocationPolicy.Off, null),
            CallerAddress.Trusted("127.0.0.1"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ClientCertificates>.Instance);

        Assert.Null(reader.Refusal(fromFile));
        Assert.Contains("not an authority this server trusts", reader.Refusal(fromAdded), StringComparison.Ordinal);

        Assert.Null(ClientCertificateAuthorities.Read(added.Pem, out IReadOnlyList<X509Certificate2> read));
        reader.UseStored(read);
        Assert.Null(reader.Refusal(fromAdded));
        Assert.Null(reader.Refusal(fromFile));
        Assert.Equal(2, reader.Authorities.Count);

        // The file's authority sent again is counted once.
        reader.UseStored([.. read, file.Authority]);
        Assert.Equal(2, reader.Authorities.Count);

        reader.UseStored([]);
        Assert.Contains("not an authority this server trusts", reader.Refusal(fromAdded), StringComparison.Ordinal);
        Assert.Null(reader.Refusal(fromFile));

        // With no file and nothing set, nobody is believed.
        ClientCertificates bare = new(
            new ClientCertificateSettings(ClientCertificateMode.Off, [], "X-Client-Cert", RevocationPolicy.Off, null),
            CallerAddress.Trusted("127.0.0.1"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ClientCertificates>.Instance);
        Assert.Contains("not configured with any certificate authority", bare.Refusal(fromAdded), StringComparison.Ordinal);
        bare.UseStored(read);
        Assert.Null(bare.Refusal(fromAdded));
    }

    /// <summary>D-486: what the admin API refuses to add, each with its reason; and the stored bundle reads back.</summary>
    [Fact]
    public void The_admin_api_takes_certificate_authorities_and_nothing_else()
    {
        using TestPki pki = new("Bundle CA");
        using TestPki other = new("Other CA");
        using X509Certificate2 leaf = pki.Issue("Not An Authority");

        Assert.Contains("required", ClientCertificateAuthorities.Read("  ", out _), StringComparison.Ordinal);
        Assert.Contains("no certificate", ClientCertificateAuthorities.Read("hello", out _), StringComparison.Ordinal);
        Assert.Contains("private key", ClientCertificateAuthorities.Read(
            pki.Pem + "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n", out _), StringComparison.Ordinal);
        Assert.Contains("is not a certificate authority", ClientCertificateAuthorities.Read(leaf.ExportCertificatePem(), out _), StringComparison.Ordinal);

        Assert.Null(ClientCertificateAuthorities.Read(pki.Pem + "\n" + other.Pem, out IReadOnlyList<X509Certificate2> two));
        Assert.Equal(2, two.Count);

        IReadOnlyList<X509Certificate2> back = ClientCertificateAuthorities.Parse(ClientCertificateAuthorities.Bundle(two));
        Assert.Equal(two.Select(c => c.Thumbprint), back.Select(c => c.Thumbprint));
        Assert.Empty(ClientCertificateAuthorities.Parse(null));
        Assert.Empty(ClientCertificateAuthorities.Parse("not pem"));
    }

    [Fact]
    public void Off_is_the_default_and_reads_no_authorities()
    {
        ClientCertificateSettings settings = Read(new Dictionary<string, string?>(), requireHttps: true, proxies: false);
        Assert.False(settings.Enabled);
        Assert.Equal(RevocationPolicy.SoftFail, settings.Revocation);
    }

    [Fact]
    public void A_setting_that_cannot_work_refuses_to_start()
    {
        using TestPki pki = new("Settings CA");
        string directory = Path.Combine(Path.GetTempPath(), "graticula-pki-settings-" + Guid.NewGuid().ToString("N")[..8]);
        string authorities = pki.WriteTo(directory);

        try
        {
            // D-486: without the file the server starts, trusting only what the admin API adds (none yet).
            ClientCertificateSettings noFile = Read(new() { ["Graticula:ClientCertificates:Mode"] = "Allow" }, requireHttps: true, proxies: false);
            Assert.True(noFile.Enabled);
            Assert.Empty(noFile.Authorities);
            Assert.Equal(30, noFile.RefreshSeconds);
            Refused("RefreshSeconds", new()
            {
                ["Graticula:ClientCertificates:Mode"] = "Allow", ["Graticula:ClientCertificates:RefreshSeconds"] = "0",
            }, requireHttps: true, proxies: false);
            Refused("RequireHttps is false", new()
            {
                ["Graticula:ClientCertificates:Mode"] = "Require", ["Graticula:ClientCertificates:Authorities"] = authorities,
            }, requireHttps: false, proxies: false);
            Refused("TrustedProxies is empty", new()
            {
                ["Graticula:ClientCertificates:Header"] = "X-Client-Cert", ["Graticula:ClientCertificates:Authorities"] = authorities,
            }, requireHttps: true, proxies: false);
            Refused("one of Off, Allow or Require", new() { ["Graticula:ClientCertificates:Mode"] = "Sometimes" }, requireHttps: true, proxies: false);
            Refused("could not be read", new()
            {
                ["Graticula:ClientCertificates:Mode"] = "Allow",
                ["Graticula:ClientCertificates:Authorities"] = Path.Combine(directory, "missing.pem"),
            }, requireHttps: true, proxies: false);

            ClientCertificateSettings working = Read(new()
            {
                ["Graticula:ClientCertificates:Header"] = "X-Client-Cert",
                ["Graticula:ClientCertificates:Authorities"] = authorities,
                ["Graticula:ClientCertificates:Revocation"] = "hardfail",
            }, requireHttps: false, proxies: true);
            Assert.True(working.Enabled);
            Assert.Equal(ClientCertificateMode.Off, working.Mode);
            Assert.Equal(RevocationPolicy.HardFail, working.Revocation);
            Assert.Single(working.Authorities);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Refused(string says, Dictionary<string, string?> values, bool requireHttps, bool proxies)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Read(values, requireHttps, proxies));
        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
    }

    private static ClientCertificateSettings Read(Dictionary<string, string?> values, bool requireHttps, bool proxies) =>
        ClientCertificateSettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            requireHttps,
            proxies ? CallerAddress.Trusted("127.0.0.1") : []);
}
