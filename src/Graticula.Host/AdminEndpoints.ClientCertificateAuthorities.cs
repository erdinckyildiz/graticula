using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Pki;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>A certificate authority to add, as PEM — D-486.</summary>
/// <param name="Pem">One or more PEM certificates.</param>
internal sealed record ClientCertificateAuthorityRequest(string? Pem);

/// <summary>
/// The certificate authorities a client certificate must chain to, set from the admin API — D-486, ADR-014 §7 item 3,
/// ADR-315 §5.9 as amended 2026-12-10.
/// </summary>
/// <remarks>
/// <para>
/// <b>Beside the file, not instead of it.</b> <c>Graticula:ClientCertificates:Authorities</c> is still read at start and
/// still trusted; what is added here is kept in the platform store's <c>server_setting</c> table as one PEM bundle, so
/// every node of a site reads the same list, and an air-gapped site sets it with no network and no restart. An authority
/// from the file cannot be removed here: it is the file's, and the next start would read it again.
/// </para>
/// <para>
/// <b>How a node learns of a change.</b> The node that took it uses it at once; every node also reads the bundle every
/// <c>Graticula:ClientCertificates:RefreshSeconds</c> (30 by default), so a handshake never waits on the store and another
/// node follows within that interval (INFERRED: a poll, not a notification, because one row read twice a minute is cheaper
/// than another listener, and a CA rollover is planned, not instant).
/// </para>
/// <para>
/// <b>The deployment's, not an organisation's</b> (ADR-204 §5d): the transport is one per machine, so the route is the
/// system administrator's where there are several organisations (<c>TenantRouting.SystemOnly</c>).
/// </para>
/// </remarks>
internal static partial class AdminEndpoints
{
    /// <summary>The setting the authorities are kept under.</summary>
    internal const string ClientCertificateAuthoritiesSetting = "clientCertificates.authorities";

    private const string ClientCertificateAuthoritiesRoute = "/admin/security/client-certificates/authorities";

    /// <summary>Maps the authorities' routes.</summary>
    internal static void MapClientCertificateAuthorities(WebApplication app)
    {
        app.MapGet(ClientCertificateAuthoritiesRoute, ClientCertificateAuthoritiesAsync);
        app.MapPost(ClientCertificateAuthoritiesRoute, AddClientCertificateAuthorityAsync);
        app.MapDelete(ClientCertificateAuthoritiesRoute + "/{thumbprint}", RemoveClientCertificateAuthorityAsync);
    }

