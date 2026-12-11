using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-486, ADR-014 §7 item 3: a certificate authority added from the admin API on one node is believed by another node of
/// the same site without a restart, and stops being believed on both when it is removed; the file's authority stays.
/// </summary>
/// <remarks>
/// Two real server processes over one platform store (<see cref="TwoNodeSite"/>), each receiving certificates from a
/// trusted proxy's header (the loopback), with the file trusting one CA and <c>RefreshSeconds</c> at 1 so the second node
/// follows quickly. Every certificate is made in the test.
/// </remarks>
[Trait("Needs", "TwoNodes")]
public sealed class AnAuthorityIsAddedWithoutARestartTests : IAsyncLifetime
{
    private const string Header = "X-Client-Cert";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "graticula-pki-admin-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly TwoNodeSite _site = new();

    /// <inheritdoc/>
    public Task InitializeAsync() => _site.InitializeAsync();

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await _site.DisposeAsync();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A node may still hold the file for a moment; it is a temporary directory.
        }
    }

    private static async Task<HttpStatusCode> SignInAsync(TwoNodeSite.Node node, string providerId, X509Certificate2 card)
    {
        using HttpClient browser = TestPki.Browser(node.Port, null);
        using HttpRequestMessage start = new(HttpMethod.Get, $"/rest/auth/pki/{providerId}/start?return=/rest/whoami");
        start.Headers.Add(Header, Convert.ToBase64String(card.RawData));
        using HttpResponseMessage started = await browser.SendAsync(start);
        return started.StatusCode;
    }

    [Fact]
    public async Task An_authorityaddedCa_on_one_node_is_believed_on_the_other_and_removed_from_both()
    {
        using TestPki fileCa = new("File CA");
        using TestPki addedCa = new("Added by the admin API CA");
        Dictionary<string, string> settings = TestPki.Settings(
            ("Graticula__ClientCertificates__Authorities", fileCa.WriteTo(_directory)),
            ("Graticula__ClientCertificates__Header", Header),
            ("Graticula__ClientCertificates__RefreshSeconds", "1"),
            ("Graticula__TrustedProxies", "127.0.0.1/32"));

        TwoNodeSite.Node first = await _site.StartAsync("pki-admin-a", settings);
        TwoNodeSite.Node second = await _site.StartAsync("pki-admin-b", settings);
        string token = await first.SignInAsync();

        (int status, string body) = await first.SendAsync(HttpMethod.Post, "/admin/identity-providers", token, new
        {
            kind = "pki",
            name = "Smart card",
            usernameClaim = "cn",
            autoCreate = true,
            defaultRole = "viewer",
        });
        Assert.True(status == 201, $"Adding the PKI provider answered {status}: {body}");
        string providerId = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        using X509Certificate2 card = addedCa.Issue($"Grace Hopper {Guid.NewGuid().ToString("N")[..6]}");
        using X509Certificate2 fileCard = fileCa.Issue($"Ada Lovelace {Guid.NewGuid().ToString("N")[..6]}");

        // Before: the file's authority is believed on both nodes, the other one on neither.
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(second, providerId, card));
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(second, providerId, fileCard));

        // What the admin API lists: the file's, marked as the file's.
        (status, body) = await first.SendAsync(HttpMethod.Get, "/admin/security/client-certificates/authorities", token);
        Assert.True(status == 200, body);
        JsonElement listed = JsonDocument.Parse(body).RootElement;
        Assert.Equal("file", listed.GetProperty("authorities").EnumerateArray().Single().GetProperty("source").GetString());

        // Refused: a certificate that is not an authority.
        (status, body) = await first.SendAsync(HttpMethod.Post, "/admin/security/client-certificates/authorities", token,
            new { pem = card.ExportCertificatePem() });
        Assert.True(status == 400 && body.Contains("is not a certificate authority", StringComparison.Ordinal), $"{status}: {body}");

        // Added on the first node.
        (status, body) = await first.SendAsync(HttpMethod.Post, "/admin/security/client-certificates/authorities", token,
            new { pem = addedCa.Pem });
        Assert.True(status == 201, $"Adding the authority answered {status}: {body}");
        string thumbprint = addedCa.Authority.Thumbprint;
        Assert.Contains(JsonDocument.Parse(body).RootElement.GetProperty("authorities").EnumerateArray(),
            a => a.GetProperty("thumbprint").GetString() == thumbprint && a.GetProperty("source").GetString() == "admin");

        // Adding it again changes nothing and says so with 200.
        (status, _) = await first.SendAsync(HttpMethod.Post, "/admin/security/client-certificates/authorities", token,
            new { pem = addedCa.Pem });
        Assert.Equal(200, status);

        // The first node believes it at once; the second follows without a restart.
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(first, providerId, card));
        await TwoNodeSite.Node.UntilAsync(
            () => SignInAsync(second, providerId, card), s => s == HttpStatusCode.Redirect, TimeSpan.FromSeconds(30),
            "The second node believing the authority added on the first");

        // The file's authority cannot be removed here, and says where it is.
        (status, body) = await first.SendAsync(HttpMethod.Delete,
            $"/admin/security/client-certificates/authorities/{fileCa.Authority.Thumbprint}", token);
        Assert.True(status == 409 && body.Contains("restart", StringComparison.Ordinal), $"{status}: {body}");

        // Removed on the second node: neither believes it any more, and the file's is still believed.
        (status, body) = await second.SendAsync(HttpMethod.Delete,
            $"/admin/security/client-certificates/authorities/{thumbprint}", await second.SignInAsync());
        Assert.True(status == 200, $"Removing the authority answered {status}: {body}");
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(second, providerId, card));
        await TwoNodeSite.Node.UntilAsync(
            () => SignInAsync(first, providerId, card), s => s == HttpStatusCode.Unauthorized, TimeSpan.FromSeconds(30),
            "The first node no longer believing the authority removed on the second");
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(first, providerId, fileCard));

        // Only an administrator may change it.
        (status, _) = await first.SendAsync(HttpMethod.Post, "/admin/security/client-certificates/authorities", null,
            new { pem = addedCa.Pem });
        Assert.True(status is 401 or 403, $"Anonymous add answered {status}");
    }
}