    /// <summary>Every authority a client certificate may chain to, saying which came from the file and which from here.</summary>
    private static async Task ClientCertificateAuthoritiesAsync(
        HttpContext context, ClientCertificates certificates, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<X509Certificate2> stored = ClientCertificateAuthorities.Parse(
            (await store.ReadAsync(ClientCertificateAuthoritiesSetting, cancellation).ConfigureAwait(false))?.Value);
        certificates.UseStored(stored);

        await Results.Json(ClientCertificateAuthorities.Describe(certificates)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Adds one or more authorities from PEM; refuses what is not a certificate authority, by name.</summary>
    private static async Task AddClientCertificateAuthorityAsync(
        HttpContext context, ClientCertificateAuthorityRequest request, ClientCertificates certificates, IServerSettingStore store,
        IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        if (ClientCertificateAuthorities.Read(request.Pem, out IReadOnlyList<X509Certificate2> added) is { } refusal)
        {
            await Refuse(context, 400, refusal).ConfigureAwait(false);
            return;
        }

        List<X509Certificate2> stored = [.. ClientCertificateAuthorities.Parse(
            (await store.ReadAsync(ClientCertificateAuthoritiesSetting, cancellation).ConfigureAwait(false))?.Value)];
        List<X509Certificate2> fresh = [.. added.Where(a => !stored.Any(s => s.RawData.AsSpan().SequenceEqual(a.RawData)))];
        stored.AddRange(fresh);

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        await store.WriteAsync(
            ClientCertificateAuthoritiesSetting, ClientCertificateAuthorities.Bundle(stored), current?.Principal.Id, cancellation)
            .ConfigureAwait(false);
        certificates.UseStored(stored);

        await AuditAsync(context, audit, "server.client-certificate-authorities.add", ClientCertificateAuthoritiesSetting,
            Detail(new { added = fresh.Select(a => new { thumbprint = a.Thumbprint, subject = a.Subject }) }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(
                ClientCertificateAuthorities.Describe(certificates),
                statusCode: fresh.Count > 0 ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Removes an authority added here, by its SHA-1 thumbprint; one from the file is refused with the reason.</summary>
    private static async Task RemoveClientCertificateAuthorityAsync(
        HttpContext context, string thumbprint, ClientCertificates certificates, IServerSettingStore store, IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        List<X509Certificate2> stored = [.. ClientCertificateAuthorities.Parse(
            (await store.ReadAsync(ClientCertificateAuthoritiesSetting, cancellation).ConfigureAwait(false))?.Value)];
        X509Certificate2? removed = stored.Find(a => string.Equals(a.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));

        if (removed is null)
        {
            bool fromFile = certificates.Settings.Authorities.Cast<X509Certificate2>()
                .Any(a => string.Equals(a.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));

            await Refuse(context, fromFile ? 409 : 404, fromFile
                ? $"The authority {thumbprint} is read from the file {certificates.Settings.AuthoritiesPath} at start, not set "
                    + "here. Remove it from that file and restart each node."
                : $"No authority with the thumbprint {thumbprint} was added here.").ConfigureAwait(false);
            return;
        }

        stored.Remove(removed);

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        await store.WriteAsync(
            ClientCertificateAuthoritiesSetting, stored.Count == 0 ? null : ClientCertificateAuthorities.Bundle(stored),
            current?.Principal.Id, cancellation).ConfigureAwait(false);
        certificates.UseStored(stored);

        await AuditAsync(context, audit, "server.client-certificate-authorities.remove", ClientCertificateAuthoritiesSetting,
            Detail(new { thumbprint = removed.Thumbprint, subject = removed.Subject }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(ClientCertificateAuthorities.Describe(certificates)).ExecuteAsync(context).ConfigureAwait(false);
    }
}

/// <summary>Reading, checking and describing the authorities set from the admin API — D-486.</summary>
internal static class ClientCertificateAuthorities
{
    /// <summary>The most authorities one request may add; a bundle is a handful, not a trust store.</summary>
    internal const int MostPerRequest = 50;

    /// <summary>
    /// Reads PEM sent to the admin API, or says why not: it must hold certificates and nothing else, each a certificate
    /// authority (a basic-constraints extension that says otherwise is refused; a certificate without one is taken, as
    /// many old roots have none — INFERRED, it is what the file has always accepted).
    /// </summary>
    /// <param name="pem">The PEM text.</param>
    /// <param name="authorities">The certificates read.</param>
    /// <returns>Why it was refused, or null.</returns>
    internal static string? Read(string? pem, out IReadOnlyList<X509Certificate2> authorities)
    {
        authorities = [];

        if (string.IsNullOrWhiteSpace(pem))
        {
            return "'pem' is required: one or more certificates, each between -----BEGIN CERTIFICATE----- and -----END CERTIFICATE-----.";
        }

        if (pem.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        {
            return "The PEM holds a private key. A certificate authority is trusted by its certificate alone; send only the "
                + "certificate, and keep the key where it was.";
        }

        X509Certificate2Collection read = [];

        try
        {
            read.ImportFromPem(pem);
        }
        catch (CryptographicException e)
        {
            return $"The PEM could not be read as certificates: {e.Message}";
        }

        if (read.Count == 0)
        {
            return "The PEM holds no certificate. Each is between -----BEGIN CERTIFICATE----- and -----END CERTIFICATE-----.";
        }

        if (read.Count > MostPerRequest)
        {
            return $"The PEM holds {read.Count} certificates; one request adds at most {MostPerRequest}.";
        }

        foreach (X509Certificate2 certificate in read)
        {
            if (certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is { CertificateAuthority: false })
            {
                return $"{certificate.Subject} is not a certificate authority: its basic constraints say it may not issue "
                    + "certificates. Add the authority that issued it instead.";
            }
        }

        authorities = [.. read.Cast<X509Certificate2>()];
        return null;
    }

    /// <summary>The stored bundle's certificates; an unreadable bundle is none, never a refusal to serve.</summary>
    /// <param name="bundle">The stored PEM, or null.</param>
    /// <returns>The certificates.</returns>
    internal static IReadOnlyList<X509Certificate2> Parse(string? bundle)
    {
        if (string.IsNullOrWhiteSpace(bundle))
        {
            return [];
        }

        X509Certificate2Collection read = [];

        try
        {
            read.ImportFromPem(bundle);
        }
        catch (CryptographicException)
        {
            return [];
        }

        return [.. read.Cast<X509Certificate2>()];
    }

    /// <summary>The certificates as one PEM bundle, as they are stored.</summary>
    internal static string Bundle(IEnumerable<X509Certificate2> authorities)
    {
        StringBuilder text = new();

        foreach (X509Certificate2 authority in authorities)
        {
            text.Append(authority.ExportCertificatePem()).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>What the admin API answers: the transport, and every authority with where it came from.</summary>
    internal static object Describe(ClientCertificates certificates)
    {
        ArgumentNullException.ThrowIfNull(certificates);

        X509Certificate2Collection file = certificates.Settings.Authorities;

        return new
        {
            enabled = certificates.Settings.Enabled,
            file = certificates.Settings.AuthoritiesPath,
            authorities = certificates.Authorities.Cast<X509Certificate2>().Select(a => new
            {
                thumbprint = a.Thumbprint,
                subject = a.Subject,
                issuer = a.Issuer,
                notBefore = a.NotBefore.ToUniversalTime(),
                notAfter = a.NotAfter.ToUniversalTime(),
                source = file.Cast<X509Certificate2>().Any(f => f.RawData.AsSpan().SequenceEqual(a.RawData)) ? "file" : "admin",
            }).ToArray(),
        };
    }
}

/// <summary>
/// Reads the authorities set from the admin API into this node, at start and then every interval — D-486, so a node
/// that did not take the change follows it without a restart.
/// </summary>
internal sealed partial class ClientCertificateAuthorityRefresh(
    ClientCertificates certificates, IServiceProvider services, TimeSpan interval, ILogger<ClientCertificateAuthorityRefresh> log)
    : BackgroundService
{
    [LoggerMessage(EventId = 3153, Level = LogLevel.Warning,
        Message = "The client certificate authorities set from the admin API could not be read; the last list read is kept (D-486).")]
    private static partial void ReadFailed(ILogger log, Exception failed);

    [LoggerMessage(EventId = 3154, Level = LogLevel.Warning,
        Message = "Client certificates are turned on and no certificate authority is trusted yet: set Graticula:ClientCertificates:Authorities or add one at /admin/security/client-certificates/authorities (D-486).")]
    private static partial void NoneTrusted(ILogger log);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool warned = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                IServerSettingStore store = services.GetRequiredService<IServerSettingStore>();
                StoredSetting? stored = await store.ReadAsync(AdminEndpoints.ClientCertificateAuthoritiesSetting, stoppingToken)
                    .ConfigureAwait(false);
                certificates.UseStored(ClientCertificateAuthorities.Parse(stored?.Value));

                if (!warned && certificates.Settings.Enabled && certificates.Authorities.Count == 0)
                {
                    NoneTrusted(log);
                    warned = true;
                }
            }
            catch (Exception failed) when (failed is not OperationCanceledException)
            {
                ReadFailed(log, failed);
            }

            try
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
