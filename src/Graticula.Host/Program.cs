using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Api.ArcGis.Pbf;
using Graticula.Cartography;
using Graticula.Features;
using System.Diagnostics;
using Graticula.Diagnostics;
using Graticula.Geometries;
using Graticula.Raster.Tiff;
using Graticula.Coverages;
using Graticula.Platform.Catalog;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Platform.Schema;
using Graticula.Tiles;
using Graticula.Providers.PostGis;
using Graticula.Platform.Secrets;
using Graticula.Security.Argon2;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.IO.Compression;

namespace Graticula.Host;

/// <summary>The server.</summary>
public static class Program
{
    /// <summary>What this binary does, for a reader who has only the binary.</summary>
    /// <remarks>
    /// <b>Every behaviour this executable has, and nothing it does not have.</b> A usage
    /// text that lists a flag the code does not read is worse than none, so this is
    /// maintained against the argument matches in <see cref="Main"/> and
    /// <c>Tools.AdminCreator</c> rather than written from memory.
    /// </remarks>
    private const string Usage = """
        Graticula — an ArcGIS-compatible GIS server over PostGIS.

          graticula                       Serve. This is what the container does, and
                                          the remaining arguments go to ASP.NET.

          graticula keygen                Print a new 32-byte AES-256 key, base64, for
                                          Graticula__SecretKey. Needs no configuration.

          graticula migrate [--apply] [--no-backup]
                                          Report the platform schema's migrations, and
                                          run them with --apply, after taking a backup
                                          unless --no-backup. Never automatic.

          graticula backup                Back up the database, the imagery and the
                                          serving certificate into Graticula:BackupPath
                                          (ADR-193). The secret key is not included.

          graticula restore <backup> [--force]
                                          Restore a backup into this deployment, the
                                          server stopped: into a new database first,
                                          checked, then renamed into place; the one it
                                          replaces is kept. Refuses another key's
                                          backup and a newer schema.

          graticula store promote         Promote the platform store's standby when the
                                          primary is gone for good (ADR-319, ArcGIS's
                                          makePrimary). Refuses while a primary is
                                          reachable.

          graticula notebook-packages install <requirements file>
          graticula notebook-packages list
                                          Add Python packages to the ones notebooks
                                          come with, into the folder that
                                          Graticula:Notebooks:Packages names (ADR-396),
                                          and list what a notebook may import. Needs no
                                          other configuration.

          graticula tools symbology-migrate [--apply]
                                         Rewrite every stored MapLibre symbology
                                         document as CIM (ADR-052 §3.9). Reports
                                         without --apply. Omitted from this list
                                         until 2026-09-09, under a summary that
                                         promises every behaviour this executable
                                         has.

          graticula tools inventory <https://host/arcgis> [--json <file>] [--insecure]
                                          Walk an ArcGIS Server's services directory and
                                          report what this server can take over, what in
                                          part and what not, with the reason (Q-16).
                                          Read-only. A token comes from
                                          GRATICULA_INVENTORY_TOKEN. Needs no configuration.

          graticula tools migrate plan <https://host/arcgis> --to <https://graticula> --datasource <name> [--out <file>]
          graticula tools migrate apply <plan.json> --to <https://graticula> [--sharing private|organization|public]
                                          Publish an ArcGIS Server's layer definitions here,
                                          over tables a registered data source already reads
                                          (Q-16, ADR-081). plan matches layers to tables by
                                          name and writes a file to read and correct; apply
                                          publishes it, with each layer's drawing and field
                                          aliases. The account comes from GRATICULA_USER and
                                          GRATICULA_PASSWORD. Add --insecure for a
                                          self-signed certificate.

          graticula tools admincreator [--name <name>] [--password <password>]
                                          Give a store that has accounts and no
                                          administrator one. Refuses if it already has
                                          an administrator. Prefer the password in
                                          GRATICULA_ADMIN_PASSWORD: an argument lands in
                                          your shell history and in the process table.

          graticula tools manifest export [--out <file>]
          graticula tools manifest apply <file> [--credentials <file>] [--apply]
                                          The catalogue as a file to review and apply
                                          (ADR-183): data sources, folders, shared domains,
                                          services with their layers, groups, styles and
                                          sharing, and relationships, all by name. Never a
                                          credential: apply takes those from a JSON file,
                                          name to connection string. apply prints its plan
                                          and writes it, in one transaction, only with
                                          --apply. It never deletes.

        Configuration is environment variables under Graticula__ — the store is
        Graticula__PlatformStore and the key is Graticula__SecretKey, and the server
        refuses to start without either. README.md is the quickstart.
        """;

    /// <summary>Entry point.</summary>
    public static async Task<int> Main(string[] args)
    {
        // <b>The invariant culture, pinned, because globalization is no longer invariant (ADR-210 §6).</b> The SQL Server
        // driver refuses to run without ICU, so this process loads it; what it formats and compares stays what it was
        // under invariant mode's culture, whatever the machine's own — a Turkish Windows would otherwise upper-case `i`
        // as `İ` anywhere a culture is not named.
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

        // <b>First, and before configuration, because the operator who needs this most
        // is the one whose server will not start — [D-168](../../docs/architecture-debt.md).</b>
        // This binary had four behaviours and advertised none of them: `keygen`, `migrate`,
        // `tools admincreator` and serving were discoverable only by reading `Program.cs`
        // or an ADR. The one that matters is the recovery command — a store whose last
        // administrator is gone is recovered by `tools admincreator` and by nothing else
        // ([Q-137](../../docs/open-questions.md)), so a recovery path nobody can find is a
        // recovery path that does not exist. `--help` is what a locked-out operator types.
        //
        // <b>Only these three spellings, and never an unrecognised argument.</b> Serving
        // passes the command line to ASP.NET, which has its own options; treating anything
        // unknown as a usage error would refuse to start a container over a flag this
        // method does not need to know about.
        if (args is ["--help", ..] or ["-h", ..] or ["help", ..])
        {
            Console.WriteLine(Usage);

            return 0;
        }

        // Before configuration is read, because its whole purpose is to
        // produce the value that configuration will demand. A first run should
        // not require the operator to know how to drive openssl.
        if (args is ["keygen", ..])
        {
            Console.WriteLine(Convert.ToBase64String(SecretProtector.GenerateKey()));
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "That is a 32-byte AES-256 key, base64. Set it as Graticula__SecretKey. It seals "
                + "every registered data source credential (ADR-002 §4.7), so a lost key means "
                + "every registration must be re-entered, and a leaked one means every credential "
                + "is readable from a database backup. Keep it where you keep secrets.");
            return 0;
        }

        // <b>Q-16's inventory, before configuration</b>: it reads another server's REST directory and needs
        // neither this server's store nor its key, so an operator can run it before installing anything.
        if (args is ["tools", "inventory", ..])
        {
            return await Tools.InventoryScan.RunAsync(args, Console.Out, CancellationToken.None).ConfigureAwait(false);
        }

        // <b>Q-16's second step — ADR-081</b>: a plan written from the source and the target, then applied through the
        // target's own admin API. It needs neither this process's store nor its key: it is a client of both servers.
        if (args is ["tools", "migrate", ..])
        {
            return await Tools.MigrationPlan.RunAsync(args, Console.Out, CancellationToken.None).ConfigureAwait(false);
        }

        // <b>The packages notebooks may import beside the server's own — ADR-396 §5.3.</b> It needs neither the store nor the key: it makes a
        // folder, which the machine that runs notebooks reads.
        if (args is ["notebook-packages", ..])
        {
            return await Notebooks.NotebookPackages.RunAsync(
                args, new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build(),
                Console.Out, CancellationToken.None).ConfigureAwait(false);
        }

        // <b>A machine for notebooks that is given this product's address and nothing of its — ADR-397.</b> It is a client of the server: it
        // has no store to read, no key to hold and nothing to answer.
        if ((args.Length == 0 || args[0].StartsWith('-')) && Notebooks.Remote.NotebookAgent.IsOne(
            new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().AddCommandLine(args).Build()))
        {
            return await Notebooks.Remote.NotebookAgent.RunAsync(args, Console.Error).ConfigureAwait(false);
        }

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        HostSettings settings;
        MachineRole role;
        Graticula.Host.Geocoding.GeocoderSettings? geocoding;
        Graticula.Host.Routing.RoutingSettings? routing;
        Graticula.Host.Geocoding.LocatorSettings locators;
        Graticula.Host.Pki.ClientCertificateSettings clientCertificates;
        Graticula.Host.Iwa.WindowsSignIn windows;

        // <b>The refusal is written carefully and then thrown away — [D-171](../../docs/architecture-debt.md).</b>
        // `HostSettings.Read` says exactly what is missing, where to set it, and that the
        // former name still works. Unhandled, it reaches the operator as
        // `Unhandled exception. System.InvalidOperationException` with a stack trace and a
        // signal — measured in the container as **exit 139**. `compose.yaml` restarts the
        // server `on-failure:5`, bounded on purpose because an unbounded policy *turns a
        // correct, well-explained refusal into a crash loop*: so the operator gets the
        // explanation five times, as a stack trace, and that file's design goal is defeated
        // by exactly the shape it was written around. Its own comment promises the other
        // thing — *the server refuses to start without it and says so clearly, which is the
        // better place for the error anyway*.
        //
        // <b>Only this call, and only this exception.</b> A blanket handler here would turn
        // every startup bug into a tidy message and hide it; what is caught is the one type
        // `Read` raises deliberately, around the one call that raises it.
        try
        {
            settings = HostSettings.Read(builder.Configuration);

            // ADR-396: what this machine of a site is for.
            role = MachineRoles.Read(builder.Configuration);

            // ADR-319 §5.3: the newest timeline this node has seen of a primary-and-standby store, remembered across a
            // restart, before any pool opens a connection.
            if (StoreHosts.IsMultiHost(settings.PlatformStore))
            {
                StoreEpoch.Load(Path.Combine(settings.StatePath, "store-epoch.json"));

                // D-496: and the site's, in the shared server directories, so a node that has never run starts knowing
                // the newest timeline any node of the site has seen -- without asking the store, which may be the old
                // primary come back.
                if (settings.ServerDirectories is { } shared)
                {
                    StoreEpoch.LoadShared(Path.Combine(shared, "store-epoch.json"));
                }
            }

            // ADR-258: a GeocodeServer over a Photon the operator runs, only when one is configured.
            geocoding = Graticula.Host.Geocoding.GeocoderSettings.Read(builder.Configuration);

            // ADR-323: an NAServer over a Valhalla the operator runs, only when one is configured.
            routing = Graticula.Host.Routing.RoutingSettings.Read(builder.Configuration);
            // ADR-326: point-address locators, always available; their bounds are configuration.
            locators = Graticula.Host.Geocoding.LocatorSettings.Read(builder.Configuration);

            // ADR-315: client certificates, read once; a setting that cannot work refuses to start, as TrustedProxies does.
            clientCertificates = Graticula.Host.Pki.ClientCertificateSettings.Read(
                builder.Configuration, settings.RequireHttps, settings.TrustedProxies);

            // ADR-316: Windows sign-in, off unless turned on.
            windows = Graticula.Host.Iwa.WindowsSignIn.Read(builder.Configuration);
        }
        catch (InvalidOperationException misconfigured)
        {
            Console.Error.WriteLine(misconfigured.Message);

            // 78 is `EX_CONFIG` from `sysexits.h`, which is what an init system and a
            // human both read as *this is your configuration, not my crash*. Distinct
            // from 1, which serving already uses for a failed handshake.
            //
            // <b>ADR-318 §5.3: said on the port too, and the process stays up until it is stopped</b>, so compose's
            // `unless-stopped` has no exit to loop on. 78 is still what it exits with when it is stopped, and when
            // there is nothing to listen with at all.
            //
            // <b>Serving only — a command exits.</b> `migrate`, `store promote`, `backup` and `restore` are run by a
            // person or a script that waits for them, and none of them is restarted by compose; held on the port, a
            // `migrate --apply` with a bad setting never returned (found 2026-12-08: a fixture script waited ten
            // minutes for one). ADR-318 §5.3 is about the server a restart policy watches, not about these.
            if (IsCommand(args))
            {
                return 78;
            }

            return await RefuseConfigurationAsync(builder.Configuration, misconfigured.Message).ConfigureAwait(false);
        }

        ConfigureKestrel(builder, settings, clientCertificates);

        // ADR-316: the Negotiate handler, registered only when Windows sign-in is turned on.
        windows.Register(builder.Services);

        // ADR-315: what reads, checks and maps a client certificate, for the sign-in route and for Kestrel's handshake.
        builder.Services.AddSingleton(clientCertificates);
        builder.Services.AddSingleton(services => new Graticula.Host.Pki.ClientCertificates(
            clientCertificates, settings.TrustedProxies,
            services.GetRequiredService<ILogger<Graticula.Host.Pki.ClientCertificates>>()));

        // D-486: the authorities set from the admin API, read at start and every RefreshSeconds, so each node follows a
        // change without a restart.
        builder.Services.AddHostedService(services => new ClientCertificateAuthorityRefresh(
            services.GetRequiredService<Graticula.Host.Pki.ClientCertificates>(), services,
            TimeSpan.FromSeconds(clientCertificates.RefreshSeconds),
            services.GetRequiredService<ILogger<ClientCertificateAuthorityRefresh>>()));

        // <b>Registered so a handler can be given it rather than reaching for
        // configuration again.</b> Added with Q-113's response ceiling: the query
        // handler needs one number from here, and re-reading `IConfiguration` inside
        // a request would mean two places that could disagree about what the setting
        // is — which is the shape of every stale-value fault in this repository's
        // register.
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(BackupsFor(builder.Configuration, settings));

        // <b>ADR-258: registered only when configured</b>, so a deployment without a geocoder resolves no settings,
        // maps no route and lists no service — absent, not broken.
        if (geocoding is not null)
        {
            builder.Services.AddSingleton(geocoding);
            builder.Services.AddSingleton<Graticula.Geocoding.IGeocoder>(
                new Graticula.Host.Geocoding.PhotonGeocoder(geocoding));
        }

        // ADR-323: the same rule — registered only when configured, absent rather than broken otherwise.
        if (routing is not null)
        {
            builder.Services.AddSingleton(routing);
            builder.Services.AddSingleton<Graticula.Network.IRouteEngine>(new Graticula.Host.Routing.ValhallaRouteEngine(routing));
        }

        // ADR-326: each locator's index on this node, built from its layer.
        // D-525: each index is also kept on this node's disk, under StatePath, so a restart reads it instead of building it.
        builder.Services.AddSingleton(locators.IndexDirectory is null && locators.Persist
            ? locators with { IndexDirectory = System.IO.Path.Combine(settings.StatePath, "locators") }
            : locators);
        builder.Services.AddSingleton<Graticula.Host.Geocoding.LocatorIndexes>();
        builder.Services.AddHostedService<BackupScheduler>();

        // ADR-317: validate and restore through the admin API, and the gate a restore closes on every node.
        builder.Services.AddSingleton<RestoreGate>();
        builder.Services.AddSingleton(services => new BackupOperations(
            services.GetRequiredService<Backups>(),
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<RestoreGate>(),
            services.GetRequiredService<ILogger<BackupOperations>>(),
            services.GetRequiredService<SiteNode>(),
            services.GetRequiredService<SiteSingletons>(),
            services.GetRequiredService<SiteAnnouncements>()));

        // ADR-013 condition 2, owner decision 2026-10-13: small attachments are read whole and their connection given
        // back before a slow client is written to, within a bound on what is held at once.
        builder.Services.AddSingleton(new AttachmentBuffer(settings.AttachmentBufferBytes, settings.AttachmentBufferTotalBytes));

        builder.Services.AddSingleton(_ => new SecretProtector(
            settings.SecretKeyVersion, Convert.FromBase64String(settings.SecretKeyBase64)));

        // ADR-346: Studio's assistant reaches a provider through this; tests put a stand-in in its place.
        builder.Services.AddSingleton<Graticula.Host.Assistant.IAssistantModels, Graticula.Host.Assistant.AssistantModels>();

        /*
          <b>Default pool settings, and a twenty-second `ConnectionIdleLifetime` was tried here
          and taken out again.</b> [D-110](../../docs/architecture-debt.md): the background
          workers now back off to thirty seconds when idle, and the thought was that a lifetime
          under the poll would let the pool reach zero. Measured, it did not — two backends,
          idle 13.4 s, in the same place as before. The poll returns the connection and takes it
          again inside the window the pruner needs, so the floor moves from *held for ever* to
          *churned*, which is not what the number was added for.

          <b>So it is not here, because a setting that does not do what it was added for is
          worse than the default.</b> What the measurement says is that the remaining floor is
          the pollers sharing this pool at all, and the repayable form is their own — recorded
          in the row rather than guessed at here.
        */
        // <b>The pool names itself, like the pollers' one does — [D-166](../../docs/architecture-debt.md).</b>
        // `pg_stat_activity.application_name` is the only place a DBA holding a lock, or a
        // developer wondering why their tests time out, can tell this server's connections
        // from anything else on the same database. The jobs pool has been named since it was
        // split out; the pool every request uses was not, so *is a Graticula server holding
        // this database* was a question nobody could answer from the database.
        builder.Services.AddSingleton(_ =>
            // ADR-319 §5.2: a store that names a primary and a standby is reached through StoreHosts, here and at every pool below.
            StoreHosts.Build(new NpgsqlDataSourceBuilder(
                new NpgsqlConnectionStringBuilder(settings.PlatformStore)
                {
                    ApplicationName = PoolNames.Of(PoolNames.Request),

                    /*
                      <b>Bounded, and [D-196](../../docs/architecture-debt.md) is why.</b>
                      This pool had no ceiling, so Npgsql's default of 100 applied and it
                      reached it: measured 2026-08-27 at **129 connections** during the
                      admission-control test, 100 of them here, against a stock PostgreSQL's
                      97 usable. The database then refuses everybody with `53300: sorry, too
                      many clients already`, the source breaker opens, and unrelated requests
                      answer 503 for ten seconds — eighteen times in one CI run.

                      <b>Twenty-four, from the measurement rather than from taste.</b> The
                      catalogue lookup this pool serves is 2.16 ms warm and 3.30 ms at
                      concurrency 32 ([D-30](../../docs/architecture-debt.md)), and the
                      server's measured peak is 942 requests a second — so the concurrent
                      demand on it is about **three** connections. Twenty-four is eight times
                      what has ever been needed, and it leaves the arithmetic inside a
                      database nobody has configured: 24 here + 64 for
                      [ADR-046](../../docs/adr/ADR-046-admission-control-bounds-the-queue-not-the-wait.md)'s
                      worker budget + 2 for the job pool = **90 of 97** — 91 since
                      2026-09-11, with the grant listener's one held connection (D-249).

                      <b>A ceiling converts the wrong failure into the right one.</b> Without
                      it, a burst takes the database out for every caller including the ones
                      that touch no data source. With it, the twenty-fifth concurrent request
                      waits for a store connection — which is a queue, and ADR-046's whole
                      argument is that a queue is the thing to bound. The startup check says
                      whether the sum fits, so a deployment that raises the budget is told
                      rather than left to find out under load.
                    */
                    MaxPoolSize = PlatformStorePool,
                }.ConnectionString))
                .RoutedByTenant());

        builder.Services.AddSingleton(services => new PostgresLayerCatalog(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<SecretProtector>()));

        // <b>Q-95: the catalogue, plus the last answer it gave.</b> The serving
        // path resolves services through this rather than through the catalogue
        // directly, so that a platform-store outage degrades to public-only
        // serving instead of stopping the server. While the store answers,
        // every request still reads it and nothing about the healthy path
        // changes — see CatalogFallback.
        // <b>ADR-007 §4.8's N3, the last of that section's four requirements to land.</b>
        // One per worker, because the state it holds is *which source failed a moment ago*
        // and that is a fact about this process's view of the world. Registered here
        // rather than beside the connection pools because its first two consumers are the
        // two that read the platform store — D-131's eight seconds were four of each.
        builder.Services.AddSingleton(services => new SourceBreaker(
            services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()));

        // <b>Beside the breaker, because they are the same kind of thing.</b> Both hold a set of
        // sources this process is refusing and both end by themselves; one is a reaction to a
        // failure and the other is an instruction from an operator — ADR-059. Node-local for the
        // same reason the breaker is: it is about this process's connections.
        builder.Services.AddSingleton<SourceQuiesce>();

        builder.Services.AddSingleton(services => new CatalogFallback(
            services.GetRequiredService<PostgresLayerCatalog>(),
            services.GetRequiredService<TimeProvider>(),
            settings.CatalogFallbackWindow,
            services.GetRequiredService<SourceBreaker>()));

        // <b>Read once at startup.</b> The directory listing is the set of font
        // stacks and it cannot change while the process runs, so scanning it per
        // request would be work in exchange for nothing.
        builder.Services.AddSingleton(_ => new GlyphStore(GlyphStore.BesideThisOne()));

        // ADR-071: kept under the state directory, beside the other things this node keeps.
        builder.Services.AddSingleton(new ServiceThumbnails(
            System.IO.Path.Combine(settings.StatePath, "thumbnails")));
        builder.Services.AddSingleton<ThumbnailWarmer>();
        builder.Services.AddHostedService(services => services.GetRequiredService<ThumbnailWarmer>());

        // Where a ranged layer's map opens, found at start rather than on the first ask (InitialExtentWarmer).
        builder.Services.AddHostedService<InitialExtentWarmer>();

        // Registered layers published before ADR-217 from a versioned or archived geodatabase class, named once at start.
        builder.Services.AddHostedService<GeodatabaseClassScan>();

        // The services an administrator pinned, kept warm (ADR-218).
        builder.Services.AddSingleton(services => new PinnedServices(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<PostgresLayerCatalog>(),
            services.GetRequiredService<ServiceContexts>(),
            services.GetRequiredService<TimeProvider>(),
            settings.PinnedServiceLimit,
            services.GetRequiredService<ILogger<PinnedServices>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<PinnedServices>());

        // <b>The rasteriser, behind its port, and this is the only line that names
        // the adapter.</b> ADR-041 §5.1: everything that draws asks for
        // IMapCanvasFactory and receives whatever is registered here, so replacing
        // the implementation is this line and nothing else. A singleton because the
        // factory holds nothing; the canvases it makes are per request and disposed.
        builder.Services.AddSingleton<Graticula.Coverages.IPictureShrinker, Graticula.Render.Skia.SkiaPictureShrinker>();
        builder.Services.AddSingleton<IMapCanvasFactory>(
            _ => new Graticula.Render.Skia.SkiaMapCanvasFactory());

        // <b>The geodatabase reader, and the loop that uses it.</b> Registered even when the executable
        // is absent: `Available` is the question every caller asks, and a missing registration would
        // turn a deployment that did not ship it into a startup failure rather than a server that
        // refuses one kind of upload with a sentence. ADR-037 §5a, ADR-034 §5j.
        builder.Services.AddSingleton(services => new GeodatabaseReader(
            GeodatabaseReader.ExecutableBesideThisOne(),
            services.GetRequiredService<ILogger<GeodatabaseReader>>()));

        builder.Services.AddSingleton<ImportScratch>();
        // <b>One signal, shared by whoever enqueues and whoever waits.</b> D-110: the
        // workers back off to half a minute when idle so the platform-store pool can
        // finally prune, and this is what keeps that from costing latency for work this
        // node was asked to do.
        builder.Services.AddSingleton<JobSignal>();

        /*
          <b>Given the pollers' own job store, which is the whole of D-110's remaining half.</b>
          Everything else about these two is resolved the way it always was;
          `ActivatorUtilities` fills the rest of the constructor from the container and takes the
          one argument that is passed explicitly. The alternative was an attribute on the
          constructor parameter, which would put the pool's key in two files and make a worker
          know the name of a pool.

          <b>The request path keeps the shared store.</b> Enqueuing a job happens inside a request
          that already holds the shared pool's connection for its other work, and moving it onto a
          pool sized for two pollers would put every operator's upload behind them.
        */
        builder.Services.AddHostedService(services =>
            ActivatorUtilities.CreateInstance<GeodatabaseInspector>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        builder.Services.AddHostedService(services =>
            ActivatorUtilities.CreateInstance<GeodatabaseImporter>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        builder.Services.AddSingleton<TileSingleFlight>();

        /*
          <b>The tile seeder — ADR-093 — a third poller beside the two above, on the same pool.</b>
          Registered as itself as well as a hosted service, because the cancel route asks it to stop
          a seed it is running on this node (`TileSeeder.Stop`); the store has already said
          `cancelled`, and this makes the stop immediate rather than at the next checkpoint.

          <b>Its progress is written through the shared store, not the pollers'.</b> The pollers'
          pool is sized one connection per job kind for the claim (D-110); a seed's checkpoints
          every two seconds beside its own lease renewal would queue behind the claims of the
          other two kinds on a pool that small.
        */
        builder.Services.AddSingleton<Graticula.Platform.Jobs.ITileSeedStore>(services =>
            new PostgresTileSeedStore(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton(services =>
            ActivatorUtilities.CreateInstance<TileSeeder>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        builder.Services.AddHostedService(services => services.GetRequiredService<TileSeeder>());

        /*
          <b>The tile exporter — ADR-098 — a fourth poller on the same pool</b>, registered as itself for the reason the
          seeder is: the delete route stops an export this node is running (`TileExporter.Stop`) and deletes its files
          (`TileExporter.DeleteFiles`). Its checkpoints go through the shared store, as the seeder's do.
        */
        builder.Services.AddSingleton<Graticula.Platform.Jobs.ITileExportStore>(services =>
            new PostgresTileExportStore(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton(services =>
            ActivatorUtilities.CreateInstance<TileExporter>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        builder.Services.AddHostedService(services => services.GetRequiredService<TileExporter>());

        /*
          <b>The feature exporter — ADR-106 — a fifth poller on the same pool</b>, as its own worker so a long tile
          package does not queue a small CSV. Registered as itself for the tile exporter's reason: the delete route
          stops an export this node is running (`FeatureExporter.Stop`) and deletes its files. Its store shares the
          tile exports' budget and advisory lock, so the two kinds count against one disk.
        */
        builder.Services.AddSingleton<Graticula.Platform.Jobs.IFeatureExportStore>(services =>
            new PostgresFeatureExportStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-288: whether a service is sync-enabled, its registered replicas, and the replica jobs of this process.
        // The writer is Graticula.Offline.Sqlite's (ADR-288 §6); the replica routes still resolve it where they use it
        // and answer 501 if a build leaves it out.
        builder.Services.AddSingleton<Graticula.Api.ArcGis.Offline.IMobileGeodatabaseWriter>(
            new Graticula.Offline.Sqlite.SqliteMobileGeodatabaseWriter());

        // ADR-288 condition 7: a client's upload is read in a child process, Graticula.Offline.Reader, and never here —
        // ADR-009 §2.2's line for an untrusted file parsed by native code. Writing stays above, in this process.
        builder.Services.AddSingleton(_ => new OfflineUploadReader(OfflineUploadReader.ExecutableBesideThisOne()));
        builder.Services.AddSingleton<Graticula.Api.ArcGis.Offline.IOfflineDeltaReader>(
            services => services.GetRequiredService<OfflineUploadReader>());

        // ADR-302: a feature report laid out as a PDF in a child process, Graticula.Report.Pdf, never here.
        builder.Services.AddSingleton<Graticula.Host.Forms.Reports.IReportPdf>(
            _ => new Graticula.Host.Forms.Reports.ReportPdfConverter(Graticula.Host.Forms.Reports.ReportPdfConverter.ExecutableBesideThisOne()));
        builder.Services.AddSingleton<IOfflineSyncStore>(services =>
            new PostgresOfflineSyncStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton(services => new ReplicaJobs(
            System.IO.Path.Combine(services.GetRequiredService<HostSettings>().TileExportDirectory, "replicas"),
            services.GetRequiredService<TimeProvider>()));

        // ADR-288 §11a: preplanned map areas, their packages, and the files those packages are.
        builder.Services.AddSingleton<IMapAreaStore>(services =>
            new PostgresMapAreaStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton(services => new MapAreaPackageFiles(services.GetRequiredService<HostSettings>().ServerDirectoryRoot));

        builder.Services.AddSingleton(services =>
            ActivatorUtilities.CreateInstance<FeatureExporter>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        builder.Services.AddHostedService(services => services.GetRequiredService<FeatureExporter>());

        // <b>The Spatial Analysis Service's runner — ADR-222 — a sixth poller on the same pool</b>, one run at a time per
        // server, in the datastore.
        builder.Services.AddSingleton<Graticula.Platform.Jobs.IAnalysisStore>(services =>
            new PostgresAnalysisStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-325 §5.12: the image services the portal has promised to GenerateRaster, held in memory.
        builder.Services.AddSingleton(services => new RasterOutputReservations(TimeProvider.System));

        builder.Services.AddHostedService(services =>
            ActivatorUtilities.CreateInstance<AnalysisRunner>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        // <b>Users' Python toolboxes — ADR-223 — and a seventh poller</b>: the toolbox store, the settings a run is fenced
        // and limited by, and the runner, one run at a time per server, each a process of its own.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IToolboxStore>(services =>
            new PostgresToolboxStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-322: network analysis services, and the graphs built from their layers, kept in memory.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.INetworkServiceStore>(services =>
            new PostgresNetworkServiceStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-369: the versions of branch-versioned services, and their locks.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IBranchVersionStore>(services =>
            new PostgresBranchVersionStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-370: utility and trace networks of hosted services, and their graphs, kept in memory.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IUtilityNetworkStore>(services =>
            new PostgresUtilityNetworkStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Graticula.Host.Network.UtilityNetworks>();
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IParcelFabricStore>(services =>
            new PostgresParcelFabricStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Graticula.Host.Network.SheetWriter>();
        builder.Services.AddSingleton<Graticula.Host.Network.ParcelFabrics>();
        // ADR-378: linear referencing systems of hosted services.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.ILrsStore>(services =>
            new PostgresLrsStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Graticula.Host.Network.LinearReferencing>();
        builder.Services.AddSingleton<Graticula.Host.Network.NetworkGraphs>();
        builder.Services.AddSingleton(services => ToolSettings.From(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddHostedService(services =>
            ActivatorUtilities.CreateInstance<ToolRunner>(
                services,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        // ADR-395: the raster functions registered here, and the processes they run in.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IRasterFunctionStore>(services =>
            new PostgresRasterFunctionStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<RasterFunctions.RasterFunctionProcesses>();
        builder.Services.AddSingleton<RasterFunctions.CustomRasterRegistry>();

        // ADR-385: notebooks, each one's process held by a job; its cells and what they answered are in the store.
        builder.Services.AddSingleton(services => Notebooks.NotebookSettings.From(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton<Graticula.Platform.Catalog.INotebookStore>(services =>
            new PostgresNotebookStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Notebooks.NotebookOwn>();
        builder.Services.AddSingleton<Notebooks.Remote.NotebookLinks>();  // ADR-397: the machines that joined by address
        builder.Services.AddSingleton(services => new Notebooks.NotebookMachines(
            role, services.GetRequiredService<Notebooks.NotebookOwn>(), services.GetRequiredService<ToolSettings>(),
            services.GetRequiredService<NpgsqlDataSource>(), services.GetRequiredService<Notebooks.Remote.NotebookLinks>()));
        builder.Services.AddHostedService(services =>
            ActivatorUtilities.CreateInstance<Notebooks.NotebookRunner>(
                services,
                role,
                services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));

        // ADR-388: the entities and relationships of knowledge graphs.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.Knowledge.IKnowledgeStore>(services =>
            new PostgresKnowledgeStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-387: the jobs of workflows, and what they ask of the server.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IWorkflowStore>(services =>
            new Notifications.NotifyingWorkflowStore(
                new PostgresWorkflowStore(services.GetRequiredService<NpgsqlDataSource>()), services.GetRequiredService<Notifications.Notifier>()));
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<Workflows.WorkflowRunner>(
            services, new Notifications.NotifyingWorkflowStore(
                new PostgresWorkflowStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool)), services.GetRequiredService<Notifications.Notifier>())));
        builder.Services.AddHostedService(services => services.GetRequiredService<Workflows.WorkflowRunner>());

        // ADR-403: data quality checks, run on the pool of what works in the background.
        builder.Services.AddSingleton(services => new Quality.QualityStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<Quality.QualityRunner>(
            services, new Quality.QualityStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool))));
        builder.Services.AddHostedService(services => services.GetRequiredService<Quality.QualityRunner>());

        builder.Services.AddSingleton(services => new GroundTiles(TimeProvider.System, services.GetRequiredService<ILogger<GroundTiles>>()));

        // ADR-404: scheduled reports, made on the same pool and laid out on pages.
        builder.Services.AddSingleton<Graticula.Reports.IPagedCanvasFactory, Graticula.Render.Skia.SkiaPagedCanvasFactory>();
        builder.Services.AddSingleton(services => new Reports.ReportStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<Reports.ReportRunner>(
            services, new Reports.ReportStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool))));
        builder.Services.AddHostedService(services => services.GetRequiredService<Reports.ReportRunner>());

        // ADR-383: a group's content, packed into a file and unpacked from one. The portal's endpoints run a small one themselves.
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<GroupPackages>(
            services, services.GetRequiredKeyedService<Graticula.Platform.Jobs.IJobStore>(JobPool)));
        builder.Services.AddHostedService(services => services.GetRequiredService<GroupPackages>());

        // <b>Q-141's datum caution, aimed at the operator.</b> A singleton because
        // *said once* is a property of the server rather than of a request, and it is
        // read back by `/admin/health`.
        builder.Services.AddSingleton<DatumShiftNotices>();
        builder.Services.AddSingleton<UnindexedLayerNotices>();
        builder.Services.AddSingleton<DenseTileNotices>();

        // ADR-010 §5.1a: how many answers each service has had stale, for its cache read-back.
        builder.Services.AddSingleton<StaleTileNotices>();

        // D-237: the datastore's size, held for a minute because Operations samples every five
        // seconds and the answer moves when somebody uploads.
        builder.Services.AddSingleton<DatastoreUsageHold>();

        // <b>ADR-007 §4.8's connection cap, which the ADR has required since 2026-08-12.</b>
        // Registered before `LayerConnections` because that is what consumes it: every read path
        // gets its source from there, so one wrapper bounds them all. Q-04 has the numbers.
        // ADR-046 at the platform store: as many permits as its pool has connections (D-196), the same queue per permit.
        builder.Services.AddSingleton(new StoreGate(PlatformStorePool, settings.QueueWaitersPerPermit));

        builder.Services.AddSingleton(new ConnectionBudget(
            settings.ConnectionBudget,
            settings.PerSourceConcurrency,
            wait: null,
            waitersPerPermit: settings.QueueWaitersPerPermit,
            // ADR-204 condition 6: the managed datastore is every organisation's, so each holds a share of it.
            sharedByOrganisations: SameDatabaseAs(DatastoreConnection(settings.PlatformStore))));

        // <b>The GeoParquet folders, ADR-066.</b> Before `LayerConnections`, which reads layers on
        // them, and the probe, which lists their files. With no root configured every folder is
        // refused by name and nothing is opened.
        //
        // <b>And every remote connection through the egress proxy — ADR-067 condition 2</b> — unless the deployment
        // allows private addresses, which is the one thing the proxy exists to refuse.
        EgressProxy? egress = settings.RemoteDataAllowPrivate ? null : new EgressProxy();

        GeoParquetSources duckDbSources = new(
            settings.GeoParquetRoot, settings.GeoParquetMemoryLimit, settings.GeoParquetThreads,
            settings.DuckDbExtensions, settings.RemoteDataAllowPrivate,
            settings.MotherDuck ? System.IO.Path.Combine(settings.StatePath, "duckdb-extensions") : null,
            egress?.Address);

        builder.Services.AddSingleton(duckDbSources);

        if (egress is not null)
        {
            builder.Services.AddSingleton(egress);
        }

        builder.Services.AddSingleton<LayerConnections>();

        builder.Services.AddSingleton(services =>
            new PostgresRelationshipCatalog(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton(services =>
            new PostgresSystemServices(services.GetRequiredService<NpgsqlDataSource>()));

        // <b>Raised so our own cap is the one that fires.</b> The default form
        // value limit is 4 MB, which is well under the 500,000 vertices
        // GeometryServer documents as its bound — so a request inside the
        // documented limit was refused by the framework, as a 500 that told the
        // caller the server had failed. A limit nobody documented, producing an
        // error that blames the wrong party, ahead of the limit that was
        // designed and explained.
        //
        // 48 MB is roughly four times the JSON a 500,000-vertex request weighs.
        // It is the outer bound; the vertex cap is the semantic one, and this
        // exists so that cap is reached.
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
        {
            options.ValueLengthLimit = 48 * 1024 * 1024;
            options.MultipartBodyLengthLimit = 48 * 1024 * 1024;
            options.ValueCountLimit = 4096;

            // The hosted-data upload is the one multipart surface, and its own
            // cap is stated in HostedDataEndpoints. This is the outer bound so a
            // body larger than that is refused by the framework before it is
            // buffered rather than after.
            options.MultipartBodyLengthLimit = settings.UploadMaximumBytes;
        });

        /*
          <b>Brotli preferred, gzip the fallback — ADR-068.</b> Every browser this server's
          clients run has shipped brotli support since 2018; gzip stays registered for the one
          caller that does not send `Accept-Encoding: br`, which `ResponseCompressionProvider`
          negotiates from the request rather than this list picking one.

          <b>`EnableForHttps = true`, and the allowlist is enforced by which requests reach this
          middleware at all rather than by a per-request feature on the ones that do.</b>
          `IHttpsCompressionFeature` was tried first and measured wrong in both directions — see
          `ResponseCompressionPolicy.IsAllowed`'s own remarks — so the branch this server takes
          is `UseWhen`, registered where the pipeline is built, and `EnableForHttps` here only
          has to be true because every request that reaches this configuration already passed
          the allowlist.

          <b>The MIME types and the paths are both named in `ResponseCompressionPolicy`</b>, because
          that is where the measurement and the BREACH reasoning are written down, and a reader
          asking *what does this compress* should find one place rather than piece it together from
          two.
        */
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionPolicy.MimeTypes;
        });

        // <b>`Fastest`, and the measurement is in `ResponseCompressionPolicy`'s own remarks.</b>
        // `SmallestSize` bought a fraction of a ratio point over `Fastest` on a 633 KB capture and
        // cost 12.6 seconds on a 7.7 MB one — a query response is not a file compressed once and
        // served forever, it is compressed on every request.
        builder.Services.Configure<BrotliCompressionProviderOptions>(
            options => options.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(
            options => options.Level = CompressionLevel.Fastest);

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ServerState>();
        builder.Services.AddSingleton<IPasswordHasher>(_ => new Argon2idPasswordHasher());

        builder.Services.AddSingleton<IIdentityStore>(services =>
            new PostgresIdentityStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-076: registered apps, codes and refresh tokens, in the platform store beside sessions.
        builder.Services.AddSingleton<IOAuthStore>(services =>
            new PostgresOAuthStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-079: saved web maps, the first item with no service behind it.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IWebMapStore>(services =>
            new PostgresWebMapStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-188: documents, the first item whose content this server neither made nor understands.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IDocumentStore>(services =>
            new PostgresDocumentStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-264: the files any item keeps beside itself, as Portal's item resources.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IItemResourceStore>(services =>
            new PostgresItemResourceStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-321 §5.7, D-504: the files a member keeps for the apps they use, as Portal's user app resources.
        builder.Services.AddSingleton<Graticula.Platform.Identity.IUserResourceStore>(services =>
            new PostgresUserResourceStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-267: an item's metadata document and the comments members leave on it.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IItemMetadataStore>(services =>
            new PostgresItemMetadataStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IItemCommentStore>(services =>
            new PostgresItemCommentStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-135: what each service answers, counted in memory and written once a minute.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IServiceUsageStore>(services =>
            new PostgresServiceUsageStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<ServiceUsageCounter>();
        builder.Services.AddHostedService(services => services.GetRequiredService<ServiceUsageCounter>());

        // ADR-114: a member's content folders.
        builder.Services.AddSingleton<Graticula.Platform.Catalog.IContentFolderStore>(services =>
            new PostgresContentFolderStore(services.GetRequiredService<NpgsqlDataSource>()));

        // <b>What each role grants, read from the store — ADR-035.</b> A singleton because it holds
        // the answer between requests; registered as both the interface and the concrete type
        // because the authentication path calls `EnsureFreshAsync`, which is not on the interface:
        // freshness is this implementation's problem and the compiled one has nothing to refresh.
        builder.Services.AddSingleton(services => new PostgresRoleGrants(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<ILoggerFactory>()
                .CreateLogger<PostgresRoleGrants>(),
            services.GetRequiredService<TimeProvider>()));

        builder.Services.AddSingleton<IRoleGrants>(services =>
            services.GetRequiredService<PostgresRoleGrants>());

        builder.Services.AddSingleton<IRoleDirectory>(services =>
            new PostgresRoleDirectory(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton<IGroupDirectory>(services =>
            new PostgresGroupDirectory(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-037's job record. A singleton over the data source, like every other store here.
        builder.Services.AddSingleton<Graticula.Platform.Jobs.IJobStore>(services =>
            new PostgresJobStore(services.GetRequiredService<NpgsqlDataSource>()));

        /*
          <b>The pollers' own pool, [D-110](../../docs/architecture-debt.md)'s remaining half.</b>
          The backoff made the knocking fifteen times rarer and left the floor where it was: a
          worker claiming on the shared pool touches a connection in it, round-robin, long before
          `ConnectionIdleLifetime` can prune that connection — so the pool that serves requests
          could never reach zero on an idle server, which is exactly the state ADR-007 §4.8's
          *shrink toward a floor of zero* is written for.

          <b>Sized from `JobKind` rather than from a constant.</b> One connection per kind is what
          the row asks for, and deriving it means a third kind adds exactly one rather than adding
          however many the shared pool happens to have warm. It is a ceiling, not a reservation:
          Npgsql opens on demand, so a deployment that never imports anything holds none of them.

          <b>`application_name` so the floor can be attributed rather than inferred.</b> The
          original measurement had to read `pg_stat_activity.query` and recognise the claim
          statement to say which sessions were the pollers'; naming the pool makes the same
          question a `where` clause. `benchmarks/connection-budget` is where it is asked.

          <b>And the name carries the instance — [D-208](../../docs/architecture-debt.md).</b>
          One connection per job kind is a property of *a* server, and a name every server
          shares makes two servers' sessions indistinguishable from one server's holding twice
          its ceiling. `PollerPoolTests` reported that sum as a product defect twice in one
          afternoon. `PoolNames` says why the instance goes here and nowhere else.
        */
        builder.Services.AddKeyedSingleton(
            JobPool,
            (_, _) => StoreHosts.Build(new NpgsqlDataSourceBuilder(
                new NpgsqlConnectionStringBuilder(settings.PlatformStore)
                {
                    MaxPoolSize = Enum.GetValues<Graticula.Platform.Jobs.JobKind>().Length,
                    ApplicationName = PoolNames.Of(PoolNames.Jobs),
                }.ConnectionString)));

        builder.Services.AddKeyedSingleton<Graticula.Platform.Jobs.IJobStore>(
            JobPool,
            (services, _) => new PostgresJobStore(
                services.GetRequiredKeyedService<NpgsqlDataSource>(JobPool), 
                // ADR-397: a server whose role is to run no notebooks still takes them for a machine that joined it; its runner decides.
                kind => MachineRoles.Takes(role, kind) || kind == Graticula.Platform.Jobs.JobKind.Notebook));

        // <b>A second port over the same store, and the split is deliberate</b> — see
        // IMemberDirectory. Every request touches IIdentityStore to authenticate; only
        // admin:manageMembers touches this, so the login path has no route to member creation.
        builder.Services.AddSingleton<IMemberDirectory>(services =>
            new PostgresMemberDirectory(services.GetRequiredService<NpgsqlDataSource>()));

        // Profiles, photos and member categories (migration 90): its own port, because a member edits their own.
        builder.Services.AddSingleton<IMemberProfiles>(services =>
            new PostgresMemberProfiles(services.GetRequiredService<NpgsqlDataSource>()));

        // <b>Its own pool, not the platform store's, and the difference is the
        // search path.</b> The platform store's connection names the schema
        // holding `layer` and `principal`; PostGIS lives in `public`. Sharing
        // that pool made every spatial function undefined — the same defect
        // already fixed once for the datastore registration, arriving by a
        // second route within the hour. Registered as a keyed service so there
        // is one place that knows how to reach PostGIS and both callers use it.
        builder.Services.AddKeyedSingleton(
            DatastorePool,
            (_, _) => StoreHosts.Build(new NpgsqlDataSourceBuilder(DatastoreConnection(settings.PlatformStore))));

        // <b>The datastore's own pool is gated too, and it was not until 2026-09-09.</b> The
        // quiesce gate went into `LayerConnections.PoolFor`, which every *registered* source is
        // handed out through — and the datastore reaches PostGIS through this second pool
        // instead, which that gate never sees. Measured against a running server with the
        // datastore quiesced: `/admin/hosted/define` created a table, `/admin/hosted/import`
        // created one and filled it, and `?drop=true` dropped one. ADR-059 §5g.
        //
        // <b>The key is the same expression `EnsureDatastoreAsync` registers the row with</b>,
        // which is what makes the lookup match: a quiesce is keyed by the source's connection
        // string, the datastore's row stores this string, and if the two ever stop being the
        // same expression the gate stops firing silently. `QuiesceConformanceTests` quiesces by
        // *id* through the admin route and then asks this surface, so a divergence fails a test
        // rather than becoming a hole again.
        //
        // <b>And a permit from the datastore's share of the budget, keyed the same way — ADR-011
        // §3.6.</b> The same string is what a datastore layer's reads are budgeted under, so an
        // import and the requests reading that database draw from one pool of permits, which is
        // what §3.6 asks: *jobs and requests compete for the same database*.
        builder.Services.AddSingleton(services =>
        {
            ConnectionBudget budget = services.GetRequiredService<ConnectionBudget>();
            string datastore = DatastoreConnection(settings.PlatformStore);

            return new PostGisImporter(
                services.GetRequiredKeyedService<NpgsqlDataSource>(DatastorePool),
                RefusalWhen(services.GetRequiredService<SourceQuiesce>(), datastore),
                async cancellation => await budget.EnterOrWaitAsync(datastore, cancellation).ConfigureAwait(false));
        });

        // <b>The raster reader and the coverage catalogue, ADR-043.</b> The factory is
        // the only place the host names a raster format, which is what makes the
        // adapter's project boundary a boundary rather than a suggestion.
        builder.Services.AddSingleton<ICoverageReaderFactory, TiffCoverageReaderFactory>();
        builder.Services.AddSingleton<IPhotoReader, TiffPhotoReader>();
        builder.Services.AddSingleton<OrientedImagery.ImageStores>();
        // D-295: built in the import reader's process, which decodes the whole file, not in this one.
        builder.Services.AddSingleton<ICoveragePyramidBuilder, ReaderPyramidBuilder>();

        // ADR-148: images published without overviews — before ADR-139, or registered in place — are given them.
        builder.Services.AddSingleton<CoveragePyramids>();
        builder.Services.AddHostedService(services => services.GetRequiredService<CoveragePyramids>());

        builder.Services.AddSingleton<ICoverageCatalog>(services =>
            new PostgresCoverageCatalog(services.GetRequiredService<NpgsqlDataSource>()));

        // <b>The server's own settings, and the page size read from them — V-70, ADR-084.</b>
        builder.Services.AddSingleton<IServerSettingStore>(services =>
            new PostgresServerSettingStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-348 §6: the assistant's tokens, counted per organisation and member and month, for its monthly budget.
        builder.Services.AddSingleton<IAssistantUsageStore>(services =>
            new PostgresAssistantUsageStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-087: shared domains, in the same store.
        builder.Services.AddSingleton<IFieldDomainStore>(services =>
            new PostgresFieldDomainStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-088: sign-in through an OpenID Connect provider, and the one client that asks it.
        builder.Services.AddSingleton<IIdentityProviderStore>(services =>
            new PostgresIdentityProviderStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Graticula.Host.Oidc.OidcClient>();
        builder.Services.AddSingleton<Graticula.Host.Saml.SamlMetadata>();
        builder.Services.AddSingleton<ServerPageSize>();
        builder.Services.AddSingleton<ServerGround>();
        builder.Services.AddSingleton<BasemapGallery>();

        // ADR-094: the external origins a style may fetch from, in the same store.
        builder.Services.AddSingleton<StyleOriginList>();
        builder.Services.AddSingleton<ContentOriginList>(); // ADR-384 §5.4
        // ADR-269: each node's copy of the scene layer packages it serves.
        // ADR-274: scene layer packages above the document limit, as files in the server directories; an upload that
        // died is swept at start.
        ScenePackageFiles scenePackageFiles = new(settings.ServerDirectoryRoot);
        builder.Services.AddSingleton(scenePackageFiles);
        builder.Services.AddSingleton(new ScenePackages(settings.StatePath, scenePackageFiles));
        // ADR-282: a 3D object layer's models in other formats than glb, converted by Assimp in a process of its own.
        builder.Services.AddSingleton<Graticula.Scenes.IModelConverter, ModelConverters>();

        // <b>Behind the breaker, D-127.</b> A capabilities document needs one projection call
        // per distinct spatial reference and cannot be written without them; during an outage
        // each of those waited out a connect nothing answered, which is what a WFS document
        // costing 6.0 s and a WMS one costing 8.0 s were made of. See BreakingProjector.
        builder.Services.AddSingleton<IProjector>(services =>
            new BreakingProjector(
                new PostGisProjector(
                    services.GetRequiredKeyedService<NpgsqlDataSource>(DatastorePool)),
                services.GetRequiredService<SourceBreaker>()));

        // <b>Overlay runs in its own process, and the pool is what kills it.</b>
        // Q-97, answered by the owner: no property of the input predicts overlay
        // cost, so the bound is a deadline on a process rather than a cap on a
        // number. NetTopologySuite is referenced by that worker and by nothing
        // in this assembly, so an overlay cannot allocate a byte in this heap.
        builder.Services.AddSingleton(services => new GeometryWorkerPool(
            GeometryWorkerPool.ExecutableBesideThisOne(),
            settings.OverlayWorkers,
            services.GetRequiredService<ILoggerFactory>(),

            // <b>Both bounds come from configuration now.</b> The pool has always taken them
            // and this call has always omitted them, so the constants were the only values a
            // deployment could have — which is what the owner's question about the timeout
            // uncovered. The defaults are unchanged, so no existing deployment moves.
            settings.OverlayDeadline,
            settings.OverlayPreflightPairs,
            settings.OverlayWait,
            settings.OverlayIdle));

        builder.Services.AddSingleton<IGeometryEngine>(services =>
            services.GetRequiredService<GeometryWorkerPool>());

        builder.Services.AddSingleton<ITileCache>(services => new FileSystemTileCache(
            settings.TileCachePath,
            settings.TileCacheBudgetBytes,
            settings.TileCacheLayerBudgetBytes,
            settings.TileCacheLifetime,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            settings.TileStaleIfError));

        builder.Services.AddSingleton(services => new ServiceContexts(
            services.GetRequiredService<LayerConnections>(),
            services.GetRequiredService<TimeProvider>()));

        builder.Services.AddSingleton<IAdminCatalog>(services => new PostgresAdminCatalog(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<SecretProtector>()));

        builder.Services.AddSingleton<IDataSourceProbe>(services => new DataSourceProbes(
            new PostgresDataSourceProbe(),
            services.GetRequiredService<GeoParquetSources>()));

        // ADR-266: webhooks. The audit log raises the portal event each audited act is, after its row is written; the
        // sender claims the outbox on every node.
        // Every write of a webhook goes through this store, so it is where the edit path's memory of which services have
        // one is forgotten (ADR-266 condition 5).
        builder.Services.AddSingleton<WebhookedServices>();
        builder.Services.AddSingleton<Graticula.Platform.Webhooks.IWebhookStore>(services => new ForgettingWebhookStore(
            new PostgresWebhookStore(services.GetRequiredService<NpgsqlDataSource>()),
            services.GetRequiredService<WebhookedServices>()));
        builder.Services.AddSingleton<WebhookSignal>();
        builder.Services.AddSingleton<WebhookRaiser>();
        // <b>The sender is a poller, so it claims on a pool of its own</b> — D-110's rule, which PollerPoolTests holds: a
        // claim on the shared pool touches its connections round-robin and the request pool never shrinks to zero. Two
        // connections: the claim, and the record of what a send did.
        builder.Services.AddKeyedSingleton(
            WebhookPool,
            (_, _) => StoreHosts.Build(new NpgsqlDataSourceBuilder(
                new NpgsqlConnectionStringBuilder(settings.PlatformStore)
                {
                    MaxPoolSize = 2,
                    ApplicationName = PoolNames.Of(PoolNames.Webhooks),
                }.ConnectionString)));
        // ADR-396: a machine for notebooks leaves the site's other work to the others.
        if (role != MachineRole.Notebooks)
        {
            builder.Services.AddHostedService(services => new WebhookDeliverer(
                new PostgresWebhookStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool)),
                services.GetRequiredService<WebhookSignal>(),
                services.GetRequiredService<SecretProtector>(),
                services.GetRequiredService<IRoleGrants>(),
                services.GetRequiredService<HostSettings>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILogger<WebhookDeliverer>>()));
            // ADR-400: the mail that waits, and what members are due to be told by mail. A poller, so on the pollers' pool.
            builder.Services.AddHostedService(services =>
            {
                NpgsqlDataSource pool = services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool);
                return ActivatorUtilities.CreateInstance<Notifications.MailDeliverer>(
                    services, new Notifications.MailStore(pool, services.GetRequiredService<SecretProtector>()), new Notifications.NotificationStore(pool));
            });
        }

        // ADR-400: what members are told, and the mails of their accounts.
        builder.Services.AddSingleton<Notifications.NotificationStore>();
        builder.Services.AddSingleton<Notifications.MailStore>();
        builder.Services.AddSingleton<Notifications.Notifier>();
        builder.Services.AddSingleton<Notifications.MailRoom>();
        builder.Services.AddSingleton<Notifications.AccountMail>();
        builder.Services.AddSingleton<Notifications.IMailSender, Notifications.SmtpMailSender>();

        // ADR-341 §5.8: outermost, so a row written during an MCP tool call says so to the store and to the webhook alike.
        builder.Services.AddSingleton<Graticula.Host.Mcp.McpPipeline>();
        builder.Services.AddSingleton<IAuditLog>(services => new Graticula.Host.Mcp.McpAuditLog(new WebhookAuditLog(
            new PostgresAuditLog(services.GetRequiredService<NpgsqlDataSource>()),
            services.GetRequiredService<WebhookRaiser>())));

        /*
          <b>The request log is a singleton because it owns a queue and a background
          flusher, not because it is cheap to share.</b> A scoped one would start a thread
          per request, which is the opposite of the point.
          [ADR-045](../../docs/adr/ADR-045-the-server-keeps-a-log-you-can-ask-questions-of.md).

          <b>Registered as its concrete type as well as its port.</b> The Logs screen needs
          `Dropped` and `Waiting` to show how much the log is losing, and those are not on
          `IRequestLog` beyond the count — condition 6 asks for the drop to be visible, and
          the health of the writer is a different question from reading the log.
        */
        builder.Services.AddSingleton(services =>
            new PostgresRequestLog(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton<IRequestLog>(services =>
            services.GetRequiredService<PostgresRequestLog>());

        builder.Services.AddSingleton<IClientEventLog>(services =>
            new PostgresClientEventLog(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton<ILogReader>(services =>
            new PostgresLogReader(services.GetRequiredService<NpgsqlDataSource>()));

        builder.Services.AddSingleton(services =>
            new PostgresRequestLogHealth(services.GetRequiredService<PostgresRequestLog>()));

        // ADR-045 condition 3: the cap is enforced, not promised. LogRetention states the
        // window and says how much it swept.
        builder.Services.AddHostedService<LogRetention>();

        // ADR-352: ten minutes after start and then weekly, a random id and the version to graticula.com, unless
        // GRATICULA_TELEMETRY=off or CI is set. The one outbound request a server makes by itself; its log says so.
        builder.Services.AddHostedService<InstallationReport>();

        // ADR-382: once a day the project's public file of announcements, under the same switch; it sends nothing.
        builder.Services.AddSingleton<ProjectAnnouncements>();
        builder.Services.AddHostedService(services => services.GetRequiredService<ProjectAnnouncements>());

        // ADR-078 condition 3: a layer's history kept for so many days is pruned to them, on the datastore's pool —
        // the keyed one, whose search path reaches PostGIS and the hosted schema.
        builder.Services.AddHostedService(services => new HistoryRetention(
            services.GetRequiredKeyedService<NpgsqlDataSource>(DatastorePool),
            services.GetRequiredService<ILogger<HistoryRetention>>(),

            // ADR-207: and the histories registered layers keep in their own databases.
            async cancellation => await services.GetRequiredService<LayerConnections>().PruneRegisteredHistoryAsync(
                    await services.GetRequiredService<PostgresLayerCatalog>().ListAsync(cancellation).ConfigureAwait(false),
                    cancellation)
                .ConfigureAwait(false),
            services.GetRequiredService<SiteSingletons>()));

        // ADR-398: where people are, for whoever a view lets see it, and the hourly deletion of what is older than it is kept.
        builder.Services.AddSingleton<Field.FieldStore>();
        builder.Services.AddHostedService(services => ActivatorUtilities.CreateInstance<Field.FieldRetention>(
            services, new Field.FieldStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool))));

        // ADR-207: attachments a registered layer keeps in the datastore, for features another tool deleted.
        builder.Services.AddHostedService<AttachmentSweep>();

        // ADR-277: scene layers made again when the layer they were made from changed, where their owner asked.
        builder.Services.AddHostedService<SceneRebuilds>();

        // D-389: scene package files nothing names any more, swept hourly once per site.
        builder.Services.AddHostedService<ScenePackageFileSweep>();

        // D-407: map area package files no row names, swept hourly once per site.
        builder.Services.AddHostedService<MapAreaPackageFileSweep>();

        // D-405: map areas refreshed on the schedule they name, once per site.
        builder.Services.AddHostedService<MapAreaRefreshScheduler>();

        // ADR-372: collaborations between deployments — both sides' work, the guest's client and its schedule.
        builder.Services.AddSingleton(services => new Collaboration.CollaborationStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<Collaboration.CollaborationSignatures>();
        builder.Services.AddSingleton<Collaboration.CollaborationClient>();
        builder.Services.AddSingleton<Collaboration.CollaborationWork>();
        builder.Services.AddSingleton<Collaboration.CollaborationInvitations>();
        builder.Services.AddSingleton<Collaboration.CollaborationSync>();
        builder.Services.AddSingleton<Collaboration.CollaborationScheduler>();
        builder.Services.AddHostedService(services => services.GetRequiredService<Collaboration.CollaborationScheduler>());

        builder.Services.AddSingleton<ISetupStore>(services =>
            new PostgresSetupStore(services.GetRequiredService<NpgsqlDataSource>()));

        // <b>The anonymous caller's grants, held while the store's announcements are heard —
        // D-249, owner decision 2026-09-11.</b> The listener is the only thing that turns the cache
        // on; if it cannot connect, every anonymous request reads the store as it always did.
        builder.Services.AddSingleton<AnonymousGrants>();

        // ADR-012 phase 0 item 1: the sweeps that run once per site, each by whichever node holds its advisory lock.
        builder.Services.AddSingleton(services => new SiteSingletons(
            settings.PlatformStore,
            PoolNames.Of(PoolNames.Site),
            services.GetRequiredService<ILogger<SiteSingletons>>()));

        // ADR-012 phase 0 item 2: what one node changes in memory, the others hear and reload.
        string nodeName = SiteNode.NameOf(builder.Configuration, settings);
        builder.Services.AddSingleton(services => new SiteAnnouncements(
            services.GetRequiredService<NpgsqlDataSource>(),
            settings.PlatformStore,
            nodeName,
            services.GetRequiredService<ILogger<SiteAnnouncements>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<SiteAnnouncements>());

        // ADR-324: stream services — this node's subscribers, the relay from the site's other nodes, and the layer each
        // stream may keep its latest observations in.
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamHub>();
        builder.Services.AddHostedService(services => services.GetRequiredService<Graticula.Host.Streams.StreamHub>());
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamLatestWriter>();

        // ADR-381: what a stream does with what it receives. The runner is a poller, so it asks on the pollers' pool and writes on
        // the platform's, which carries the stream's organisation.
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamRulesStore>();
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamLayers>();
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamPipeline>();
        builder.Services.AddSingleton<Graticula.Host.Streams.StreamFeedReader>();
        builder.Services.AddHostedService(services => ActivatorUtilities.CreateInstance<Graticula.Host.Streams.StreamRunner>(
            services, new Graticula.Host.Streams.StreamRulesStore(services.GetRequiredKeyedService<NpgsqlDataSource>(WebhookPool)),
            services.GetRequiredService<Graticula.Host.Streams.StreamRulesStore>()));

        // ADR-012 phase 2: what one request leaves for the next is kept where every node of a site reads it; nowhere on a
        // node of its own.
        SiteHandoff.Root = settings.ServerDirectories is { } sharedDirectories
            ? System.IO.Path.Combine(sharedDirectories, "handoff")
            : null;

        // ADR-012 phase 0 items 4–6 and 11: this process as one machine of a site.
        builder.Services.AddSingleton(services => new SiteNode(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<SiteSingletons>(),
            settings,
            builder.Configuration,
            services.GetRequiredService<ILogger<SiteNode>>(),
            services.GetRequiredService<PinnedServices>(),
            services.GetRequiredService<ServerLogBuffer>(),
            services.GetRequiredService<IHostApplicationLifetime>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<SiteNode>());

        // ADR-319: the platform store's primary and standby, watched; inactive where the store names one host.
        builder.Services.AddSingleton(services => new StoreFailover(
            services.GetRequiredService<NpgsqlDataSource>(),
            services.GetRequiredService<SiteNode>(),
            settings,
            builder.Configuration,
            services.GetRequiredService<ILogger<StoreFailover>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<StoreFailover>());

        builder.Services.AddHostedService(services => new GrantsListening(
            new PostgresGrantsListener(
                StoreHosts.ForConnection(new NpgsqlConnectionStringBuilder(settings.PlatformStore)
                {
                    ApplicationName = PoolNames.Of(PoolNames.Grants),
                }.ConnectionString),
                services.GetRequiredService<AnonymousGrants>(),
                services.GetRequiredService<ILoggerFactory>()
                    .CreateLogger<PostgresGrantsListener>())));

        builder.Services.AddSingleton(services => new Authentication(
            services.GetRequiredService<IIdentityStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<IRoleGrants>(),
            services.GetRequiredService<SourceBreaker>(),
            services.GetRequiredService<AnonymousGrants>(),
            services.GetRequiredService<BasicCredentials>(),
            services.GetRequiredService<IApiKeyStore>(),

            // ADR-315 §5.5a: only where this server receives certificates at all.
            clientCertificates.Enabled
                ? new Graticula.Host.Pki.CertificatePrincipals(
                    services.GetRequiredService<Graticula.Host.Pki.ClientCertificates>(),
                    services.GetRequiredService<IIdentityProviderStore>(),
                    services.GetRequiredService<TimeProvider>(),
                    services.GetRequiredService<ILogger<Graticula.Host.Pki.CertificatePrincipals>>())
                : null));

        // ADR-203: the recycle bin — deleted items kept whole with their ids until they expire.
        builder.Services.AddSingleton<IRecycleBin>(services =>
            new PostgresRecycleBin(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<RecycleBinService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RecycleBinService>());

        // ADR-202: terms of use, content categories and favourites, and what the portal's documents say of them.
        builder.Services.AddSingleton<IItemAnnotationStore>(services =>
            new PostgresItemAnnotationStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<ItemAnnotations>();
        builder.Services.AddHostedService(services => services.GetRequiredService<ItemAnnotations>());

        // ADR-200: service accounts and their API keys.
        builder.Services.AddSingleton<IApiKeyStore>(services =>
            new PostgresApiKeyStore(services.GetRequiredService<NpgsqlDataSource>()));

        // ADR-178: HTTP Basic on the OGC faces, over HTTPS, through the same sign-in as /rest/auth/login.
        builder.Services.AddSingleton(services => new BasicCredentials(
            services.GetRequiredService<LoginService>(),
            services.GetRequiredService<TimeProvider>()));

        // ADR-089: a name with no password here is asked of the configured directories, inside this one service.
        builder.Services.AddSingleton<Graticula.Host.Ldap.LdapDirectory>();

        builder.Services.AddSingleton(services => new LoginService(
            services.GetRequiredService<IIdentityStore>(),
            services.GetRequiredService<IPasswordHasher>(),
            LoginThrottle.Default,
            settings.SessionLifetime,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<Graticula.Host.Ldap.LdapDirectory>(),
            services.GetRequiredService<SecondFactors>(),
            services.GetRequiredService<SecondFactorPolicy>()));

        // ADR-201 condition 2: whom the organisation requires one of — nobody unless an administrator says so.
        builder.Services.AddSingleton(services => new SecondFactorPolicy(services.GetRequiredService<IServerSettingStore>()));

        // N4, ADR-216: the organisation's id, read before the first request so every address answers the same one.
        builder.Services.AddHostedService<PortalIdentity>();

        // ADR-204: the tenants, read at start after the organisation's id, and the host each request reaches.
        builder.Services.AddSingleton<Graticula.Platform.Tenancy.ITenantStore>(services =>
            new PostgresTenantStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<TenantDirectory>();
        builder.Services.AddHostedService(services => services.GetRequiredService<TenantDirectory>());

        // ADR-201: a second step at sign-in for a member who turned one on.
        builder.Services.AddSingleton(services => new PostgresSecondFactorStore(services.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<ISecondFactorStore>(services => services.GetRequiredService<PostgresSecondFactorStore>());
        builder.Services.AddSingleton(services => new SecondFactors(
            services.GetRequiredService<ISecondFactorStore>(),
            services.GetRequiredService<SecretProtector>(),
            services.GetRequiredService<TimeProvider>()));

        QuietTheFramework(builder.Logging, builder.Configuration);

        // <b>What the server itself warned about, readable at /admin/logs/server — ADR-045 §5a.</b>
        // D-300: also written under the state directory, thirty days, and read back at start.
        ServerLogBuffer serverLog = new(
            TimeProvider.System, new ServerLogFiles(System.IO.Path.Combine(settings.StatePath, "logs")));
        builder.Services.AddSingleton(serverLog);
        builder.Logging.AddProvider(serverLog);

        // <b>Disposed on every way out, refusals included</b> — found 2026-11-01 when CI run 41307103059 read an empty log
        // from a node the store had refused: the console logger writes from a queue of its own, and `return 1` before
        // the host was disposed left the critical line in that queue. An operator would have seen the exit code and not
        // the reason. Disposing flushes every logger provider.
        await using WebApplication app = builder.Build();

        // ADR-396: a machine for notebooks answers its health and nothing else. Before the capture below, so what its notebooks ask of the
        // server in this process is still answered.
        if (role == MachineRole.Notebooks)
        {
            app.Use((context, next) => MachineRoles.NotebooksOnlyAsync(context, () => next(context)));
        }

        app.Services.GetRequiredService<SiteNode>().Notebooks = () => app.Services.GetRequiredService<Notebooks.NotebookMachines>().Offer?.Json();

        // <b>ADR-341: the whole pipeline, captured before anything else is added to it</b>, so an MCP tool's request runs
        // through exactly what the listener's requests run through. First, or a middleware registered before it is skipped.
        app.Use(app.Services.GetRequiredService<Graticula.Host.Mcp.McpPipeline>().Capture);

        // ADR-012 phase 0 item 2: who reloads what when another node of the site announces a change.
        {
            SiteAnnouncements site = app.Services.GetRequiredService<SiteAnnouncements>();
            ServiceContexts shapes = app.Services.GetRequiredService<ServiceContexts>();
            PinnedServices pins = app.Services.GetRequiredService<PinnedServices>();
            TenantDirectory tenantDirectory = app.Services.GetRequiredService<TenantDirectory>();
            ItemAnnotations itemAnnotations = app.Services.GetRequiredService<ItemAnnotations>();
            CoveragePyramids pyramids = app.Services.GetRequiredService<CoveragePyramids>();
            WebhookedServices webhooked = app.Services.GetRequiredService<WebhookedServices>();

            shapes.Announcer = site;
            webhooked.Announcer = site;
            site.On(SiteAnnouncements.Webhooks, _ => { webhooked.ForgetHere(); return Task.CompletedTask; });
            pins.Announcer = site;
            site.On(SiteAnnouncements.Tenants, _ => tenantDirectory.ReloadAsync(CancellationToken.None));
            site.On(SiteAnnouncements.Shape, detail => { shapes.ForgetAnnounced(detail); return Task.CompletedTask; });
            site.On(SiteAnnouncements.Shapes, _ => { shapes.ForgetHere(null); return Task.CompletedTask; });
            site.On(SiteAnnouncements.Annotations, _ => itemAnnotations.ReloadAsync(CancellationToken.None));
            site.On(SiteAnnouncements.Pins, _ => { pins.Wake(); return Task.CompletedTask; });
            site.On(SiteAnnouncements.Pyramids, _ => { pyramids.Ask(); return Task.CompletedTask; });

            // ADR-324 §5.6: another node's stream observations, taken up in the order heard.
            Graticula.Host.Streams.StreamHub streams = app.Services.GetRequiredService<Graticula.Host.Streams.StreamHub>();
            streams.Site = site;
            site.OnInline(SiteAnnouncements.Stream, streams.Heard);

            // D-518: a node whose ear was lost asks the others to send again what they announced meanwhile.
            site.Reconnected = streams.AskReplay;
            site.On(SiteAnnouncements.StreamReplay, streams.ReplayAskedAsync);
            site.OnInline(SiteAnnouncements.StreamReplayed, streams.HeardReplay);

            // D-517: a POST another node admitted takes a token here too, so the ingest limit is the site's.
            site.OnInline(SiteAnnouncements.StreamAdmitted, streams.Charge);

            // ADR-317: another node's restore closes this one's gate until the store it reaches holds no restore marker.
            BackupOperations restores = app.Services.GetRequiredService<BackupOperations>();
            NpgsqlDataSource datastorePool = app.Services.GetRequiredKeyedService<NpgsqlDataSource>(DatastorePool);
            LayerConnections layerPools = app.Services.GetRequiredService<LayerConnections>();
            restores.ClearOtherPools = () => { datastorePool.Clear(); layerPools.ClearPools(); };
            // D-490's test makes one node deaf to the announcement, as a node whose listening session is down is; its
            // heartbeat must close it all the same.
            if (!string.Equals(Environment.GetEnvironmentVariable("GRATICULA_TEST_DEAF_TO_RESTORE"), "1", StringComparison.Ordinal))
            {
                site.On(RestoreGate.Announcement, detail => { restores.Heard(detail); return Task.CompletedTask; });
            }

            // D-490: and the marker, read by every heartbeat, closes a node that did not hear.
            app.Services.GetRequiredService<SiteNode>().RestoreSeen = restores.Heard;

            if (app.Services.GetRequiredService<ITileCache>() is FileSystemTileCache tileCache)
            {
                tileCache.Announcer = site;
                site.On(SiteAnnouncements.Tiles, layer =>
                {
                    if (Guid.TryParse(layer, out Guid id))
                    {
                        tileCache.PurgeHere(id);
                    }

                    return Task.CompletedTask;
                });
            }

            SiteNode thisNode = app.Services.GetRequiredService<SiteNode>();
            StoreFailover failoverWatch = app.Services.GetRequiredService<StoreFailover>();
            site.On(SiteAnnouncements.Machine, named =>
            {
                if (named == thisNode.Name)
                {
                    return thisNode.RefreshStateAsync(CancellationToken.None);
                }

                // D-497: another machine changed -- stopped, say -- so the failover's witnesses are read again at once.
                failoverWatch.ReadPeersSoon();
                return Task.CompletedTask;
            });

            // D-497: a node stopped on purpose tells the others, which then stop counting it a witness -- at once, from the
            // announcement itself, so a primary lost in the second before their next round does not find it still listed.
            site.OnInline(SiteAnnouncements.Left, named =>
            {
                if (named != thisNode.Name)
                {
                    failoverWatch.Departed(named);
                }
            });

            thisNode.AnnounceMachine = () => site.AnnounceAsync(
                SiteAnnouncements.Machine, thisNode.Name, 1000, SiteAnnouncements.Left, thisNode.Name);
        }

        // <b>Every request as it arrived, while Pro's publishing calls are recorded</b> (dev only, ADR-191 condition 2):
        // the request log reads the path after this server's own rewrites, and the Share pane's failure is in which
        // address Pro asked. One line per request, the token removed, to the capture directory.
        if (PortalEndpoints.RecordingPro(app.Configuration))
        {
            string wire = System.IO.Path.Combine(
                app.Configuration["Graticula:ProPublishCaptureDirectory"] ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pro-capture"),
                "wire.log");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(wire)!);
            object gate = new();
            static bool Secret(string key) => PortalEndpoints.CapturedSecret(key);

            app.Use(async (context, next) =>
            {
                string asked = context.Request.Method + " " + context.Request.Path + System.Text.RegularExpressions.Regex.Replace(
                    context.Request.QueryString.Value ?? string.Empty, "(?i)((?:token|pass[a-z]*|secret|[a-z]*key)=)[^&]*", "$1*");
                string agent = context.Request.Headers.UserAgent.ToString();
                bool bearer = context.Request.Headers.Authorization.Count > 0 || context.Request.Headers["X-Esri-Authorization"].Count > 0;
                // A small form body too (the token removed): Pro's POST search says what it looks for only there.
                if (context.Request.HasFormContentType && context.Request.ContentType?.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == true
                    && context.Request.ContentLength is > 0 and < 16384)
                {
                    IFormCollection posted = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
                    asked += " | form " + string.Join("&", posted
                        .Select(f => f.Key + "=" + (Secret(f.Key) ? "*" : f.Value.ToString())));
                }

                // The answer to publish and share too: a portal error is a 200 with `error` in its body, so the status
                // alone said a failed overwrite had succeeded (dev, 2026-10-17).
                string answered = string.Empty;
                if (context.Request.Path.Value is { } p && (p.EndsWith("/publish", StringComparison.OrdinalIgnoreCase)
                    || p.EndsWith("/shareItems", StringComparison.OrdinalIgnoreCase)))
                {
                    System.IO.Stream original = context.Response.Body;
                    using System.IO.MemoryStream copy = new();
                    context.Response.Body = copy;
                    try
                    {
                        await next(context).ConfigureAwait(false);
                    }
                    finally
                    {
                        context.Response.Body = original;
                        copy.Position = 0;
                        string body = System.Text.Encoding.UTF8.GetString(copy.ToArray());
                        answered = " | answer " + (body.Length > 600 ? body[..600] : body);
                        await copy.CopyToAsync(original).ConfigureAwait(false);
                    }
                }
                else
                {
                    await next(context).ConfigureAwait(false);
                }

                string line = $"{DateTime.UtcNow:HH:mm:ss.fff} {context.Response.StatusCode} {context.Response.ContentType} | {asked}{answered} | auth={bearer} | {agent}" + Environment.NewLine;
                lock (gate) { System.IO.File.AppendAllText(wire, line); }
            });

            // <b>Any recorded answer, for any address</b> (dev only, ADR-299 measuring 00147): a file at
            // <c>{capture}/any-answers/{path with / as _}.json</c> (or <c>.xml</c>) is returned for that path as it was
            // asked — before this server's own rewrites — so documents outside the admin and SOAP doors (`rest/info`, the
            // portal's) can be varied on Pro without a rebuild. Nothing else reads that directory, and it is empty
            // unless someone puts a file there.
            string anyAnswers = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(wire)!, "any-answers");
            app.Use(async (context, next) =>
            {
                string key = (context.Request.Path.Value ?? string.Empty).Trim('/').Replace('/', '_');
                if (key.Length > 0 && key.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && !key.Contains("..", StringComparison.Ordinal))
                {
                    foreach ((string extension, string type) in new[] { (".json", "application/json"), (".xml", "text/xml; charset=utf-8") })
                    {
                        string file = System.IO.Path.Combine(anyAnswers, key + extension);
                        if (System.IO.File.Exists(file))
                        {
                            context.Response.ContentType = type;
                            await context.Response.WriteAsync(
                                await System.IO.File.ReadAllTextAsync(file, context.RequestAborted).ConfigureAwait(false),
                                context.RequestAborted).ConfigureAwait(false);
                            return;
                        }
                    }
                }

                await next(context).ConfigureAwait(false);
            });
        }

        // ADR-101 condition 4: an edit empties only the tiles it reached, in its service's scheme, which the catalogue
        // the services are already listed from knows.
        {
            CatalogFallback services = app.Services.GetRequiredService<CatalogFallback>();
            app.Services.GetRequiredService<LayerConnections>().SchemeOfService = async (id, cancellation) =>
                (await services.ListServicesAsync(cancellation).ConfigureAwait(false)).Services?
                    .FirstOrDefault(service => service.Id == id)?.TileScheme;

            // Migration 127: an edit records when the layer's rows last changed, for its editingInfo.
            IAdminCatalog changes = app.Services.GetRequiredService<IAdminCatalog>();
            app.Services.GetRequiredService<LayerConnections>().DataChanged = (ids, cancellation) =>
                changes.MarkLayersChangedAsync(ids, data: true, schema: false, cancellation);

            // ADR-266: an edit that kept something tells the service's webhooks.
            WebhookRaiser webhooks = app.Services.GetRequiredService<WebhookRaiser>();
            Notifications.Notifier notifier = app.Services.GetRequiredService<Notifications.Notifier>();
            notifier.Rows = app.Services.GetRequiredService<LayerConnections>().SourceFor;
            app.Services.GetRequiredService<LayerConnections>().Edited = async (layer, outcome, began, cancellation) =>
            {
                await webhooks.RaiseAsync(layer, outcome, began, cancellation).ConfigureAwait(false);
                await notifier.EditedAsync(layer, outcome, cancellation).ConfigureAwait(false);
            };
            // D-471: a webhook's changesUrl window ends on the database's clock, as it begins.
            webhooks.DatabaseClock = app.Services.GetRequiredService<LayerConnections>().DatabaseNowAsync;

            // ADR-207: where the attachments registered layers keep in the datastore are.
            app.Services.GetRequiredService<LayerConnections>().DatastoreConnection = DatastoreConnection(settings.PlatformStore);
        }
        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("startup");

        // ADR-016 §4b: migration is an explicit operation, never something
        // startup does on its own. It reports what it intends to do — including
        // whether it closes the rollback window — before doing it.
        if (args is ["migrate", ..])
        {
            return await MigrateAsync(
                app.Services, args.Contains("--apply"),
                BackupBeforeMigration(args, app.Services.GetRequiredService<Backups>)).ConfigureAwait(false);
        }

        // ADR-319 §5.7: ArcGIS Data Store's makePrimary, as this binary's verb -- needed when the primary is gone, and then no
        // session can be read to authorise an admin route.
        if (args is ["store", "promote", ..])
        {
            return await app.Services.GetRequiredService<StoreFailover>()
                .PromoteFromCommandLineAsync(Console.Out, CancellationToken.None).ConfigureAwait(false);
        }

        // ADR-193: backup and restore are this binary's own verbs, as migrate is.
        if (args is ["backup", ..])
        {
            try
            {
                await app.Services.GetRequiredService<Backups>().TakeAsync(Console.Out, CancellationToken.None).ConfigureAwait(false);
                return 0;
            }
            catch (Exception failed) when (failed is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or NpgsqlException)
            {
                Console.Error.WriteLine($"The backup failed and nothing was kept: {failed.Message}");
                return 1;
            }
        }

        if (args is ["restore", var archive, ..])
        {
            Backups backups = app.Services.GetRequiredService<Backups>();
            int restored = await backups.RestoreAsync(archive, args.Contains("--force"), Console.Out, CancellationToken.None)
                .ConfigureAwait(false);

            string folder = Directory.Exists(archive) ? archive : Path.Combine(backups.Location, archive);
            return restored == 0 && Backups.ReadManifest(folder) is { } manifest && Backups.NeedsMigration(manifest)
                ? await MigrateAsync(app.Services, apply: true, backup: null).ConfigureAwait(false)
                : restored;
        }

        // <b>[Q-137](../../docs/open-questions.md), owner decision 2026-08-25.</b> A store
        // that has accounts and nobody who can administer them is recovered by a command on
        // the machine rather than by re-arming setup — which would print a credential to the
        // log every time the last administrator's grant disappeared, and that is a state an
        // attacker would like to arrange. It refuses on a store that already has one.
        // <b>ADR-052 §3.9.</b> The reversal left every existing deployment carrying a MapLibre
        // document that every face converts on read. This ends that, and it is a command rather
        // than something startup does: a migration that runs itself is one nobody can decline
        // and nobody can rehearse.
        if (args is ["tools", "symbology-migrate", ..])
        {
            return await Tools.SymbologyMigrator
                .RunAsync(app.Services, args, CancellationToken.None)
                .ConfigureAwait(false);
        }

        // <b>ADR-183, ADR-002 condition 3</b>: the catalogue as a file, and back. A command like `migrate`: it plans,
        // and it writes only with --apply.
        if (args is ["tools", "manifest", ..])
        {
            return await Tools.CatalogManifestTool
                .RunAsync(app.Services, args, CancellationToken.None)
                .ConfigureAwait(false);
        }

        if (args is ["tools", "admincreator", ..])
        {
            return await Tools.AdminCreator
                .RunAsync(app.Services, args, CancellationToken.None)
                .ConfigureAwait(false);
        }

        if (!settings.RequireHttps)
        {
            // Every startup, not once. ADR-014 §2a: a quiet option is one that
            // ends up in production.
            Log.ServingPlainHttp(logger);
        }

        // Every startup, for the same reason: the rename kept reading the old keys so
        // that no existing deployment had to be reconfigured to start (ADR-032 §5), and
        // the only way that stays temporary is if it says so each time.
        if (settings.LegacyKeys is { Count: > 0 } legacy)
        {
            Log.ConfiguredUnderTheFormerName(logger, string.Join(", ", legacy));
        }

        // <b>ADR-318: a refusal keeps the process up</b> (owner decision, D-391). It answers every request 503 with the
        // reason, asks again every ten seconds, and when the answer changes — the store migrated from another container,
        // the database back — closes its listener and starts as a first start does. The re-check runs quietly; the
        // handshake that lets it through is run once more aloud, so a served start logs what a served start always has.
        for (ServingRefusal? refusal = await HandshakeAsync(app.Services, logger).ConfigureAwait(false);
             refusal is not null;
             refusal = await HandshakeAsync(app.Services, logger).ConfigureAwait(false))
        {
            bool cleared;

            try
            {
                cleared = await RefusingServer.HoldAsync(
                    RefusingListener.From(settings),
                    refusal,
                    _ => HandshakeAsync(app.Services, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance),
                    logger).ConfigureAwait(false);
            }
            catch (Exception nothingToListenWith) when (nothingToListenWith is InvalidOperationException or IOException)
            {
                Console.Error.WriteLine(nothingToListenWith.Message);
                return 1;
            }

            if (!cleared)
            {
                return 1;
            }
        }

        await BootstrapAsync(app.Services, role, logger).ConfigureAwait(false);

        // After the handshake, so the schema is known to be at least version 7,
        // and after bootstrap, so a first start has already refused everything
        // if it needs setup. Registering the datastore is not an administrative
        // act — ADR-019 fused it into the product and Q-69 made it mandatory, so
        // it is already present and asking an operator to register it would be
        // asking them to re-enter a credential the server is holding.
        await EnsureDatastoreAsync(app.Services, settings, logger).ConfigureAwait(false);

        // Two facts an operator needs at every start: what authorization does
        // cover, and whether anything is currently visible at all.
        //
        // The message this replaced said authorization did not exist. It was
        // true for exactly as long as that was true, and then it was a lie the
        // server told at every startup — which is the failure mode of a standing
        // warning nobody re-reads.
        Log.AuthorizationIsPortalShaped(logger);

        // <b>Q-15's font gap, wired to the log rather than to nothing.</b> The renderer
        // asks the machine for a face that can draw a script its default one cannot, and
        // when the machine has none it draws boxes — which used to happen with no error
        // and no warning, so a deployment learned about it from a user looking at a map.
        // The adapter is Tier 2 and knows about Skia and nothing else, so it raises a
        // hook and this is the line that gives the hook somewhere to go.
        Graticula.Render.Skia.SkiaMapCanvas.Missing = sample =>
            Log.NoFontForScript(
                logger,
                char.ConvertToUtf32(sample, 0).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
                sample);

        if (!await AnythingIsSharedAsync(app.Services, logger).ConfigureAwait(false))
        {
            Log.NothingIsShared(logger);
        }

        /*
          <b>Every route that answers GET answers HEAD, [D-121](../../docs/architecture-debt.md).</b>
          `MapGet` registers one method, so `HEAD /rest/services/x/FeatureServer/0` answered 405
          where the `GET` beside it answered 200. HTTP says a resource that answers GET answers
          HEAD, and the row stopped being tidiness when ArcGIS Pro's portal connection failed on
          it: Pro sends HEAD before each discovery probe and reads 405 as a dead end.

          <b>One middleware rather than sixty-three route registrations.</b> The row called the
          repair *one call shape across the route table*, and that is the version that goes wrong:
          it is right sixty-three times and then somebody adds the sixty-fourth `MapGet`. Rewriting
          the method before routing makes it true by construction, including for routes nobody has
          written yet.

          <b>The body is Kestrel's to drop, and it does.</b> A HEAD response must carry the
          headers a GET would and no body; Kestrel decides that from the method it parsed, not
          from this property, so the handler writes its answer and the bytes are discarded on the
          way out. Measured rather than assumed — `benchmarks/head-requests`.

          <b>Restored on the way back out, so the log tells the truth.</b> The request log reads
          the method after its own `next` returns, and it is registered outside this, so it sees
          HEAD. A log that recorded a client's HEAD as a GET would answer *what did they ask for*
          with a different question's answer.

          <b>`POST`-only routes are untouched.</b> This does not invent a HEAD where there is no
          GET: the rewrite offers the request to the route table as a GET and a route that has no
          GET still answers 405, which is the correct answer.
        */
        // <b>ADR-317: the restore's gate, before everything that reads the store.</b> While a restore runs anywhere on the
        // site, this node answers every request 503 'restoring' but liveness and the operation's own status; otherwise it
        // counts the requests inside, so the restore can wait for them to finish.
        RestoreGate restoreGate = app.Services.GetRequiredService<RestoreGate>();
        app.Use((context, next) => restoreGate.InvokeAsync(context, () => next(context)));

        // ADR-135: a request a service answered counts as its use — after it is answered, and only when it succeeded.
        ServiceUsageCounter usage = app.Services.GetRequiredService<ServiceUsageCounter>();
        app.Use(async (context, next) =>
        {
            await next(context).ConfigureAwait(false);
            // The organisation from the request, not the scope: the tenant middleware's scope has ended out here.
            if (context.Response.StatusCode < 400)
                usage.CountPath(context.Request.Path.Value, context.Features.Get<TenantFeature>()?.Tenant.Id);
        });

        app.Use(async (context, next) =>
        {
            if (!HttpMethods.IsHead(context.Request.Method))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // <b>Remembered, because restoring it afterwards is too late for the log.</b> The
            // request log reads the method after its own `next` returns, and its `next` is inside
            // this one — so it would read the GET this rewrote and record a client's HEAD as a
            // GET, which answers *what did they ask for* with a different question's answer.
            context.Items[AskedWith] = HttpMethods.Head;
            context.Request.Method = HttpMethods.Get;

            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                context.Request.Method = HttpMethods.Head;
            }
        });

        /*
          <b>Explicit, so the HEAD rewrite above is in front of it.</b> `WebApplication` inserts
          `UseRouting` at the very start of the pipeline when it is not called, which is before
          every middleware here — and the method constraint that answers 405 is applied by
          routing. A rewrite behind it rewrites a decision that has already been made, which is
          what the first attempt did and what the measurement caught.
        */
        // <b>The addresses an ArcGIS shop already has — /arcgis and /server/rest — always</b> (ArcGisAddresses); the
        // portal's under /portal and /studio, and Pro's view of a hosting server's admin API, while Pro may publish.
        bool publishing = PortalEndpoints.PublishingFromPro(app.Configuration);
        app.Use(async (context, next) =>
        {
            // <b>Repeated slashes are one</b> (ADR-257 §11): the ArcGIS API for Python's create_view posts to
            // `resturl + "/content/users/…"` with a resturl that already ends in '/', so every portal it works against
            // answers `/sharing/rest//content/…`. Collapsed before anything reads the path, so routing and every
            // rewrite below see the address the client meant.
            if (context.Request.Path.Value is { } asked && asked.Contains("//", StringComparison.Ordinal))
            {
                context.Request.Path = new PathString(System.Text.RegularExpressions.Regex.Replace(asked, "/{2,}", "/"));
            }

            // ArcGIS's item page, at any of the portal's three addresses, is Studio's item page (ItemPageAddress).
            if (ItemPageAddress.Location(context.Request.Path, context.Request.Query) is { } itemPage)
            {
                context.Response.Redirect(itemPage);
                return;
            }

            if (publishing)
            {
                RewritePortalAddresses(context);
            }

            ArcGisAddresses.Keep(context);
            ArcGisAddresses.Mapping mapped = ArcGisAddresses.Map(context.Request.Path, publishing);
            switch (mapped.Outcome)
            {
                case ArcGisAddresses.Outcome.ServerPage:
                    context.Response.ContentType = "text/html; charset=utf-8";
                    await context.Response.WriteAsync(
                        "<!doctype html><title>Graticula</title><p>Graticula serves ArcGIS REST services at "
                        + "<a href=\"rest/services\">rest/services</a>.</p>").ConfigureAwait(false);
                    return;
                case ArcGisAddresses.Outcome.NotFound:
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                case ArcGisAddresses.Outcome.Rewritten:
                    context.Request.Path = mapped.Path;
                    break;
            }

            // A hosted service with versions, at the address ArcGIS Pro looks for versions on (ADR-369 §5.11).
            context.Request.Path = new PathString(ArcGisAddresses.Root(ArcGisAddresses.Extension(ArcGisAddresses.Hosted(context.Request.Path.Value ?? string.Empty))));

            await next(context).ConfigureAwait(false);
        });

        static void RewritePortalAddresses(HttpContext context)
        {
            // The path only, not PathBase: the portal is this origin, and /rest/info's owningSystemUrl, which reads
            // PathBase, has to keep naming it — the hosting server is federated with the portal at the root.
            // <b>The portal under /portal</b>: Esri's article 000031246 names a portal URL without a Web Adaptor name
            // (https://host/<webadaptorname>) as a cause of Analyze and Publish staying grey, and this portal lives at
            // the root. Under /portal the same routes answer with /portal as their base, so the portal's documents
            // name the address the client used.
            if (context.Request.Path.StartsWithSegments("/portal", out PathString portalRest))
            {
                context.Request.PathBase = context.Request.PathBase.Add("/portal");
                context.Request.Path = portalRest.HasValue ? portalRest : "/";
            }

            // <b>And under /studio, which is this product's portal</b> (owner, 2026-10-17: "dev.graticula.com/studio
            // diye gitsek ne olur?"). Only the portal's own addresses are taken: /studio/ itself stays Studio's page.
            else if (context.Request.Path.StartsWithSegments("/studio/sharing", out PathString studioSharing))
            {
                context.Request.PathBase = context.Request.PathBase.Add("/studio");
                context.Request.Path = new PathString("/sharing").Add(studioSharing);
            }
            // An item's URL is built on the portal's base; under /studio the services answer at the server's root.
            // <b>With /studio as their base, since 2026-11-05</b> (ADR-178 condition 1's Pro run): Pro, signed in to
            // https://host/studio and adding a private hosted layer from its portal, asks /studio/rest/info which
            // portal owns the server. Without the base it was told the root's, a portal Pro is not signed in to, and
            // Pro opened its own sign-in dialog. /portal already answered with its base; /studio now does the same.
            else if (context.Request.Path.StartsWithSegments("/studio/rest", out PathString studioRest))
            {
                context.Request.PathBase = context.Request.PathBase.Add("/studio");
                context.Request.Path = new PathString("/rest").Add(studioRest);
            }
            else if (context.Request.Path.Equals("/studio/arcgisuris.xml", StringComparison.OrdinalIgnoreCase))
            {
                context.Request.PathBase = context.Request.PathBase.Add("/studio");
                context.Request.Path = "/arcgisuris.xml";
            }
        }

        app.UseRouting();

        /*
          <b>A branch, not a gate — ADR-068.</b> `ResponseCompressionMiddleware` has no notion
          of *which paths*, and `IHttpsCompressionFeature` was tried as a per-request override
          and measured wrong in both directions (`ResponseCompressionPolicy.IsAllowed`'s own
          remarks have the numbers). `UseWhen` is the alternative that does not depend on how
          the middleware reads a feature: `app.UseResponseCompression()` is registered only on
          the branch `ResponseCompressionPolicy.IsAllowed` admits, so a request outside it —
          including every response that carries a token or a session — never passes through the
          compression middleware at all. There is nothing to misread.

          <b>Early, ahead of the exception handler and the access log</b>, so a compressed error
          page or a compressed access-logged response both go through the same one decision
          rather than a second copy of it further down.

          <b>`Vary: Accept-Encoding` is added by the middleware itself</b> on every response it
          compresses, so a downstream cache — including the one Agent B is adding
          `Cache-Control`/`ETag` to — cannot serve a brotli body to a client that asked for
          identity encoding.
        */
        app.UseWhen(
            context => ResponseCompressionPolicy.IsAllowed(context.Request.Path),
            branch => branch.UseResponseCompression());

        // <b>`f=pjson` is indented on every face</b>, as ArcGIS writes it — the ArcGIS gap review found it compact
        // everywhere but the geometry service, which had its own. One place rather than one per face: the answer is
        // buffered only when pjson is asked, which is a person reading, never a client paging features.
        // <b>`callback=` wraps the answer, JSONP, outside pjson</b> so the two together are an indented answer wrapped
        // — Jsonp's remarks say why such a request never reads the session cookie.
        app.UseWhen(context => Jsonp.Asked(context.Request), branch => branch.Use(Jsonp.WrapAsync));

        app.UseWhen(
            context => string.Equals(context.Request.Query["f"], "pjson", StringComparison.OrdinalIgnoreCase),
            branch => branch.Use(PrettyJson.IndentAsync));

        // A portal answer travels with its length, as the ArcGIS API for Python needs to read an error as one —
        // PortalContentLength's remarks. Inside JSONP and pjson, which both set the length of what they rewrite.
        app.UseWhen(context => PortalContentLength.Applies(context.Request), branch => branch.Use(PortalContentLength.SendAsync));

        /*
          <b>Who is calling, resolved once, [D-12](../../docs/architecture-debt.md).</b> The
          per-address rate limit used the socket address and never `X-Forwarded-For`, so behind a
          reverse proxy every request came from the proxy and the limit was one shared bucket —
          fifty failures anywhere disabling sign-in for everybody.

          <b>Here rather than in each handler, because two notions of *the caller* is how the log
          and the limiter come to disagree.</b> Three places record a source address and one
          rate-limits on it; they now read the same answer.

          <b>Early, and before authentication</b>, so a refusal written by any later middleware is
          recorded against the caller rather than against the proxy.

          <b>With no trusted proxies configured this is exactly what it was.</b> `CallerAddress`
          returns the socket address for every request until a deployment names a proxy, which is
          the safe default: a forwarded header trusted from anybody lets every caller pick their
          own bucket.
        */
        app.Use(async (context, next) =>
        {
            CallerAddress.Resolve(context, settings.TrustedProxies);

            // ADR-012 phase 3: the scheme and host the client used, from a proxy this deployment names.
            CallerAddress.ApplyForwarded(context, settings.TrustedProxies);

            await next(context).ConfigureAwait(false);
        });

        // <b>Cross-origin reads — ADR-072.</b> Ahead of the exception handler so an error a page
        // cannot read is still one it is allowed to read, and ahead of every endpoint so a preflight
        // is answered instead of reaching the route table's 405.
        CrossOriginReads.Use(app, CrossOriginReads.Of(settings));

        // Before the endpoints, so it wraps them. ADR-017 §6: an unhandled
        // exception must still produce an answer that says what to do.
        app.UseExceptionHandler(handler => handler.Run(context =>
            ErrorResponse.WriteAsync(
                context,
                context.Features.Get<IExceptionHandlerFeature>()?.Error
                    ?? new InvalidOperationException("An error was reported with no exception."),
                logger)));

        // <b>An ArcGIS address that has no answer still answers in ArcGIS's envelope — V-53.</b> The route
        // table's own 404 and 405 have no body, so `MapServer/find` (not implemented) and a GET to
        // `applyEdits` (a POST operation) came back empty. An ArcGIS client parses every response as JSON and
        // reads `error.message`; an empty body breaks the parser and reads as *the server is unreachable*.
        // ADR-049 says a face refuses in its own vocabulary, and these two were outside it. Only when nothing
        // has been written, so a refusal an endpoint composed itself is never replaced.
        app.Use(async (context, next) =>
        {
            await next().ConfigureAwait(false);

            PathString path = context.Request.Path;
            int status = context.Response.StatusCode;

            // A body already composed but still buffered — f=pjson's indented answer — has not *started*, yet it is
            // there; a content type is what says so. Without this a pjson 404 came back as two JSON documents in a row.
            if (context.Response.HasStarted
                || context.Response.ContentType is not null
                || status is not (StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed)
                || !(path.StartsWithSegments("/rest/services") || path.StartsWithSegments("/sharing/rest")))
            {
                return;
            }

            string last = path.Value?.TrimEnd('/') is { } value ? value[(value.LastIndexOf('/') + 1)..] : string.Empty;

            string message = status == StatusCodes.Status405MethodNotAllowed
                ? $"'{last}' does not accept {context.Request.Method}. Operations that change data take POST; "
                  + "resources and queries take GET or POST."
                : $"There is no '{last}' at this address. The services directory lists what this server offers.";

            await Results.Json(
                new { error = new { code = status, message, details = Array.Empty<string>() } },
                statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
        });

        // BEFORE authentication, and it touches nothing. A liveness probe that
        // depends on the database tells an orchestrator to kill the container
        // during a database outage — turning an outage into a restart loop, and
        // destroying the running process that was the only thing still able to
        // answer questions. Found by stopping the datastore (ADR-017 condition
        // 1), which is also how it was found to be returning 503.
        //
        // Liveness answers "is this process alive". Readiness answers "can it
        // serve", needs the store, and is a separate endpoint precisely because
        // the two must be allowed to disagree.
        app.MapGet(LivenessPath, () => Results.Ok(new { status = "live" }));

        // <b>First, so that everything answers with them — including a 404 from
        // routing and a 500 from the exception handler, which are exactly the
        // responses a hardening pass forgets.</b> Added by the §66 security
        // gate; see SecurityHeaders.
        // <b>The request line this server writes, with credentials removed.</b>
        // ADR-015 §4.1 and its condition 2. Every request is logged once, after it
        // completes, with its status and the query string redacted by
        // `QueryRedaction` — which is a pure function with its own tests, so the
        // redaction can be asserted rather than trusted.
        // ADR-204: the request's tenant, from its host name — before the request log below, which records the request
        // under it, and before anything reads the catalogue. A value set by an inner middleware never reaches an outer one.
        app.Use((context, next) => TenantRouting.ResolveAsync(context, () => next(context)));

        // ADR-395: the parsers of a renderingRule and of a chain find the organization's own raster functions here. Nothing is read
        // until one of them meets a name this server does not have.
        app.Use(async (context, next) =>
        {
            using IDisposable scope = Graticula.Coverages.CustomRasterFunctions.Use(
                context.RequestServices.GetRequiredService<RasterFunctions.CustomRasterRegistry>());
            await next(context).ConfigureAwait(false);
        });

        // ADR-372 §5.8: a service another organisation reads by the address it was given. Before the request log, which would
        // otherwise write the address's key, and before authentication, whose answer it is.
        app.Use((context, next) => Collaboration.CollaborationReferences.InvokeAsync(context, () => next(context)));

        // The organization has to be known before a key is looked up, and routing ran before that: such a request is routed
        // again, to the service its key names. A request that has its endpoint already passes through.
        app.UseRouting();

        // D-261: a read under /rest/services resolves its service once, however many places ask (CatalogReadScope).
        app.Use(async (context, next) =>
        {
            if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && context.Request.Path.StartsWithSegments("/rest/services", StringComparison.OrdinalIgnoreCase))
            {
                using IDisposable scope = Graticula.Platform.Postgres.CatalogReadScope.Begin();
                await next(context).ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        ILogger requests = app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("requests");

        IRequestLog requestLog = app.Services.GetRequiredService<IRequestLog>();

        app.Use(async (context, next) =>
        {
            long started = Stopwatch.GetTimestamp();

            /*
              <b>In a finally, because an aborted request left no line at all.</b> This was
              a plain `await next()` followed by the logging, so a request whose pipeline
              threw — which is what a client resetting the connection mid-write does —
              unwound straight past it. Measured: two connections reset during a 4000x4000
              GetMap produced *Executing endpoint* and *Executed endpoint* from the
              framework and **nothing from this middleware**.

              <b>That is the real shape of [D-132](../../docs/architecture-debt.md).</b> The
              row says the access log records `- 200` for a response nobody received, and
              that is true for the case where the write fits a socket buffer the client
              never drains. For a genuine mid-write abort there was no line to be wrong:
              the request that failed is the one the log does not mention, which is worse,
              because a reader counting requests never sees a gap.

              <b>Nothing is swallowed.</b> The exception continues to whatever handles it;
              this only guarantees the line.
            */
            try
            {
                await next().ConfigureAwait(false);
            }
            catch (Exception thrown)
            {
                // <b>The status the handler outside this is about to write, recorded before this
                // line is.</b> The exception handler is registered in front of this middleware, so
                // it answers after `finally` below has already logged — and until 2026-09-15 every
                // failure it answered was logged as the 200 the response still carried.
                ResponseOutcome.Threw(context, thrown);
                throw;
            }
            finally
            {
                Access(context, started, requests, requestLog, settings.RequestLog);
            }
        });

        // <b>Static, so it captures nothing.</b> A closure over `settings` here would
        // read fine and would be one more thing living for the life of the pipeline; the
        // one value it needs is passed instead, and the compiler enforces that.
        static void Access(
            HttpContext context,
            long started,
            ILogger requests,
            IRequestLog requestLog,
            bool storeRow)
        {
            /*
              <b>Redacted once and used twice.</b> The text line and the stored row are the
              same sentence written to two places, so they read the same query string —
              redacting separately would be two chances to get
              [D-120](../../docs/architecture-debt.md) wrong instead of one.

              <b>The redaction is not optional here, and the guard below is why that needs
              saying.</b> The text line is skipped when the logger is off; the stored row is
              not, because the Logs screen is the log now and a deployment that turns the
              console's logger down did not ask to stop recording. So the redaction happens
              before the guard rather than inside it.
            */
            string redacted = QueryRedaction.Redact(context.Request.QueryString.Value);

            // <b>Guarded and computed into a local</b>, which is ImportScratch's
            // pattern for CA1873 and the analyser is right in general: a deployment
            // that turns request logging off should not pay to build a string nothing
            // writes. Here the work is one pass over the query string.
            /*
              <b>What happened, not what the header promised, which is
              [D-132](../../docs/architecture-debt.md).</b> `Response.StatusCode` is fixed
              the moment the headers go out, so a client that hung up on the thousandth row
              and a projection that threw on it were both logged as the 200 the header had
              already announced. `grep -c ' - 499'` over a 6.6 MB log returned one, and that
              one was ArcGIS's own *Token Required* using the number for something else.
              `ResponseOutcome` answers the question somebody actually asks — *did they
              leave or did we break* — because those have opposite next steps.
            */
            int outcome = ResponseOutcome.StatusFor(context);

            // <b>Into a local for CA1873, the way `redacted` is</b> — and the analyser is right
            // in general even though this one is a dictionary lookup. Both writers below want it.
            string asked = AskedMethod(context);

            if (requests.IsEnabled(LogLevel.Information))
            {
                // <b>The connection id, because it is the only join —
                // [D-173](../../docs/architecture-debt.md).</b> Kestrel keys every transport
                // event it writes — reset, FIN, a failed handshake — on this string and on
                // nothing else, while this line had a path and a status and no way to reach
                // them. That cost a diagnosis: a `console.js` the server logged as **200**
                // arrived at the browser as **zero bytes**, with connection resets in the same
                // log and no way to tell whether they were the same connection. Sixteen
                // characters a line is the price of being able to ask.
                Log.Request(
                    requests,
                    asked,
                    context.Request.Path.Value,
                    redacted,
                    outcome,
                    context.Connection.Id);
            }

            /*
              <b>Queued, never awaited — `Record` returns void for exactly this reason.</b>
              ADR-045 condition 1: a request must not wait on the log. If the queue is full
              this entry is dropped and counted, and the Logs screen shows the count.

              <b>Read from the features after `next`, because that is when it is known.</b>
              The principal is resolved by a middleware further in, so asking before would
              record every request as anonymous — including every administrative one, which
              is the opposite of useful.
            */
            if (!storeRow)
            {
                return;
            }

            RequestPrincipal? who = context.Features.Get<RequestPrincipal>();

            requestLog.Record(new RequestEntry(
                asked,
                context.Request.Path.Value ?? "/",
                redacted is { Length: > 0 } ? redacted : null,

                // <b>The same number the text line carries, and for the same reason.</b>
                // The Logs screen is what an operator reads now, so a row saying 200 for a
                // response nobody received would put D-132 back where it started with a
                // nicer interface on it.
                outcome,
                (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                who is { } resolved && !resolved.Principal.IsAnonymous
                    ? resolved.QualifiedName
                    : null,
                CallerAddress.Of(context)?.ToString(),
                RequestFacts.Face(context.Request.Path),
                // <b>The query too, since 2026-09-10 — D-255.</b> WMS and WFS name the layer
                // there rather than in the path, and reading only the path filed every one of
                // their requests under no service at all.
                RequestFacts.Service(context.Request.Path, context.Request.QueryString),
                context.Response.ContentLength));
        }

        app.UseSecurityHeaders(settings.RequireHttps, settings.EmbedOrigins);

        // <b>Before authentication, so that a request cannot outlive its deadline by
        // hanging in a place the deadline has not started yet.</b> Signing in reads the
        // platform store, and a store that has stopped answering would otherwise hold the
        // request open with nothing bounding it. Owner requirement 2026-08-18: every
        // service needs a timeout — see RequestDeadline for why it is two stages.
        // ADR-324 §5.5: a stream's subscribers connect over a WebSocket. Before the deadline, which reads whether a request
        // is one and leaves it unbounded: a subscription lasts as long as its client wants it.
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

        app.UseRequestDeadline(settings.RequestDeadline);

        // <b>ADR-046's queue bound where the wait is — before authentication, which is the first read of the platform
        // store (2026-11-01).</b> A serving request takes one of the store pool's permits here, or waits for one, or is
        // refused on arrival with the 503 a data-source refusal answers; it gives the permit back when it asks for a
        // data-source permit, or when it ends. The re-runs of condition 1 found its queue here, unbounded, at the
        // store's pool — see StoreGate. Its depth is enforced while that queue is standing, not against a burst it
        // drains in milliseconds — several HTTP/2 map viewers panning at once are such a burst (2026-11-01).
        StoreGate storeGate = app.Services.GetRequiredService<StoreGate>();
        app.Use(async (context, next) =>
        {
            if (storeGate.Permits == 0
                || !context.Request.Path.StartsWithSegments("/rest/services", StringComparison.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            IDisposable lease;

            try
            {
                lease = await storeGate.EnterAsync(context.RequestAborted).ConfigureAwait(false);
            }
            catch (ConnectionBudgetFullException refused)
            {
                // Written here rather than thrown to the handler: a flood's refusals are most of what it is answered,
                // and unwinding the pipeline for each costs what the refusal exists to save. The request log above
                // records it as the 503 it is (ADR-046 condition 3).
                await ErrorResponse.WriteAsync(context, refused, logger, log: false).ConfigureAwait(false);
                return;
            }

            using (lease)
            {
                StoreGate.Bind(lease);
                await next(context).ConfigureAwait(false);
            }
        });

        app.Use(async (context, next) =>
        {
            // <b>The liveness probe does not ask who is calling, because asking costs a
            // database round trip and the probe exists for the case where the database is
            // gone.</b> `ResolveAsync` looks up grants even for an anonymous caller —
            // deliberately, ADR-015 §2a, so that a public portal is a row rather than a
            // branch — and this middleware runs before every route. Measured with the
            // store stopped: 22 ms healthy, **4.03 s** from about eight seconds into the
            // outage, once the pool has drained its already-broken connectors.
            //
            // <b>That defeats the fix one screen up.</b> `/healthz/live` was made to
            // answer a constant precisely so an outage does not become a restart loop —
            // and Kubernetes' default probe `timeoutSeconds` is 1, so a 4-second probe
            // fails on every attempt and the kubelet restarts the container about thirty
            // seconds in. The restart does not reach the database and it empties
            // `CatalogFallback`, which is the degraded serving ADR-026 exists to provide.
            // **The outage would remove its own mitigation.** Found by the second failure
            // gate; the endpoint's own remark had predicted the shape and nobody looked at
            // what ran in front of it.
            //
            // The principal set here is the one an unreachable store produces anyway, so
            // the liveness path answers identically in both directions — it just does not
            // wait to find out.
            // ADR-319 §5.4: so is the question the nodes ask each other while the store's primary is gone -- proved by the
            // site's key in the route itself, and answered in milliseconds rather than after the store times out.
            if (context.Request.Path == LivenessPath || context.Request.Path == StoreFailover.ViewPath)
            {
                context.Features.Set(
                    new RequestPrincipal(Principal.Anonymous, null, Authorization.Nothing));

                await next(context).ConfigureAwait(false);
                return;
            }

            RequestPrincipal current = await context.RequestServices
                .GetRequiredService<Authentication>()
                .ResolveAsync(context, context.RequestAborted)
                .ConfigureAwait(false);

            context.Features.Set(current);

            // ADR-204: a member of another tenant is an outsider here; the system's acts are the system administrator's.
            if (await TenantRouting.AfterAuthenticationAsync(context, current).ConfigureAwait(false) is not { } judged)
            {
                return;
            }

            current = judged;
            context.Features.Set(current);

            // The method the client sent, not the GET the HEAD rewrite above turned it into: reading
            // `Request.Method` here made the HEAD exemption dead code, and dev went on answering a
            // HEAD 498 for two days after it was written (measured 2026-11-15, D-424).
            if (current.TokenWasRejected && InvalidToken.Applies(AskedMethod(context), context.Request.Path))
            {
                await InvalidToken.WriteAsync(context).ConfigureAwait(false);
                return;
            }

            if (current.BasicRefusal is { } basicRefused)
            {
                await BasicCredentials.WriteAsync(context, basicRefused).ConfigureAwait(false);
                return;
            }

            // <b>Set per request and cleared after it.</b> The directory's
            // banner needs to know who is browsing, and threading that through
            // eight renderers would be ceremony — but a thread-static left set
            // is the next request seeing the last request's name in the corner,
            // which is a disclosure rather than a cosmetic bug.
            RestDirectory.SignedInAs(
                current.Principal.IsAnonymous ? null : current.QualifiedName);

            // <b>ADR-300 §5.3: every layer statement of this request is read for this member</b>, and for nobody when
            // nobody signed in — a per-reader view gives each their own rows, and anonymous none. An AsyncLocal, so it
            // flows into what the request awaits and never into another request.
            using IDisposable reader = Graticula.Providers.PostGis.ReaderSession.Enter(
                current.Principal.IsAnonymous ? null : current.QualifiedName);

            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                RestDirectory.SignedInAs(null);
            }
        });

        // ADR-329, D-563: a signed-in ArcGIS client's refusal is HTTP 200 with the code in the body, as ArcGIS answers it,
        // because the ArcGIS API for Python sends any 4xx again without its token. After authentication, which it reads.
        app.Use((context, next) => SignedInRefusals.InvokeAsync(context, () => next(context)));

        // After authentication, so setup is the only surface an unconfigured
        // server exposes, and before the endpoints, so nothing is reachable
        // around it.
        app.Use(async (context, next) =>
        {
            ServerState state = context.RequestServices.GetRequiredService<ServerState>();

            if (!state.IsSetupPending
                || context.Request.Path == "/rest/setup"
                || context.Request.Path == LivenessPath)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 503,
                        message =
                            "This server has no administrator yet and is refusing everything "
                            + "except setup. A one-time setup token has been written to the "
                            + "server log; POST it to /rest/setup with a name and a password.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status503ServiceUnavailable)
                .ExecuteAsync(context).ConfigureAwait(false);
        });

        // <b>A dirty password reaches nothing but its own replacement.</b> Owner rule 2026-08-17:
        // the system issues a password, an administrator may pass it along, and its owner has to
        // change it on signing in. *Has to* is this middleware — not a screen that asks nicely.
        //
        // <b>Middleware rather than a check in each endpoint</b>, for the reason the geometry
        // service's sharing filter is one: eighty-odd routes each remembering a guard is eighty
        // chances to ship one that forgets, and the one that forgets is the interesting route.
        //
        // <b>What is allowed through, and each is required.</b> The password change, obviously.
        // `whoami`, because the console has to be able to say who you are and why it is showing
        // you one screen. Logout, because refusing to let somebody leave is not a security
        // control. The static console files, because a page that cannot load cannot offer the
        // form. And the anonymous surfaces — the services directory and health — because they are
        // not this caller's to be restricted from: a dirty password is a fact about an account,
        // not about the server.
        app.Use(async (context, next) =>
        {
            RequestPrincipal? current = context.Features.Get<RequestPrincipal>();

            if (current is not { MustChangePassword: true } || Reachable(context.Request))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // <b>403 with the way out named.</b> Not 401: the credential was accepted and the
            // session is real, which is exactly why the caller can be told what to do about it.
            // A 401 would send a client back to sign in again and land it here again.
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 403,
                        message =
                            "This password was issued by the server and has to be replaced before "
                            + "the account can be used. Set your own with "
                            + "POST /rest/auth/password. Nothing else answers until then — the "
                            + "password you were given is known to whoever passed it to you.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status403Forbidden)
                .ExecuteAsync(context).ConfigureAwait(false);
        });

        // ADR-020 §2: the console is static files and nothing else. Mapped
        // after the setup gate so an unconfigured server does not serve a UI
        // whose every call would 503, and scoped to /console so that the file
        // provider can never see anything outside its own directory —
        // condition 2, and the first code here that could suffer path traversal.
        // <b>`.geojson` has to be mapped or the file is not served at all.</b> The
        // static file middleware refuses an extension it has no content type for,
        // and answers 404 — indistinguishable from a missing file, which cost a
        // round of confusion when the console's ground layer would not load. A GIS
        // server having no mapping for the most common interchange format on the
        // web was worth fixing for its own sake.
        Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider contentTypes = new();
        contentTypes.Mappings[".geojson"] = "application/geo+json";
        // The scene viewer's own 3D symbols (ADR-281 §5.3); without it a .glb answers 404, as .geojson did.
        contentTypes.Mappings[".glb"] = "model/gltf-binary";

        // <b>Two paths, one directory, since ADR-034.</b> The application used to be *the
        // console* and lived at `/console`; it is now two surfaces — Server for the operator
        // and Studio for the publisher — and the owner's objection was exactly this: *"console
        // yerine server kullanacaktık ya."* A name nobody uses any more should not be in the
        // address bar.
        //
        // <b>The surface is the first segment and the screen is the rest of the path</b> — `/server/services` and
        // `/studio/content` — since 2026-10-17, by owner decision (*"şu urldeki hashtag ne işe yarıyor. kalkmaz
        // mı?"*). It was the hash until then (`/studio/#/content`); those addresses still open, turned into these
        // by `session.js` before anything is drawn. A screen is still something you can link to and reach with
        // Back (ADR-020 §5c); the browser's history carries it instead of the fragment.
        //
        // <b>One physical directory served twice, not two copies.</b> ADR-034 condition 2 asks
        // for one stylesheet and one map module across both surfaces, and two mounts over one
        // folder is the cheapest way to mean it: there is nothing to keep in step.
        PhysicalFileProvider surfaces = new(Path.Combine(AppContext.BaseDirectory, "wwwroot"));

        // <b>Every screen address is the one page, with its surface as the base for what it loads</b> — 2026-10-17.
        // `/studio/user/root` asks for no file of that name; it is Studio's page at a screen the page draws. A path
        // whose last segment has an extension is a file and is left to the file server below. `<base href>` is the
        // surface's own, so `console.js` beside `/studio/user/root` is `/studio/console.js`, as it was beside
        // `/studio/`. Read from disk per request and not cached here: `no-cache` below is what keeps the page and
        // its stylesheet one release, and this is the page.
        app.Use(async (context, next) =>
        {
            PathString path = context.Request.Path;
            // ADR-221: `/system/` is the system administrator's, the same page as the other two.
            string? surface = path.StartsWithSegments("/studio", out PathString below) ? "studio"
                : path.StartsWithSegments("/server", out below) ? "server"
                : path.StartsWithSegments("/system", out below) ? "system"
                : null;

            if (surface is null
                || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                || Path.HasExtension(below.Value ?? string.Empty))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // `/studio` without its slash is sent to `/studio/`, as the file server always did.
            if (!below.HasValue)
            {
                context.Response.Redirect($"/{surface}/{context.Request.QueryString}");
                return;
            }

            Microsoft.Extensions.FileProviders.IFileInfo page = surfaces.GetFileInfo("index.html");
            string html;
            using (StreamReader reader = new(page.CreateReadStream()))
            {
                html = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.WriteAsync(
                html.Replace("<base href=\"/studio/\">", $"<base href=\"/{surface}/\">", StringComparison.Ordinal),
                context.RequestAborted).ConfigureAwait(false);
        });

        foreach (string surface in (string[])["/server", "/studio", "/system"])
        {
            app.UseFileServer(new FileServerOptions
            {
                FileProvider = surfaces,
                RequestPath = surface,
                EnableDefaultFiles = true,
                EnableDirectoryBrowsing = false,
                StaticFileOptions =
                {
                    ContentTypeProvider = contentTypes,

                    // <b>Asked about every time, and answered 304 when nothing changed.</b> With no
                    // Cache-Control a browser guesses a lifetime from Last-Modified, and on
                    // 2026-09-25, the first upgrade after the sign-in card changed, the owner's got
                    // the new index.html and kept the old console.css: a Show button the width of
                    // the card, a checkbox on a line of its own, "Gr" as a word. The page and its
                    // stylesheet have to be the same release, and the ETag already makes asking
                    // cheap.
                    OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache",
                },
            });
        }

        // <b>The form client — ADR-287 §5.4, 2026-11-09.</b> Its own directory at its own path, `/forms/`, so that a
        // service worker registered from it has the scope `/forms/` and no more: it can keep the page and each form's
        // `form.json` (FormEndpoints, `/forms/{id}/form.json`) and cannot see a Studio request. Served from
        // `wwwroot/forms` alone, so the file server under `/forms` cannot reach the rest of `wwwroot`. `no-cache` as
        // above: the service worker is what keeps a copy for offline use, and it asks again when online.
        contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
        string formsDirectory = Path.Combine(AppContext.BaseDirectory, "wwwroot", "forms");

        if (Directory.Exists(formsDirectory))
        {
            // <b>Except the script sandbox — ADR-287 §5.27.</b> A form's scripts run in a frame of script-sandbox.html with
            // sandbox="allow-scripts", and that frame is never handed to the service worker (a sandboxed frame's navigation
            // bypasses it: measured in Chrome 2026-11-17), so it is the browser's own cache that has it with no signal. It
            // is kept for a year and asked for by a versioned address (fill.js SANDBOX_VERSION), and it carries its own
            // policy, built from the file: its one script by hash, no connection, workers from blob:, framed by this origin.
            string sandboxPath = Path.Combine(formsDirectory, SecurityHeaders.FormScriptSandboxFile);
            string sandboxPolicy = SecurityHeaders.FormScriptSandboxPolicy(File.Exists(sandboxPath) ? File.ReadAllText(sandboxPath) : string.Empty);

            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(formsDirectory),
                RequestPath = "/forms",
                ContentTypeProvider = contentTypes,
                OnPrepareResponse = file =>
                {
                    IHeaderDictionary headers = file.Context.Response.Headers;

                    if (string.Equals(file.File.Name, SecurityHeaders.FormScriptSandboxFile, StringComparison.OrdinalIgnoreCase))
                    {
                        headers.CacheControl = "public, max-age=31536000, immutable";
                        headers.ContentSecurityPolicy = sandboxPolicy;
                        headers.XFrameOptions = "SAMEORIGIN";
                        return;
                    }

                    headers.CacheControl = "no-cache";
                },
            });
        }

        // <b>The sites that may frame a scene — ADR-275</b>, served as a script so a page reads them before its own code
        // runs, without a round trip of its own. It was `surface.js` and carried the ArcGIS Maps SDK's address as well
        // (ADR-034 condition 3) until ADR-366 took the SDK out of every page; the address is gone and the name with it.
        //
        // <b>Registered under each mount and above the file server</b>, which is only safe because no file of this
        // name exists in `wwwroot`: the static middleware runs first and falls through for a file it cannot find.
        //
        // <b>No cache.</b> An operator who changes the setting and restarts should not be told the old sites.
        foreach (string surface in (string[])["/server", "/studio", "/system"])
        {
            app.MapGet($"{surface}/embed-origins.js", (HttpContext context, HostSettings host) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.Text(
                    "window.GRATICULA_EMBED_ORIGINS = " + System.Text.Json.JsonSerializer.Serialize(host.EmbedOrigins) + ";\n",
                    "application/javascript");
            });
        }

        // <b>A scene's embed address — ADR-275, by owner decision ADR-272 §5.4.</b> The scene viewer's own page, marked
        // as the embed view so that it draws the scene and nothing that changes it; it is the one address another site
        // may frame (SecurityHeaders.EmbedPath), and only the sites Graticula:EmbedOrigins names. Served from scene.html
        // itself rather than a copy, so the two cannot drift (D-130); no file of this name exists on disk.
        app.MapGet(SecurityHeaders.EmbedPath, async (HttpContext context) =>
        {
            string page = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "wwwroot", "scene.html"), context.RequestAborted)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(page.Replace("<body>", "<body class=\"embed\">", StringComparison.Ordinal), "text/html; charset=utf-8");
        });

        // <b>The old address keeps working.</b> ADR-020 §5c took *frozen URLs* from the
        // reference as a rule, and a rename is exactly the case that rule is about: anybody
        // who bookmarked `/console/` is sent to Server, which is where the screens they knew
        // now are. A reader without `admin:manageServer` is bounced on to Studio by the
        // application itself, which is the only place that knows their privileges.
        app.MapGet("/console/{**rest}", (string? rest) =>
            Results.Redirect($"/server/{rest}", permanent: true));

        // <b>The bare address opens Studio, 2026-09-30.</b> An administrator signing in landed on Server's
        // root folder — empty on most servers, whose services are in `hosted` — and a publisher was bounced
        // from there with a refusal. Studio's content list is where both of them start, as a Portal user
        // starts on Content; Server is one switch away. Not permanent, so a browser that cached the old
        // answer is not stuck with it.
        app.MapGet("/console", () => Results.Redirect("/studio/"));

        // <b>A dashboard's ArcGIS address — ADR-320 §5.1.</b> ArcGIS gives a dashboard the address `/apps/dashboards/{id}`
        // and its designer `#mode=edit` after it; a link written in ArcGIS to a dashboard moved here lands on Studio's
        // runtime, which reads the same item. The browser carries the fragment across the redirect itself.
        app.MapGet("/apps/dashboards/{id}", (string id) => System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,64}$")
            ? Results.Redirect($"/studio/dashboard.html?id={Uri.EscapeDataString(id)}")
            : Results.NotFound());

        // <b>An experience's ArcGIS address — ADR-361.</b> ArcGIS Enterprise opens a Web Experience at
        // `/apps/experiencebuilder/experience/?id={id}`, with `&draft=true` for the builder's draft; a link written in
        // ArcGIS to an experience moved here lands on Studio's runtime, which reads the same item.
        app.MapGet("/apps/experiencebuilder/experience", (string? id, string? draft) => id is not null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,64}$")
            ? Results.Redirect($"/studio/experience.html?id={Uri.EscapeDataString(id)}{(string.Equals(draft, "true", StringComparison.OrdinalIgnoreCase) ? "&draft=true" : "")}")
            : Results.NotFound());

        // <b>A story's, a briefing's, a collection's and an Instant App's ArcGIS addresses — ADR-384 §5.8.</b> ArcGIS opens
        // them at `/apps/storymaps/stories/{id}` in Enterprise and `/stories/{id}` on storymaps.arcgis.com, and an Instant
        // App at `/apps/instant/{template}/index.html?appid={id}`. The item is the same, so the link still opens it.
        foreach (string kind in (string[])["stories", "briefings", "collections"])
        {
            app.MapGet($"/apps/storymaps/{kind}/{{id}}", OpenStory);
            app.MapGet($"/{kind}/{{id}}", OpenStory);
        }

        app.MapGet("/apps/instant/{template}/index.html", OpenInstantApp);
        app.MapGet("/apps/instant/{template}", OpenInstantApp);

        static IResult OpenStory(string id) => System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,64}$")
            ? Results.Redirect($"/studio/story.html?id={Uri.EscapeDataString(id)}")
            : Results.NotFound();

        static IResult OpenInstantApp(string? appid) => appid is not null && System.Text.RegularExpressions.Regex.IsMatch(appid, "^[A-Za-z0-9_-]{1,64}$")
            ? Results.Redirect($"/studio/experience.html?id={Uri.EscapeDataString(appid)}")
            : Results.NotFound();

        MapEndpoints(app);

        // <b>The two siblings, read once at boot — which is what
        // `GeometryWorkerPool`'s own remarks have promised and nothing did.</b>
        // Measured 2026-09-09: `dotnet publish` carries neither, so an image built
        // from the published output has a GeometryServer that refuses every overlay
        // operation and an import path that accepts only GeoJSON — and the first
        // evidence was a 501 in front of whoever tried. D-235.
        //
        // Here rather than at first use, and a warning rather than a refusal to
        // start: a deployment serving features from PostGIS is complete without
        // either, and taking a working server off the air over an unused feature is
        // the wrong trade. Staying silent is the one option that is not.
        {
            GeometryWorkerPool overlay = app.Services.GetRequiredService<GeometryWorkerPool>();

            if (!overlay.Available)
            {
                Log.SiblingMissing(
                    logger,
                    "The geometry overlay worker",
                    GeometryWorkerPool.ExecutableBesideThisOne(),
                    "answer GeometryServer union, intersection, difference, cut, buffer, "
                        + "offset, simplify, relate or distance");
            }

            GeodatabaseReader reader = app.Services.GetRequiredService<GeodatabaseReader>();

            if (!reader.Available)
            {
                Log.SiblingMissing(
                    logger,
                    "The import reader",
                    GeodatabaseReader.ExecutableBesideThisOne(),
                    "import a File Geodatabase or a shapefile; GeoJSON is unaffected");
            }

            if (!app.Services.GetRequiredService<OfflineUploadReader>().Available)
            {
                Log.SiblingMissing(
                    logger,
                    "The offline reader",
                    OfflineUploadReader.ExecutableBesideThisOne(),
                    "read what ArcGIS Field Maps or Pro uploads to synchronizeReplica; taking a copy offline is unaffected");
            }

            if (!app.Services.GetRequiredService<Graticula.Host.Forms.Reports.IReportPdf>().Available)
            {
                Log.SiblingMissing(
                    logger,
                    "The report PDF engine",
                    Graticula.Host.Forms.Reports.ReportPdfConverter.ExecutableBesideThisOne(),
                    "make a feature report as a PDF; the Word report is unaffected");
            }
        }

        // <b>ADR-067 §5.4: MotherDuck's extension is fetched in the background from here, never on a request</b>
        // — and only here, where the server is about to serve. It was at registration, where `migrate` runs it
        // too: the showcase's upgrade started a download in the short-lived migration container and left the
        // half-written file behind when that container exited.
        app.Services.GetRequiredService<GeoParquetSources>().BeginMotherDuckInstall();

        // ADR-204 §5e item 12: each organisation's GeoParquet and DuckDB files are under its own folder.
        TenantDirectory organisations = app.Services.GetRequiredService<TenantDirectory>();
        app.Services.GetRequiredService<GeoParquetSources>().OrganisationKey =
            id => organisations.All.FirstOrDefault(t => t.Id == id)?.Key;

        Log.Listening(
            logger,
            settings.RequireHttps ? "https" : "http",
            settings.ListenAddress,
            settings.Port);

        // D-497's test: a stop on purpose, as SIGTERM or Ctrl+C is, which the harness cannot send to a child process on
        // Windows -- it can only kill one. The file's appearance stops the host the way the platform's signal would.
        if (Environment.GetEnvironmentVariable("GRATICULA_TEST_STOP_FILE") is { Length: > 0 } stopFile)
        {
            IHostApplicationLifetime lifetime = app.Lifetime;
            _ = Task.Run(async () =>
            {
                while (!File.Exists(stopFile) && !lifetime.ApplicationStopping.IsCancellationRequested)
                {
                    await Task.Delay(200).ConfigureAwait(false);
                }

                lifetime.StopApplication();
            });
        }

        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Runs, or merely reports, the pending migrations.
    /// </summary>
    /// <remarks>
    /// Reporting is the default and applying takes <c>--apply</c>. An operator
    /// who types the command without the flag gets the plan, which is the one
    /// chance they have to see that an upgrade closes the rollback window before
    /// it does.
    /// </remarks>
    /// <summary>
    /// Whether a caller holding a password they must replace may reach this request.
    /// </summary>
    /// <remarks>
    /// <b>An allow-list, and the direction matters.</b> A deny-list of *the interesting routes*
    /// would let every route added afterwards through by default, which is the wrong way round for
    /// a control whose whole job is that nothing else answers. Written as a method so the list is
    /// one thing a reviewer can read rather than a condition inside a lambda.
    /// </remarks>
    /// <param name="request">The request.</param>
    /// <returns>Whether it is one of the few that answer.</returns>
    private static bool Reachable(HttpRequest request)
    {
        PathString path = request.Path;

        // The way out, and the two things a client needs around it.
        if (path == "/rest/auth/password" || path == "/rest/auth/logout" || path == "/rest/whoami"
            // ADR-400: a link from a mail is another way to choose a password.
            || path.StartsWithSegments("/rest/auth/link"))
        {
            return true;
        }

        // The console's own files: a page that cannot load cannot offer the form.
        if (path.StartsWithSegments("/server") || path.StartsWithSegments("/studio")
            || path.StartsWithSegments("/system") || path.StartsWithSegments("/console"))
        {
            return true;
        }

        // <b>Anonymous surfaces, because they are not this caller's to be restricted from.</b> The
        // services directory answers strangers by design (ADR-023) and health answers an outage
        // (D-18). Refusing them here would make a dirty password *less* than no credential at all,
        // which is a strange shape and would break a browser that is signed in and reading a map.
        return path.StartsWithSegments("/rest/services")
            || path == LivenessPath
            || path == "/admin/health";
    }

    /// <summary>The backup service over this deployment's settings — ADR-193.</summary>
    private static Backups BackupsFor(ConfigurationManager configuration, HostSettings settings) => new(
        settings.PlatformStore,
        settings.SecretKeyBase64,
        settings.StatePath,
        configuration["Graticula:BackupPath"] is { Length: > 0 } path ? path : settings.BackupDirectory,
        configuration["Graticula:PostgresTools"],
        configuration["Graticula:MaintenanceStore"],
        settings.ImageryDirectory);

    /// <summary>The backup <c>migrate</c> takes first, or none when <c>--no-backup</c> was given — ADR-193 §5.7.</summary>
    internal static Backups? BackupBeforeMigration(string[] args, Func<Backups> backups) =>
        args.Contains("--no-backup") ? null : backups();

    /// <summary>
    /// ADR-016 §4b's promise, kept by ADR-193: a backup before the schema changes, and no change at all when the backup
    /// fails. <paramref name="backup"/> is null when <c>--no-backup</c> was given.
    /// </summary>
    internal static async Task<int> BackUpThenApplyAsync(
        Func<TextWriter, CancellationToken, Task<string>>? backup, Func<Task<int>> apply, TextWriter output, TextWriter error)
    {
        if (backup is not null)
        {
            try
            {
                await backup(output, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception failed) when (failed is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or NpgsqlException)
            {
                await error.WriteLineAsync(
                    $"No migration was run: the backup before it failed ({failed.Message}). Fix that, or run with --no-backup "
                    + "after taking one yourself.").ConfigureAwait(false);
                return 1;
            }
        }

        return await apply().ConfigureAwait(false);
    }

    private static async Task<int> MigrateAsync(IServiceProvider services, bool apply, Backups? backup = null)
    {
        NpgsqlDataSource dataSource = services.GetRequiredService<NpgsqlDataSource>();
        SchemaMigrator migrator = new(new PostgresPlatformSchemaStore(dataSource), PlatformMigrations.All);

        // ADR-012 §5 phase 4: run once, by one process, however many nodes' upgrades run it at once. The lock is held on a
        // connection of its own for as long as this runs; a second `migrate --apply` waits for it, then finds the store
        // current and changes nothing. Taken before the plan is read, so the plan it prints is the one it carries out.
        await using NpgsqlConnection? held = apply ? await HoldMigrationLockAsync(dataSource).ConfigureAwait(false) : null;

        MigrationReport plan = await migrator.PlanAsync(CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine(plan.Describe());

        if (plan.IsUpToDate)
        {
            return 0;
        }

        // ADR-012 §5 phase 4: a contract migration waits until no node older than its minimum reader runs. Asked of the
        // site's machines as their rows say, before anything is backed up or changed.
        if (plan.ClosesRollbackWindow)
        {
            IReadOnlyList<Machine> machines;

            try
            {
                machines = await SiteNodes.ReadAsync(dataSource, CancellationToken.None).ConfigureAwait(false);
            }
            catch (PostgresException missing) when (missing.SqlState is "42P01" or "3F000")
            {
                machines = [];
            }

            if (SiteNodes.ContractRefusal(machines, plan.To.MinimumReader.Value) is { } refused)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine((apply ? "No migration was run. " : "With --apply this would be refused. ") + refused);
                return apply ? 1 : 0;
            }
        }

        if (!apply)
        {
            Console.WriteLine();
            Console.WriteLine("Nothing has been changed. Re-run with --apply to proceed.");
            return 0;
        }

        try
        {
            return await BackUpThenApplyAsync(
                backup is null ? null : backup.TakeAsync,
                async () =>
                {
                    MigrationReport applied =
                        await migrator.ApplyAsync(CancellationToken.None).ConfigureAwait(false);

                    Console.WriteLine();
                    Console.WriteLine($"Applied {applied.Pending.Count} migration(s). Now at {applied.To}.");
                    return 0;
                },
                Console.Out,
                Console.Error).ConfigureAwait(false);
        }
        catch (PostgresException failure) when (failure.SqlState == "3F000")
        {
            // <b>The first thing a new operator sees, and it used to be a raw
            // Npgsql stack trace saying "no schema has been selected to create
            // in".</b> That is Postgres telling us the search path names a
            // schema that does not exist — which on a brand-new database is the
            // normal state, not a fault. Found 2026-08-15 while making CI build
            // a server from nothing, which is the first time anything had
            // installed this product against an empty database. D-36.
            //
            // <b>It creates tables, not the namespace it was pointed at</b>, and
            // that stays true: creating a schema is a privileged act and doing
            // it silently would mean a typo in a connection string quietly
            // producing a second, empty installation.
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "The platform store's search path names a schema that does not exist.");
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "  Create it once, as a user that may:  CREATE SCHEMA gisserver;");
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "This tool creates tables, not the schema it was told to put them in — a "
                + "typo in SearchPath would otherwise produce a second, empty installation "
                + "rather than an error.");

            return 1;
        }
    }

    /// <summary>
    /// Takes the store's migration lock on a connection of its own and returns that connection, whose closing releases it
    /// — ADR-012 §5 phase 4: the migration step is run once, by one process, under an advisory lock.
    /// </summary>
    /// <remarks>
    /// Keyed by the store's schema as well as the step, as the site's sweeps are (<see cref="SiteSingletons"/>), because an
    /// advisory lock is the database's and two stores may share one database. A store whose schema does not exist yet keys
    /// on the empty name, and the migration then says what to create.
    /// </remarks>
    private static async Task<NpgsqlConnection> HoldMigrationLockAsync(NpgsqlDataSource dataSource)
    {
        NpgsqlConnection connection = await dataSource.OpenConnectionAsync().ConfigureAwait(false);

        try
        {
            const string Key = "hashtext(coalesce(current_schema(), '')), hashtext('graticula.migrate')";

            await using NpgsqlCommand tried = new($"select pg_try_advisory_lock({Key})", connection);

            if (await tried.ExecuteScalarAsync().ConfigureAwait(false) is not true)
            {
                Console.WriteLine("Another migration is running on this platform store; waiting for it to finish (ADR-012).");
                await using NpgsqlCommand wait = new($"select pg_advisory_lock({Key})", connection) { CommandTimeout = 0 };
                await wait.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// ADR-016 §4b: refuse rather than migrate.
    /// </summary>
    /// <remarks>
    /// Auto-migration on startup is how an old container started by accident —
    /// a stale tag, a rollback, a stray <c>docker run</c> — silently rewrites a
    /// newer schema. The result is unrecoverable and presents as corruption
    /// rather than as a mistake.
    /// </remarks>
    /// <summary>
    /// How many connections the platform store's pool may hold — D-196.
    /// </summary>
    /// <remarks>
    /// Eight times the concurrent demand ever measured on it, and small enough that the sum
    /// of this, the worker budget and the job pool fits inside a PostgreSQL nobody has
    /// configured. The reasoning is beside the pool it bounds.
    /// </remarks>
    private const int PlatformStorePool = 24;

    /// <summary>
    /// The largest number of database connections this server may hold at once.
    /// </summary>
    /// <param name="services">Where the budget lives.</param>
    /// <returns>The sum of the pool ceilings, which is a worst case rather than a usage.</returns>
    /// <remarks>
    /// <para>
    /// <b>The platform store's pool is the dominant term and is outside the admission
    /// budget</b> — it is read on every request, including requests that touch no data
    /// source. It is built with no `MaxPoolSize`, so Npgsql's default of 100 applies, and
    /// D-196 measured it reaching exactly that.
    /// </para>
    /// <para>
    /// <b>Deliberately a worst case, and deliberately not exact.</b> Per-layer pools are
    /// created on demand, one per distinct connection string, so their true ceiling depends
    /// on how many data sources a deployment registers — which this cannot know at startup.
    /// What it counts is the store, the admission budget the data-source work is bounded by,
    /// and the job pool. A deployment with many sources is worse than this number, never
    /// better, and saying so is more useful than a number that is exactly wrong.
    /// </para>
    /// </remarks>
    private static int Ceiling(IServiceProvider services)
    {
        int budget = services.GetService<ConnectionBudget>() is { } bounded
            ? bounded.Worker
            : 0;

        int jobs = Enum.GetValues<Graticula.Platform.Jobs.JobKind>().Length;

        // <b>And the ones held open on purpose</b> — the grant-announcement subscription, D-249; and the site's two
        // (ADR-012 phase 0): the connection that holds the sweep locks and the node's name, and the one that hears the
        // site's announcements.
        const int listener = 1;
        const int site = 2;

        return PlatformStorePool + budget + jobs + listener + site;
    }

    /// <summary>What the framework may write per request, and what it may not.</summary>
    /// <param name="logging">The host's logging.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <remarks>
    /// <para>
    /// <b>The framework's own request logging is silenced, and this server writes
    /// its own line instead.</b> `Microsoft.AspNetCore.Hosting.Diagnostics` logs
    /// the full URL — query string included — before any middleware runs, so a
    /// token sent as `?token=` was written down in full on every request. ADR-015
    /// §4's first mitigation says redaction is *the code path*, not a
    /// configuration, which is why the line is replaced rather than the level
    /// lowered: a filter leaves the raw query one setting away from returning. That
    /// one is not overridable, because a rule registered here after the configuration's
    /// wins over the configuration's for the same category.
    /// </para>
    /// <para>
    /// <b>And the rest of the framework speaks at <c>Warning</c> unless somebody says
    /// otherwise — [D-249](../../docs/architecture-debt.md), 2026-09-11.</b> At the default
    /// level every request also wrote four lines from ASP.NET Core — `EndpointMiddleware`
    /// twice, the result type twice — none of which says anything the redacted line does
    /// not. Measured the same day against a server with no middleware at all: at the default
    /// level `/healthz/live` reached **17,619 req/s** at 128 callers, at `Warning`
    /// **49,592**, the bare control **55,574** — so those four lines were most of the
    /// pipeline's remaining ceiling, and three minutes of load wrote a gigabyte of log.
    /// This is the level every ASP.NET template ships in its `appsettings.json`; this server
    /// ships none, so it had the framework's own default.
    /// </para>
    /// <para>
    /// <b>A default, not a ceiling.</b> Registered only when the configuration names no
    /// level for `Microsoft.AspNetCore`, so an operator who sets
    /// `Logging__LogLevel__Microsoft.AspNetCore=Information` to diagnose something gets it —
    /// a code rule for the same category would otherwise quietly win. A more specific
    /// setting, such as CI's `…Server.Kestrel=Debug`, wins either way.
    /// </para>
    /// </remarks>
    internal static void QuietTheFramework(ILoggingBuilder logging, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(logging);
        ArgumentNullException.ThrowIfNull(configuration);

        logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

        if (configuration["Logging:LogLevel:Microsoft.AspNetCore"] is null)
        {
            logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        }
    }

    /// <summary>
    /// The verbs read after configuration, each of which runs and exits rather than serving — what a configuration refusal
    /// must not hold on the port.
    /// </summary>
    internal static bool IsCommand(IReadOnlyList<string> args) =>
        args is ["migrate", ..] or ["store", ..] or ["backup", ..] or ["restore", ..];

    /// <summary>
    /// ADR-318 §5.3: a configuration that could not be read is said on the port as well as on stderr, and the process stays
    /// up until it is stopped. Not re-checked — a process's environment does not change.
    /// </summary>
    /// <returns>78, <c>EX_CONFIG</c>, when stopped or when nothing could be listened with.</returns>
    private static async Task<int> RefuseConfigurationAsync(IConfiguration configuration, string reason)
    {
        using ILoggerFactory loggers = LoggerFactory.Create(logging => logging.AddConsole());
        ILogger logger = loggers.CreateLogger("startup");

        try
        {
            await RefusingServer.HoldAsync(
                RefusingListener.Lenient(configuration),
                new ServingRefusal(ServingRefusal.Configuration, reason),
                recheck: null,
                logger).ConfigureAwait(false);
        }
        catch (Exception nothing) when (nothing is InvalidOperationException or IOException
            or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine("Nothing could be listened with to say so: " + nothing.Message);
        }

        return 78;
    }

    /// <summary>
    /// ADR-016 §4b's handshake: whether this server may serve the store it is pointed at, and the site may have it.
    /// </summary>
    /// <returns>Null when it may; otherwise why not, as a named state (ADR-318).</returns>
    private static async Task<ServingRefusal?> HandshakeAsync(IServiceProvider services, ILogger logger)
    {
        // ADR-319 §5.6: one round of the store's watch before anything is read, so an old primary that has come back
        // beside a newer one is fenced before this node could be sent to it.
        // D-496: a node that remembers no timeline writes to no primary until that round, or a later one, reaches every host.
        StoreFailover storeWatch = services.GetRequiredService<StoreFailover>();
        storeWatch.WriteOnlyOnceEveryHostIsSeen();
        await storeWatch.ObserveAsync(CancellationToken.None).ConfigureAwait(false);

        NpgsqlDataSource dataSource = services.GetRequiredService<NpgsqlDataSource>();
        PostgresPlatformSchemaStore store = new(dataSource);

        SchemaStamp? stamp;
        try
        {
            stamp = await store.ReadStampAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (NpgsqlException e)
        {
            Log.PlatformStoreUnreachable(logger, e);
            return new ServingRefusal(ServingRefusal.StoreUnreachable, "The platform store does not answer: " + e.Message);
        }
        catch (InvalidOperationException lost)
        {
            // A schema table with no row: the store's level is unknown, which is not a store to serve or to migrate.
            Log.SchemaIncompatible(logger, lost.Message);
            return new ServingRefusal(ServingRefusal.StoreNotInitialised, lost.Message);
        }

        SchemaCompatibilityResult result = SchemaCompatibility.Check(
            "server", PlatformMigrations.ComponentSchemaVersion, stamp);

        if (!result.IsCompatible)
        {
            Log.SchemaIncompatible(logger, result.Explanation);
            return new ServingRefusal(
                result.Outcome switch
                {
                    SchemaCompatibilityOutcome.NotInitialised => ServingRefusal.StoreNotInitialised,
                    SchemaCompatibilityOutcome.ComponentTooNew => ServingRefusal.StoreNotMigrated,
                    _ => ServingRefusal.StoreNewer,
                },
                result.Explanation);
        }

        Log.SchemaCompatible(logger, result.Explanation);

        // <b>D-196: nothing compared what this server may open against what the database will
        // give.</b> Measured 2026-08-27 at 129 connections against a stock PostgreSQL's 100,
        // of which 100 were the platform store's own pool at Npgsql's default ceiling. The
        // way that announces itself is `53300: sorry, too many clients already` on whichever
        // request is next, which opens the source breaker and turns ten seconds of unrelated
        // requests into 503s. This says so at startup instead.
        //
        // <b>Here, because the connection already exists and has just been used.</b> The
        // handshake is the one place that has read from the store before anything is serving.
        // ADR-204 condition 14: several tenants share the one platform pool since 2026-10-31 (the tenant is sent ahead of
        // each statement), so they add nothing to the ceiling; the count is read for the refusal below.
        int tenants = 1;

        try
        {
            await using NpgsqlCommand counted = dataSource.CreateCommand("select count(*) from tenant");
            tenants = Convert.ToInt32(await counted.ExecuteScalarAsync().ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (PostgresException missing) when (missing.SqlState == "42P01")
        {
            // A store before migration 100 has one organisation.
        }

        // ADR-012 phase 0 item 3: every node of the site holds as many, so the database must allow them all — the
        // nodes an operator says the site has (Graticula:Nodes), or the nodes seen in the last thirty seconds where
        // more are running than that says. And each node keeps one connection open per data source that serves a
        // pinned service (ADR-218), which the ceiling above does not count.
        int nodes = await SiteNodes.CountForBudgetAsync(
                dataSource, services.GetRequiredService<IConfiguration>(), CancellationToken.None,
                services.GetRequiredService<SiteNode>().Name)
            .ConfigureAwait(false);
        int pinnedSources = await SiteNodes.PinnedSourcesAsync(dataSource, CancellationToken.None).ConfigureAwait(false);

        await ConnectionCeilings.CompareAsync(
            dataSource,
            nodes * (Ceiling(services) + pinnedSources),
            logger, CancellationToken.None, nodes).ConfigureAwait(false);

        // ADR-204 condition 9: whether the role this server reads as is one row-level security binds. Said here
        // for the same reason as the ceiling -- the connection has just been used, and nothing is serving yet.
        bool? bound = await PlatformStoreRole.ReportAsync(dataSource, logger, CancellationToken.None).ConfigureAwait(false);

        // <b>And the refusal it promised.</b> The tenant endpoint refuses to make a second organisation over such a
        // role, but a store that already holds several can be reached as one later -- a rollback of the serving role,
        // an override file lost in an upgrade -- and then every organisation's pool reads every organisation's rows.
        // Nothing is served rather than that.
        if (PlatformStoreRole.RefusesToServe(bound, tenants))
        {
            Log.SeveralOrganisationsOverAnUnboundRole(logger, tenants);
            return new ServingRefusal(
                ServingRefusal.UnboundRole,
                $"The platform store holds {tenants} organisations and this server reads it as a role row-level security does "
                + "not bind, so every organisation would read every other's rows. Connect as the serving role (ADR-204 condition 9).");
        }

        // ADR-012 phase 0 items 6 and 11: join the site -- this node's name, the site's key and settings -- before anything
        // is served, so a node that would answer differently from the others never answers at all.
        if (await services.GetRequiredService<SiteNode>().JoinAsync(CancellationToken.None).ConfigureAwait(false) is { } refused)
        {
            Log.NodeRefused(logger, refused);
            return new ServingRefusal(ServingRefusal.NodeRefused, refused);
        }

        return null;
    }

    /// <summary>
    /// Why this node should not be sent requests now, or null when it should — <c>/healthz/ready</c> and
    /// <c>/rest/info/healthcheck</c>.
    /// </summary>
    /// <remarks>
    /// ADR-012 phase 0 item 4: <b>not ready while an administrator has it stopped or under maintenance</b>, so the proxy
    /// stops sending it requests before anything else happens to it; <b>and not before its first round of warming</b> —
    /// the pinned services read once and one request answered — so a node back from an upgrade is not sent the traffic
    /// that would pay its warm-up while another node could take it.
    /// </remarks>
    private static async Task<string?> NotReadyAsync(
        IAdminCatalog catalog, NpgsqlDataSource datastore, SiteNode node, CancellationToken cancellation,
        StoreFailover? failover = null)
    {
        // ADR-319 §5.5: its own named state, before the store is asked — while the primary is gone, asking only waits.
        if (failover?.NotReadyReason is { } failingOver)
        {
            return failingOver;
        }

        if (node.Draining)
        {
            return $"This node is {node.ConfiguredState}: an administrator took it out of the site's rotation (ADR-012).";
        }

        if (!node.Warm)
        {
            return "This node is starting: its pinned services and its first request are being warmed (ADR-012).";
        }

        // Readiness DOES depend on the store, which is the whole difference
        // from liveness. A load balancer should stop sending traffic here;
        // an orchestrator should not kill the process.
        //
        // <b>Both pools, and the second one was added by the failure gate.</b>
        // Checking only the platform store made this endpoint answer 200
        // while every query answered 503: after the database came back, the
        // catalogue pool reconnected several seconds before the datastore
        // pool did, and for those seconds an orchestrator would have routed
        // traffic to a server that could not serve it. A readiness probe
        // that is green while the serving path is red is worse than none —
        // it is the signal something acts on.
        //
        // <b>Only the datastore, not every registered source.</b> The
        // datastore is mandatory (ADR-019) and every hosted layer needs it;
        // a registered source being down should make its own layers fail,
        // not take the server out of rotation.
        try
        {
            await catalog.ListLayersAsync(cancellation).ConfigureAwait(false);

            await using NpgsqlCommand probe = datastore.CreateCommand("select 1");
            await probe.ExecuteScalarAsync(cancellation).ConfigureAwait(false);

            return null;
        }
        catch (NpgsqlException e)
        {
            return e.Message;
        }
    }

    private static void ConfigureKestrel(
        WebApplicationBuilder builder,
        HostSettings settings,
        Graticula.Host.Pki.ClientCertificateSettings? clientCertificates = null)
    {
        /*
          <b>ADR-014 §2b: a replacement must not need a restart.</b> Only when the operator
          supplied the path -- a generated development certificate is rotated by deleting it
          and restarting, and watching it would mean this server reacting to its own writes.

          <b>Here rather than beside the certificate it watches, and that is not tidiness.</b>
          It was written inside the `Listen` callback, next to the load. That callback is a
          Kestrel *options* callback: it runs when the container resolves `KestrelServerImpl`,
          which is **after** `builder.Build()` has sealed the service collection -- so
          `AddSingleton` threw `The service collection cannot be modified because it is
          read-only` and the process died before it listened on anything.

          <b>Every deployment that sets a certificate path, and no development machine.</b>
          The dev servers generate their certificate, so they never took this branch and
          started perfectly all the way through the change. It was found by
          [tools/rotate-rehearsal.sh](../../tools/rotate-rehearsal.sh) on the first run, and
          the unit test for the same feature could not have found it: the test builds its own
          Kestrel and copies this line, so it proved the line rather than the wiring.
        */
        if (settings.RequireHttps && settings.CertificatePath is { } watched)
        {
            builder.Services.AddSingleton<IHostedService>(services =>
                new CertificateReload(
                    watched,
                    settings.CertificatePassword,
                    services.GetRequiredService<ILogger<CertificateReload>>()));
        }

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;

            kestrel.Listen(settings.ListenAddress, settings.Port, listen =>
            {
                if (!settings.RequireHttps)
                {
                    return;
                }

                X509Certificate2 certificate = settings.CertificatePath is { } path
                    ? X509CertificateLoader.LoadPkcs12FromFile(path, settings.CertificatePassword)
                    : ServerIdentity.LoadOrCreate(settings.HostName, settings.StatePath);

                // <b>ADR-017 §3.4 step 1</b>: this is the only place the serving certificate
                // exists, so it is the only place that can tell `/admin/health` when it
                // expires. Walked 2026-08-27 and the health route said nothing about a
                // certificate while the process held one — *everything stopped at 03:14* is
                // the one outage with a date known in advance.
                ServingCertificate.Presenting(certificate);

                listen.UseHttps(https =>
                {
                    // <b>A selector rather than a certificate -- ADR-014 §2b, condition 1.</b>
                    // Kestrel reads `ServerCertificate` once when the listener is built, so a
                    // rotation with it set means a new listener, which means a restart, which
                    // evicts every warm service context ADR-007 §4.4 exists to keep. The
                    // selector is consulted on **every** handshake, so replacing what it
                    // returns is the whole of the rotation, and connections already open
                    // finish on the certificate they started with.
                    //
                    // Never null in practice: this branch runs only when HTTPS is required,
                    // and `Presenting` was called on the line above. The fallback is what
                    // keeps a bug here from being an unhandled exception inside a handshake.
                    https.ServerCertificateSelector =
                        (_, _) => ServingCertificate.Current ?? certificate;

                    // ADR-014 §2e: platform defaults rather than a hand-written
                    // cipher list. A hand-rolled list is correct on the day it
                    // is written and wrong two years later, and the platform is
                    // maintained by people who track this full time.
                    https.SslProtocols = System.Security.Authentication.SslProtocols.None;

                    // <b>ADR-315 §5.2 and §5.8: a client certificate asked for at the handshake</b>, never by
                    // renegotiation, so TLS 1.3 and HTTP/2 stay. `Allow` takes whatever is presented and leaves the
                    // check to the sign-in route; `Require` checks the chain here, against this deployment's
                    // authorities alone — the platform's own check would consult the machine's store instead.
                    if (clientCertificates is { Mode: not Graticula.Host.Pki.ClientCertificateMode.Off } asked)
                    {
                        bool require = asked.Mode == Graticula.Host.Pki.ClientCertificateMode.Require;
                        https.ClientCertificateMode = require
                            ? Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.RequireCertificate
                            : Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.AllowCertificate;
                        https.ClientCertificateValidation = (certificate, _, _) =>
                            !require
                            || kestrel.ApplicationServices.GetRequiredService<Graticula.Host.Pki.ClientCertificates>()
                                .Refusal(certificate) is null;
                    }
                });

                // HTTP/2 is not optional: Q-78 put gRPC in scope, and it
                // requires it. Native termination gives us h2 directly.
                listen.Protocols = HttpProtocols.Http1AndHttp2;
            });
        });
    }

    private static void MapEndpoints(WebApplication app)
    {
        // ADR-012 phase 0 item 12: ArcGIS Server's documented load-balancer check, from the same readiness, so a template
        // written for an ArcGIS site's balancer (an F5 monitor, an ALB target group) works unchanged.
        app.MapMethods("/rest/info/healthcheck", ["GET", "POST"], async (
            IAdminCatalog catalog,
            [FromKeyedServices(DatastorePool)] NpgsqlDataSource datastore,
            SiteNode node,
            StoreFailover failover,
            CancellationToken cancellation) =>
        {
            string? reason = await NotReadyAsync(catalog, datastore, node, cancellation, failover).ConfigureAwait(false);

            return reason is null
                ? Results.Ok(new { success = true })
                : Results.Json(
                    new { success = false, error = new { code = 503, message = reason, details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        app.MapGet("/healthz/ready", async (
            IAdminCatalog catalog,
            [FromKeyedServices(DatastorePool)] NpgsqlDataSource datastore,
            SiteNode node,
            StoreFailover failover,
            CancellationToken cancellation) =>
        {
            // ADR-319 §5.5: a named state of its own, so a balancer or a script tells *the store is failing over* from
            // every other reason without parsing a sentence.
            if (failover.NotReadyReason is { } failingOver)
            {
                return Results.Json(
                    new { status = "not-ready", state = StoreFailover.ReadinessState, reason = failingOver },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            string? reason = await NotReadyAsync(catalog, datastore, node, cancellation, failover).ConfigureAwait(false);

            return reason is null
                ? Results.Ok(new { status = "ready" })
                : Results.Json(new { status = "not-ready", reason }, statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        // ADR-015 §4 has clients discovering how to authenticate here.
        //
        // <b>It pointed at /rest/auth/login until 2026-08-19, and that was a
        // promise this server could not keep.</b> An ArcGIS client reads this
        // field and posts a form with `username`; /rest/auth/login speaks JSON and
        // wants `name`, so the client's sign-in failed with a credential error
        // about a credential that was correct. ArcGIS Pro found it in one attempt.
        // The endpoint it names now exists and speaks the client's vocabulary.
        //
        // <b>`owningSystemUrl` since 2026-09-15</b>: the portal at /sharing/rest is this same origin, and a
        // client signed in to it exchanges its token at /rest/generateToken (AuthEndpoints.TryExchangeAsync)
        // rather than prompting again. Named only with the exchange in place: without it, an SDK that reads
        // the field asks for an exchange the server refuses, and sign-in that worked would stop working.
        // GET or POST here and on the directory routes below, since 2026-10-16 (D-46 instance 19):
        // Esri's server answers both, and a client that reads documents by POST stopped at a 405.
        //
        // <b>`/services/rest/info` answers the same, since 2026-10-31</b> (ADR-181 condition 1): ArcGIS Pro, adding an
        // ImageServer layer, asks it once on the way in — it derives its SOAP root from the REST address, and this server
        // has no instance name (`/arcgis`) in front of `/rest`, so it lands at `/services/rest/info` where Esri's own lands
        // at `/arcgis/rest/info` (measured through a recording relay against both). It was the one refused request left.
        // ADR-299 condition 2: ArcGIS Pro is told the portal it publishes to, `/studio`, and everyone else the root as
        // before — PortalEndpoints.OwningPortal.cs says why the answer depends on the caller.
        app.MapMethods("/services/rest/info", ["GET", "POST"], (HttpContext context) => Results.Ok(
            FeatureServerMetadataWriter.ServerInfo(
                PortalEndpoints.TokenServicesUrl(context),
                PortalEndpoints.OwningSystemUrl(context))));
        // ADR-299: `soapUrl` where publishing from Pro is on, as a federated ArcGIS Server writes it.
        app.MapMethods("/rest/info", ["GET", "POST"], (HttpContext context) => Results.Ok(
            FeatureServerMetadataWriter.ServerInfo(
                PortalEndpoints.TokenServicesUrl(context),
                PortalEndpoints.OwningSystemUrl(context),
                PortalEndpoints.PublishingFromPro(context.RequestServices.GetRequiredService<IConfiguration>())
                    ? $"{context.Request.Scheme}://{context.Request.Host}/arcgis/services"
                    : null)));

        // <b>Who the server takes the caller to be, since 2026-11-08</b> (ADR-077 condition 5). ArcGIS Field Maps asks it
        // twice right after it reads a feature layer it might collect into, and with a 404 it never offered Collect.
        // The shape is measured, not guessed: Esri's sample server answers `{"user":{}}` to an anonymous caller and
        // `{"user":{"username","roles","privilege":"User"}}` to its public sample user. `privilege` is that measured
        // value for everyone — what Esri's server says for an administrator was not observed, so it is not invented.
        app.MapMethods("/rest/self", ["GET", "POST"], (HttpContext context) =>
        {
            RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
            return current.Principal.IsAnonymous
                ? Results.Ok(new { user = new { } })
                : Results.Ok(new
                {
                    user = new
                    {
                        username = current.Principal.Name,
                        roles = current.Authorization.Roles.Select(r => AdminEndpoints.RoleLabel(context, r)).ToArray(),
                        privilege = "User",
                    },
                });
        });

        // <b>The origin itself answers, and until 2026-08-17 it did not.</b> Nothing
        // was mapped to "/", so typing the server's address produced an empty 404 —
        // no status line, no hint, nothing to click. The owner hit exactly that:
        // every link in this product carries a path, and the one thing a person types
        // is the host.
        //
        // <b>It redirects to the services directory rather than to the console</b>,
        // and that ordering is the product's own claim. ADR-023's browsable directory
        // at the ArcGIS URL is the compatibility surface an administrator arriving
        // from ArcGIS Server expects to find, and Q-07's promise is that their client
        // works — so the front door is the thing a client would ask for. The console
        // is one link away from there.
        //
        // 302 rather than 301: a permanent redirect is cached by browsers past the
        // point where anybody can change their mind about what the root is for.
        app.MapGet("/", (HttpContext context) =>
            // <b>A page, not a redirect, while Pro's publishing calls are recorded</b> (dev, ADR-191 condition 2): the
            // Share pane asks the portal's root dozens of times and throws "Could not determine encoding" reading a 302
            // with no body; this answers 200 in UTF-8 and still takes a browser to the directory.
            context.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Graticula:ProPublishCapture")
                ? Results.Content(
                    "<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0; url=/rest/services?f=html\">"
                    + "<title>Graticula</title><p><a href=\"/rest/services?f=html\">Services</a> · <a href=\"/studio/\">Studio</a>",
                    "text/html; charset=utf-8")
                : Results.Redirect("/rest/services?f=html", permanent: false));

        // <b>The site's icon, at the address every browser asks for unprompted</b> — UX sweep 2026-10-19:
        // `/favicon.ico` answered 404 on every page, a console error each time. The directory names
        // `/favicon.svg` in its head; `/favicon.ico` serves the same SVG, which current browsers draw by
        // its type rather than its extension.
        app.MapGet("/favicon.svg", () => Results.Text(RestDirectory.Favicon, "image/svg+xml"));
        app.MapGet("/favicon.ico", () => Results.Text(RestDirectory.Favicon, "image/svg+xml"));

        // The root: registered services, the folders, and the system services.
        app.MapMethods("/rest/services", ["GET", "POST"], (
            HttpContext context,
            CatalogFallback catalog,
            PostgresSystemServices system,
            ICoverageCatalog coverages,
            CancellationToken cancellation) =>
            CatalogueAsync(context, catalog, system, coverages, null, cancellation))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // Everything the datastore owns. The literal segment is more specific
        // than {layerName}, so routing prefers it — and it is matched
        // case-insensitively, which is why a client sending ArcGIS's own
        // capitalised "Hosted" reaches the same place.
        app.MapMethods($"/rest/services/{FeatureServerMetadataWriter.HostedFolder}", ["GET", "POST"], (
            HttpContext context,
            CatalogFallback catalog,
            PostgresSystemServices system,
            ICoverageCatalog coverages,
            CancellationToken cancellation) =>
            CatalogueAsync(
                context, catalog, system, coverages,
                FeatureServerMetadataWriter.HostedFolder, cancellation))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>Any folder's own directory.</b> Added 2026-08-17 with named folders: the two
        // literal routes above covered the two folders that could exist, so browsing
        // /rest/services/turkiye answered nothing at all while the root advertised it — a
        // folder a client could see and not open. The literals stay because a literal segment
        // beats a parameter in routing and both carry their own comment.
        app.MapMethods("/rest/services/{folder}", ["GET", "POST"], (
            HttpContext context,
            CatalogFallback catalog,
            PostgresSystemServices system,
            string folder,
            ICoverageCatalog coverages,
            CancellationToken cancellation) =>
            CatalogueAsync(context, catalog, system, coverages, folder, cancellation))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // Where the system services live. ArcGIS puts the geometry service in a
        // Utilities folder and every client that looks for one looks there.
        app.MapMethods("/rest/services/Utilities", ["GET", "POST"], (
            HttpContext context,
            CatalogFallback catalog,
            PostgresSystemServices system,
            ICoverageCatalog coverages,
            CancellationToken cancellation) =>
            CatalogueAsync(context, catalog, system, coverages, "Utilities", cancellation))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>Two URL spaces, and a layer answers on exactly one.</b> Hosted
        // services live under the folder; registered ones live at the root. A
        // hosted layer asked for at the root is redirected rather than served,
        // so the separation is a fact about the server and not a convention
        // clients may ignore.
        // <b>Any folder, since 2026-08-17.</b> This was two literal prefixes — the root and
        // `hosted` — so a service in any other folder had no route at all: the owner's
        // `turkiye` folder would have answered 404 while the catalogue happily listed it.
        // `{folder}` is a parameter, and a literal segment beats a parameter in routing, so
        // the hosted and Utilities routes registered above still win where they apply.
        foreach (string prefix in (string[])["/rest/services", "/rest/services/{folder}"])
        {
            // <b>{layerId}, not /0.</b> Every route in this server ended in a
            // literal zero until 2026-08-15, because one published layer was one
            // service and there could never be a layer 1. A service is a
            // container of layers, so the number is now real.
            // <b>GET or POST, as the ImageServer and MapServer documents already were — D-139's
            // missed third face.</b> The ArcGIS API for Python reads every service and layer document
            // by POST and falls back to GET only when the refusal says "Method Not Allowed"; V-53's
            // envelope says it in other words, so `FeatureLayerCollection(url)` stopped dead on a 405
            // (measured 2026-10-14, arcgis 2.4.3). These read nothing from a body but `f`, which falls
            // back to the Accept header and answers JSON.
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer", ["GET", "POST"], ServiceMetadataAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>All Layers and Tables, and a real client asks for it before the individual
            // layers.</b> Registered before the `{layerId:int}` route only for readability —
            // `layers` is not an integer, so the two cannot collide. ADR-057 condition 5 found
            // this by pointing Esri's own JavaScript API at a grouped service: it read the
            // service document, asked for this, got a 404 and abandoned the service.
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/layers", ["GET", "POST"], AllLayersAsync)
                .Governed(SharingGovernedExtensions.ByService);

            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}", ["GET", "POST"], LayerMetadataAsync)
                .Governed(SharingGovernedExtensions.ByService);

            app.MapGet($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/query", QueryAsync)
                .Governed(SharingGovernedExtensions.ByService);

            app.MapPost($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/query", QueryAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // queryTopFeatures — the first features of each group, answered by the query above with `topFilter`, so
            // every format, count and id list it serves is the query's own (the ArcGIS gap review, 2026-10-17).
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/queryTopFeatures", ["GET", "POST"],
                    (HttpContext context, string serviceName, int layerId, CatalogFallback catalog, ServiceContexts contexts,
                        ILoggerFactory loggerFactory, HostSettings settings, IProjector projector, DatumShiftNotices datumShifts,
                        CancellationToken cancellation) =>
                    {
                        context.Items[TopFeaturesKey] = true;
                        return QueryAsync(context, serviceName, layerId, catalog, contexts, loggerFactory, settings, projector,
                            datumShifts, cancellation);
                    })
                .Governed(SharingGovernedExtensions.ByService);

            // <b>queryBins — ADR-309 §4.</b> The layer's features divided into bins of a numeric or date field. It is the
            // layer query's own handler (the filters, the budget and the provider are the query's), told by this mark to
            // read `bin` and answer buckets.
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/queryBins", ["GET", "POST"],
                    (HttpContext context, string serviceName, int layerId, CatalogFallback catalog, ServiceContexts contexts,
                        ILoggerFactory loggerFactory, HostSettings settings, IProjector projector, DatumShiftNotices datumShifts,
                        CancellationToken cancellation) =>
                    {
                        context.Items[BinsKey] = true;
                        return QueryAsync(context, serviceName, layerId, catalog, contexts, loggerFactory, settings, projector,
                            datumShifts, cancellation);
                    })
                .Governed(SharingGovernedExtensions.ByService);

            // <b>The service's own query — V-82, 2026-09-23.</b> Several layers in one request, each
            // answered by the layer query above on a request of its own (ServiceQuery), so there is one
            // implementation of what a query means.
            app.MapMethods(
                $"{prefix}/{{serviceName}}/FeatureServer/query",
                ["GET", "POST"],
                (HttpContext context,
                 string serviceName,
                 CatalogFallback catalog,
                 ServiceContexts contexts,
                 ILoggerFactory loggerFactory,
                 HostSettings settings,
                 IProjector projector,
                 DatumShiftNotices datumShifts,
                 CancellationToken cancellation) =>
                    ServiceQuery.RunAsync(
                        context,
                        serviceName,
                        catalog,
                        (layer, layerId) => QueryAsync(
                            layer, serviceName, layerId, catalog, contexts, loggerFactory, settings,
                            projector, datumShifts, cancellation),
                        cancellation))
                .Governed(SharingGovernedExtensions.ByService);

            // <b>One feature by its id — D-298, 2026-10-16.</b> ArcGIS's Feature resource, answered by the
            // layer query above on a request of its own (FeatureResource), as the service's query is.
            app.MapMethods(
                $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/{{objectId:long}}",
                ["GET", "POST"],
                (HttpContext context,
                 string serviceName,
                 int layerId,
                 long objectId,
                 CatalogFallback catalog,
                 ServiceContexts contexts,
                 ILoggerFactory loggerFactory,
                 HostSettings settings,
                 IProjector projector,
                 DatumShiftNotices datumShifts,
                 CancellationToken cancellation) =>
                    FeatureResource.RunAsync(
                        context,
                        layerId,
                        objectId,
                        (layer, id) => QueryAsync(
                            layer, serviceName, id, catalog, contexts, loggerFactory, settings,
                            projector, datumShifts, cancellation),
                        cancellation))
                .Governed(SharingGovernedExtensions.ByService);

            // <b>The same query under the map face's address — 2026-09-15.</b> The Maps SDK's
            // MapImageLayer sends a sublayer's pop-up and table queries to
            // `MapServer/{id}/query`, and that was a 404, so a map drawn by `export` could not be
            // clicked on. The layer number means the same layer on both faces, so this is the one
            // handler under a second route rather than a second implementation of it.
            app.MapGet($"{prefix}/{{serviceName}}/MapServer/{{layerId:int}}/query", QueryAsync)
                .Governed(SharingGovernedExtensions.ByService);

            app.MapPost($"{prefix}/{{serviceName}}/MapServer/{{layerId:int}}/query", QueryAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>ADR-052 §3.13.</b> Turns a field, a method and a class count into a renderer,
            // which is the half of symbology this server could read and not author.
            GenerateRendererEndpoints.Map(app, prefix);

            // ADR-369: VersionManagementServer, on a service its owner has versions turned on for.
            VersionManagementEndpoints.Map(app, prefix);

            // ADR-370: the utility or trace network of a hosted service that has one.
            Graticula.Host.Network.UtilityNetworkEndpoints.Map(app, prefix);
            Graticula.Host.Network.ParcelFabricEndpoints.Map(app, prefix);

            // ADR-378: the linear referencing system of one that has it.
            Graticula.Host.Network.LinearReferencingEndpoints.Map(app, prefix);

            app.MapPost(
                $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/applyEdits",
                ApplyEditsAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>The service's own applyEdits — 2026-09-15.</b> ArcGIS Runtime and Field Maps write a
            // feature and its related records in one call to the service, and this was 405.
            app.MapPost(
                $"{prefix}/{{serviceName}}/FeatureServer/applyEdits",
                ServiceApplyEditsAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>Offline sync — ADR-288.</b> createReplica, synchronizeReplica, unRegisterReplica and the replicas
            // resources, which take the service's and each layer's document from the routes above and apply an upload
            // through the service's applyEdits above, so there is one implementation of each.
            OfflineReplicaEndpoints.Map(app, prefix, new ReplicaFaces(
                (inner, name) => ServiceMetadataAsync(
                    inner, name, inner.RequestServices.GetRequiredService<CatalogFallback>(),
                    inner.RequestServices.GetRequiredService<ServiceContexts>(), inner.RequestServices.GetRequiredService<HostSettings>(),
                    inner.RequestServices.GetRequiredService<IProjector>(), inner.RequestAborted),
                (inner, name, layerId) => LayerMetadataAsync(
                    inner, name, layerId, inner.RequestServices.GetRequiredService<CatalogFallback>(),
                    inner.RequestServices.GetRequiredService<ServiceContexts>(),
                    inner.RequestServices.GetRequiredService<PostgresRelationshipCatalog>(),
                    inner.RequestServices.GetRequiredService<HostSettings>(), inner.RequestServices.GetRequiredService<IProjector>(),
                    inner.RequestAborted),
                (inner, name) => ServiceApplyEditsAsync(
                    inner, name, inner.RequestServices.GetRequiredService<CatalogFallback>(),
                    inner.RequestServices.GetRequiredService<LayerConnections>(), inner.RequestServices.GetRequiredService<ServiceContexts>(),
                    inner.RequestServices.GetRequiredService<IAuditLog>(), inner.RequestAborted)));

            // <b>Three of the ArcGIS layer and service operations a client calls around editing —
            // 2026-09-15.</b> All three were 404: Pro's field calculator and scripts use
            // `calculate`, a where builder checks its clause with `validateSQL`, and a form reads
            // every domain of a service at once with `queryDomains`.
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/validateSQL", ["GET", "POST"], ValidateSqlAsync)
                .Governed(SharingGovernedExtensions.ByService);
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/queryDomains", ["GET", "POST"], QueryDomainsAsync)
                .Governed(SharingGovernedExtensions.ByService);
            app.MapMethods($"{prefix}/{{serviceName}}/FeatureServer/queryDataElements", ["GET", "POST"], QueryDataElementsAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // ADR-312: a layer's contingent values, and every layer's at once — ContingentValueEndpoints.cs.
            ContingentValueEndpoints.Map(app, prefix);

            // ADR-374: an image, a video or a depth picture of an oriented imagery layer's feature.
            OrientedImagery.OrientedImageryEndpoints.Map(app, prefix, (inner, service, id, stop) => QueryAsync(
                inner, service, id, inner.RequestServices.GetRequiredService<CatalogFallback>(),
                inner.RequestServices.GetRequiredService<ServiceContexts>(), inner.RequestServices.GetRequiredService<ILoggerFactory>(),
                inner.RequestServices.GetRequiredService<HostSettings>(), inner.RequestServices.GetRequiredService<IProjector>(),
                inner.RequestServices.GetRequiredService<DatumShiftNotices>(), stop));
            app.MapPost($"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/calculate", CalculateAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>The three single-operation endpoints ArcGIS also offers.</b>
            // applyEdits is the one a modern client uses and the only one that
            // can be transactional across operations, but plenty of tooling —
            // older ArcGIS clients, scripts, anything written against the
            // 10.x documentation — posts to these instead and gets a 404 from a
            // server that can do exactly what was asked. They are thin: each
            // rewrites its own parameter into the batch applyEdits already
            // takes, so there is one writer, one audit path and one place where
            // rollback is decided.
            foreach ((string route, EditOperation operation) in
                ((string, EditOperation)[])
                [
                    ("addFeatures", EditOperation.Add),
                    ("updateFeatures", EditOperation.Update),
                    ("deleteFeatures", EditOperation.Delete),
                ])
            {
                EditOperation which = operation;

                app.MapPost(
                    $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/{route}",
                    (HttpContext context,
                     string serviceName,
                     int layerId,
                     CatalogFallback catalog,
                     LayerConnections connections,
                     ServiceContexts contexts,
                     IAuditLog audit,
                     CancellationToken cancellation) =>
                        ApplyEditsAsync(
                            context, serviceName, layerId, catalog, connections, contexts,
                            audit, cancellation, which))
                    .Governed(SharingGovernedExtensions.ByService);
            }
        }

        VectorTileEndpoints.Map(app);
        VectorTileExportEndpoints.Map(app);  // ADR-098: exportTiles, its job and its package
        AttachmentEndpoints.Map(app);
        RelationshipEndpoints.Map(app);
        Graticula.Host.Forms.FormEndpoints.Map(app);  // ADR-287: forms as items, published to hosted layers
        Notebooks.NotebookEndpoints.Map(app);  // ADR-385: notebooks run here
        Notebooks.Remote.NotebookLinkEndpoints.Map(app);  // ADR-397: and on machines that join by address
        Workflows.WorkflowEndpoints.Map(app);  // ADR-387: the jobs of workflows
        Quality.QualityEndpoints.Map(app);  // ADR-403: the runs of data quality checks
        Reports.ReportEndpoints.Map(app);  // ADR-404: the runs of scheduled reports and their files
        Graticula.Host.Field.FieldEndpoints.Map(app);  // ADR-398: where people are
        Notifications.NotificationEndpoints.Map(app);  // ADR-400: what members are told
        Notifications.AccountMailEndpoints.Map(app);
        Knowledge.KnowledgeEndpoints.Map(app);  // ADR-388: what is in knowledge graphs
        GeometryServerEndpoints.Map(app);
        Graticula.Host.Geocoding.GeocodeServerEndpoints.Map(
            app, app.Services.GetService<Graticula.Host.Geocoding.GeocoderSettings>());  // ADR-258: absent unless configured
        Graticula.Host.Routing.RoutingNaServerEndpoints.Map(
            app, app.Services.GetService<Graticula.Host.Routing.RoutingSettings>());  // ADR-323: absent unless configured
        Graticula.Host.Geocoding.GeocodeServerEndpoints.MapLocators(app);  // ADR-326: point-address locators, items made at run time
        HostedDataEndpoints.Map(app);
        OAuthEndpoints.Map(app);
        Graticula.Host.Mcp.McpEndpoints.Map(app);  // ADR-341: AI clients over the Model Context Protocol
        Graticula.Host.Assistant.AssistantEndpoints.Map(app);  // ADR-346: the assistant inside Studio
        ArcGisAdminEndpoints.Map(app);
        TenantEndpoints.Map(app);
        PartnershipEndpoints.Map(app);
        OrganizationProfileEndpoints.Map(app);
        ContentElsewhereEndpoints.Map(app);

        // ADR-105: ArcGIS's uploads/upload and append on a hosted layer, over Update data's engine (ADR-103).
        ArcGisAppendEndpoints.Map(app);
        OfflineReplicaEndpoints.MapAdmin(app);
        VersionManagementEndpoints.MapAdmin(app);
        Graticula.Host.Network.UtilityNetworkEndpoints.MapAdmin(app);
        Graticula.Host.Network.ParcelFabricEndpoints.MapAdmin(app);
        Graticula.Host.Network.LinearReferencingEndpoints.MapAdmin(app);

        // ADR-107: a layer taken away as a GeoPackage, a zipped shapefile or an Excel workbook.
        LayerExportEndpoints.Map(app);

        // ADR-106: the same layers as a job — several at once, a file kept for a day, a download of its own.
        FeatureExportEndpoints.Map(app);

        // ADR-222: the analysis tools, where a portal's helperServices.analysis says they are.
        AnalysisEndpoints.Map(app);
        ToolboxEndpoints.Map(app);
        RasterFunctions.RasterFunctionEndpoints.Map(app);

        // ADR-322: network analysis services, published from a line layer and served as NAServers.
        Graticula.Host.Network.NetworkServiceEndpoints.Map(app);
        Graticula.Host.Network.NaServerEndpoints.Map(app);
        // ADR-325: the raster analysis service, where a portal's helperServices.rasterAnalytics says it is.
        RasterAnalysisEndpoints.Map(app);
        ServiceSourcesEndpoints.Map(app);

        // ADR-265: the print service, where a portal's helperServices.printTask says it is.
        PrintEndpoints.Map(app);

        // ADR-288 section 11a, D-404: the offline packaging service, where ArcGIS Pro and Map Viewer make preplanned map areas.
        OfflinePackagingEndpoints.Map(app);

        // <b>Outside /rest/services, deliberately.</b> Every surface above is
        // ArcGIS-shaped and lives under that prefix; WFS is a different protocol
        // with a different discovery document, and a client pastes one address for
        // the whole server rather than one per service (ADR-039 §5).
        WfsEndpoints.Map(app);
        // ADR-269: a scene layer package served as a SceneServer.
        SceneServerEndpoints.Map(app);
        Graticula.Host.Streams.StreamServerEndpoints.Map(app);  // ADR-324: stream services, fed over HTTP
        Graticula.Host.Streams.StreamRulesEndpoints.Map(app);  // ADR-381: what a stream does with what it receives
        WmsEndpoints.Map(app);
        MapServerEndpoints.Map(app);
        ExportOutputs.Map(app);
        BackupEndpoints.Map(app);

        // ADR-012 phase 0 item 6: the site's machines.
        SiteEndpoints.Map(app);
        StoreEndpoints.Map(app);
        ThumbnailEndpoints.Map(app);
        ImageServerEndpoints.Map(app);
        KmlEndpoints.Map(app);
        LogEndpoints.Map(app);
        CoverageAdminEndpoints.Map(app);
        ServiceUsageEndpoints.Map(app);
        OgcFeaturesEndpoints.Map(app);

        // <b>The standard tile faces — ADR-097.</b> OGC API Tiles beside OGC API Features, WMTS beside WFS
        // and WMS, and TileJSON as the Web Mercator tileset's alternate; every tile they serve goes through
        // `VectorTileEndpoints.ServeTileAsync`, so the three faces share one cache and one set of bytes.
        OgcTilesEndpoints.Map(app);
        WmtsEndpoints.Map(app);

        // ADR-174: the geometry service's operations as OGC API Processes, under its sharing.
        OgcProcessesEndpoints.Map(app);

        // ADR-175: the layers WMS draws, as OGC API Maps collections, drawn by WMS's own renderer.
        OgcMapsEndpoints.Map(app);

        // <b>OGC API Styles — ADR-176.</b> Read-only, over the styles the tile faces already serve: a service's stored
        // Mapbox styles and its layers' own symbology as Mapbox and SLD, found by the tile faces' own rule.
        OgcStylesEndpoints.Map(app);

        // <b>OGC API Records — ADR-177.</b> A searchable catalogue of the portal's items, read from the portal's own
        // listing so a record exists exactly when the portal would show its item to the same caller.
        OgcRecordsEndpoints.Map(app);

        // <b>The portal surface, and it is here for one reason.</b> ArcGIS Pro's
        // server connection wants a SOAP catalogue this product has never scoped;
        // its portal connection wants the ArcGIS REST API, which is what everything
        // else here already is. ADR-040.
        app.MapPortal();
        app.MapPortalAdmin(); // ADR-382: announcements — PortalAdminEndpoints.cs

        app.MapAuth();
        app.MapAdmin();
        app.MapPost("/rest/setup", AuthEndpoints.SetupAsync);

        // The only way a browser gets a session. See Authentication.CookieToken
        // for why that session can only read.
        app.MapGet("/rest/login", async (HttpContext context, IIdentityProviderStore providers, CancellationToken cancellation) =>
            Results.Content(
                RestDirectory.SignIn(
                    context.Request.Query["return"].ToString(),
                    context.Request.Query["failed"].ToString() switch
                    {
                        "" => null,
                        // ADR-201: the password was right, and the account asks for a code.
                        "code" => "Your name and password were right. This account also asks for a code from its "
                            + "authenticator app, or a recovery code: type the password again with the code.",
                        // ADR-201 condition 2: required and not set up. A secret is never put in an address, so it is set
                        // up where the page keeps the password while the app is scanned.
                        "setup" => "Your name and password were right. Your organisation requires a second factor, and "
                            + "this account has none yet: sign in to the console once (/) to set one up, then come back.",
                        _ => "The name or password is incorrect.",
                    },

                    // ADR-088: a way in through each provider an operator configured and left on.
                    [.. (await providers.ListAsync(cancellation).ConfigureAwait(false))
                        .Where(p => Graticula.Host.Oidc.OidcEndpoints.IsButton(context, p))
                        .Select(p => (Graticula.Host.Oidc.OidcEndpoints.StartPath(p), p.Settings.Name))],
                    [.. (await providers.ListAsync(cancellation).ConfigureAwait(false))
                        .Where(p => p.Settings is { Enabled: true, Kind: "ldap" })
                        .Select(p => p.Settings.Name)],
                    context.Request.Host.Value,

                    // ADR-204 §5e item 16: how a member of another organization signs in, said only where there are others.
                    Graticula.Platform.Tenancy.TenantScope.MultiTenant),
                "text/html; charset=utf-8"));

        Graticula.Host.Oidc.OidcEndpoints.Map(app);
        Graticula.Host.Saml.SamlEndpoints.Map(app);
        Graticula.Host.Pki.PkiEndpoints.Map(app);
        Graticula.Host.Iwa.WindowsSignIn.Map(app);

        app.MapGet("/rest/whoami", async (HttpContext context, TenantDirectory tenants) =>
        {
            // Small, and it earns its place: it is the only way to confirm from
            // outside that a token resolved to the principal it should, and the
            // authentication tests assert against it.
            RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

            // ADR-204: whether this caller runs the system — asked here, where a deployment of one tenant does not ask
            // it on every request — and which organisation the host is.
            bool system = current.IsSystemAdministrator
                || (!Graticula.Platform.Tenancy.TenantScope.MultiTenant && !current.Principal.IsAnonymous
                    && await tenants.HomeOfAsync(current.Principal.Id, context.RequestAborted).ConfigureAwait(false)
                        is { SystemAdministrator: true });
            Graticula.Platform.Tenancy.Tenant? here = context.Features.Get<TenantFeature>()?.Tenant;

            return Results.Ok(new
            {
                systemAdministrator = system,
                outsider = current.Authorization.IsOutsider,
                organisation = here is null ? null : new
                {
                    key = here.Key,
                    name = here.Name,
                    multiTenant = Graticula.Platform.Tenancy.TenantScope.MultiTenant,
                },
                name = current.Principal.Name,
                kind = current.Principal.Kind.ToString(),
                authenticated = !current.Principal.IsAnonymous,
                userType = current.Authorization.UserType,
                roles = current.Authorization.Roles.Select(r => AdminEndpoints.RoleLabel(context, r)),

                // <b>Reported here because this is one of the three calls a caller holding an
                // issued password may make.</b> Without it a console would sign somebody in, paint
                // its screens, and watch every one of them answer 403 — which is what a client sees
                // when a server enforces a rule it does not advertise.
                mustChangePassword = current.MustChangePassword,

                privileges = current.Authorization.Privileges
                    .Select(Authorize.Name).OrderBy(p => p, StringComparer.Ordinal),
            });
        });
    }

    /// <summary>
    /// Lists the services a caller may see, in one folder or at the root.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A filter, not a gate.</b> ADR-018 §3b governs reading by sharing, so
    /// the catalogue lists what this caller may see rather than refusing the
    /// whole endpoint — which is what makes two layers with two audiences
    /// possible.
    /// </para>
    /// <para>
    /// <b>A stopped service is listed for somebody who can administer it and
    /// hidden from everybody else.</b> To a data consumer a stopped service is
    /// indistinguishable from an absent one, and listing it would offer a
    /// service that answers 503 to every click.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Every folder the root advertises: the register, and whatever services name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A union, because the two can disagree and neither is a lie.</b> The register holds
    /// folders that exist while empty — which is why it exists (migration 18) — and a
    /// service's own <c>folder</c> is where that service actually answers. Migration 18 adds
    /// no foreign key between them, so advertising only the register would hide a folder that
    /// serves a URL, and advertising only what services say would lose the empty folder
    /// somebody just made.
    /// </para>
    /// <para>
    /// <b>Reserved names are added last and unconditionally.</b> <c>hosted</c> is where the
    /// next datastore publish goes and <c>Utilities</c> is the geometry service's address; a
    /// directory that stopped listing them because a register row was deleted would be a
    /// directory that disagrees with its own URLs.
    /// </para>
    /// </remarks>
    /// <summary>Whether the register holds this folder.</summary>
    /// <remarks>
    /// <b>Blind means yes.</b> If the platform store cannot be read, a folder whose services
    /// are also unreadable would 404 — turning a store outage into *your folder does not
    /// exist*, which is a worse answer than an empty directory (ADR-026).
    /// </remarks>
    internal static async Task<bool> FolderExistsAsync(
        PostgresLayerCatalog catalog, string folder, CancellationToken cancellation)
    {
        try
        {
            foreach (string named in await catalog.ListFolderNamesAsync(cancellation)
                .ConfigureAwait(false))
            {
                if (named.Equals(folder, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Npgsql.NpgsqlException)
        {
            return true;
        }
    }

    /// <summary>Every folder the directory should advertise.</summary>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="system">The system services.</param>
    /// <param name="services">What the listing already gave.</param>
    /// <param name="blind">
    /// True when the listing came from memory. <b>Then nothing else is asked, and that is the
    /// repair rather than an optimisation</b>: each further read costs one blackholed connect —
    /// about four seconds — and answers what this method already catches and ignores.
    /// [D-127](../../docs/architecture-debt.md).
    /// </param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The folder names.</returns>
    internal static async Task<string[]> FoldersAsync(
        PostgresLayerCatalog catalog,
        PostgresSystemServices system,
        IReadOnlyList<PublishedService> services,
        bool blind,
        CancellationToken cancellation)
    {
        SortedSet<string> names = new(StringComparer.OrdinalIgnoreCase)
        {
            FeatureServerMetadataWriter.HostedFolder,
            "Utilities",
        };

        foreach (PublishedService service in services)
        {
            if (service.Folder is { Length: > 0 } named)
            {
                names.Add(named);
            }
        }

        if (blind)
        {
            // The two reads below would each wait out a connect that is not going to be
            // answered, and the catch under the second one already says what the answer is:
            // the folders named by the services in hand are still the truth about where those
            // services are. Waiting eight seconds to be told that is the cost this removes.
            return [.. names];
        }

        foreach (SystemService service in await system.ListAsync(cancellation).ConfigureAwait(false))
        {
            if (service.Folder is { Length: > 0 } named)
            {
                names.Add(named);
            }
        }

        try
        {
            foreach (string named in await catalog.ListFolderNamesAsync(cancellation)
                .ConfigureAwait(false))
            {
                names.Add(named);
            }
        }
        catch (Npgsql.NpgsqlException)
        {
            // Blind, and the directory still answers — ADR-026. The folders above came from
            // services this caller can already see, so the list is smaller rather than wrong.
        }

        return [.. names];
    }

    /// <summary>How many services each folder holds that this caller can see, for the root page's cards.</summary>
    /// <remarks>
    /// <b>The folder page's own filters, applied to every folder at once.</b> A service counts when it
    /// would be listed there: in that folder, running or seen by an administrator, readable by this
    /// caller, and answering on at least one face. A count that disagreed with the page behind the
    /// card would be worse than no count. Only what the caller can see is counted, so it says nothing
    /// about what is hidden from them.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<string, int>> FolderCountsAsync(
        IReadOnlyList<PublishedService> services,
        PostgresSystemServices system,
        ICoverageCatalog coverages,
        RequestPrincipal current,
        bool seesStopped,
        CancellationToken cancellation,
        Graticula.Host.Geocoding.GeocoderSettings? geocoding = null)
    {
        Dictionary<string, HashSet<string>> named = new(StringComparer.OrdinalIgnoreCase);

        void Add(string? folder, string name)
        {
            if (folder is not { Length: > 0 })
            {
                return;
            }

            if (!named.TryGetValue(folder, out HashSet<string>? held))
            {
                held = new(StringComparer.Ordinal);
                named[folder] = held;
            }

            held.Add(name);
        }

        foreach (PublishedService service in services)
        {
            if ((service.IsRunning || seesStopped)
                && (ServiceFaces.AnswersFeatures(service) || ServiceFaces.AnswersMap(service)
                    || ServiceFaces.AnswersTiles(service))
                && LayerAccess
                    .Evaluate(service.Sharing, service.Owner, current.Principal, current.Authorization, service.SharedWith)
                    .IsAllowed())
            {
                Add(service.Folder, service.QualifiedName);
            }
        }

        foreach (SystemService service in await system.ListAsync(cancellation).ConfigureAwait(false))
        {
            if (LayerAccess.Evaluate(service.Sharing, null, current.Principal, current.Authorization).IsAllowed())
            {
                Add(service.Folder, service.Name);
            }
        }

        // ADR-258: the geocode service, counted by the rule the folder page lists it by.
        if (Graticula.Host.Geocoding.GeocodeServerEndpoints.DirectoryLists(
                geocoding, Graticula.Host.Geocoding.GeocoderSettings.Folder, current))
        {
            Add(Graticula.Host.Geocoding.GeocoderSettings.Folder, Graticula.Host.Geocoding.GeocoderSettings.Name);
        }

        // ADR-265: the print service, which every caller may use and which draws only what each may read.
        Add("Utilities", "Utilities/PrintingTools");

        // ADR-288 section 11a: the offline packaging service, open to describe and asking for a token to run.
        Add("Utilities", "Utilities/OfflinePackaging");

        foreach (PublishedCoverage coverage in await coverages.ListAsync(cancellation).ConfigureAwait(false))
        {
            if ((seesStopped || coverage.Status == ServiceStatus.Started)
                && LayerAccess
                    .Evaluate(coverage.Sharing, coverage.Owner, current.Principal, current.Authorization, coverage.SharedWith)
                    .IsAllowed())
            {
                Add(coverage.Folder, coverage.QualifiedName);
            }
        }

        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string folder, HashSet<string> held) in named)
        {
            counts[folder] = held.Count;
        }

        return counts;
    }

    /// <summary>
    /// Whether the services directory lists a service in <paramref name="folder"/> (null for the root) to this caller:
    /// in that folder, running or seen by somebody who may manage the server, and readable by them.
    /// </summary>
    /// <remarks>
    /// <b>One rule, read by two listings</b> — this directory and the hosting server's admin listing Pro and the ArcGIS
    /// API for Python read (<c>PortalEndpoints.HostingAdminAsync</c>, the ArcGIS veteran's review of 2026-11-02, D).
    /// Lifted out of <see cref="CatalogueAsync"/> unchanged so that the two cannot list different services.
    /// </remarks>
    internal static bool DirectoryLists(PublishedService service, string? folder, RequestPrincipal current, bool seesStopped) =>
        string.Equals(service.Folder ?? string.Empty, folder ?? string.Empty, StringComparison.OrdinalIgnoreCase)
        && (service.IsRunning || seesStopped)
        && LayerAccess
            .Evaluate(service.Sharing, service.Owner, current.Principal, current.Authorization, service.SharedWith)
            .IsAllowed();

    /// <summary>Whether the services directory lists a system service in <paramref name="folder"/> to this caller.</summary>
    internal static bool DirectoryLists(SystemService service, string? folder, RequestPrincipal current) =>
        string.Equals(service.Folder, folder, StringComparison.OrdinalIgnoreCase)
        && LayerAccess
            // <b>No group shares for a system service, and that is a scope statement
            // rather than an omission.</b> `sharing_group_item` references `service`;
            // the Utilities services live in `system_service` and are part of the
            // server rather than somebody's content, so *share this with the planning
            // team* is not a thing to say about the geometry service.
            .Evaluate(service.Sharing, null, current.Principal, current.Authorization)
            .IsAllowed();

    /// <summary>Whether the services directory lists an image service in <paramref name="folder"/> to this caller.</summary>
    internal static bool DirectoryLists(PublishedCoverage coverage, string? folder, RequestPrincipal current, bool seesStopped) =>
        string.Equals(coverage.Folder ?? string.Empty, folder ?? string.Empty, StringComparison.Ordinal)
        && (seesStopped || coverage.Status == ServiceStatus.Started)
        && LayerAccess
            .Evaluate(coverage.Sharing, coverage.Owner, current.Principal, current.Authorization, coverage.SharedWith)
            .IsAllowed();

    private static async Task<IResult> CatalogueAsync(
        HttpContext context,
        CatalogFallback catalog,
        PostgresSystemServices system,
        ICoverageCatalog coverages,
        string? folder,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        /*
          <b>Through the fallback since 2026-08-23, and this directory is where
          [D-127](../../docs/architecture-debt.md)'s first axis was measured.</b> ADR-026's
          degraded serving could resolve one named service and could not list, so every face
          that enumerates went down with the store — and this one went down slowly: the reads
          below are five separate connects, each waiting out about four seconds of a socket
          nothing answers. Concurrently, 45 seconds into an outage, it served 0 of 20 requests
          instantly while the authentication path served 19 of 20 in 13 ms.

          <b>So when the answer is remembered, nothing else is asked.</b> Each read skipped
          below has an answer this method can already give from what it holds, and every one of
          them costs a connect that will not be answered.
        */
        CatalogListing listing = await catalog.ListServicesAsync(cancellation)
            .ConfigureAwait(false);

        if (listing.Services is not { } services)
        {
            return Results.Json(
                new
                {
                    error = new
                    {
                        code = 503,
                        message =
                            "The catalogue is not reachable and this server has no remembered "
                            + "listing to answer from, so it cannot say what it publishes. "
                            + "Retry shortly; see /healthz/ready.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        bool blind = listing.Blind;

        if (blind)
        {
            ServiceLookup.SayAge(context, listing.Age);
        }

        bool seesStopped = current.Authorization.Allows(Privilege.AdminManageServer);

        // <b>Any folder holds services now, and this is the second time this line has been
        // wrong about that.</b> It began as `folder is not null`, which made every non-root
        // folder the hosted one — so /rest/services/Utilities listed all five hosted layers.
        // The fix named the two folders that could hold services, which was true until the
        // owner asked for a third on 2026-08-17. So the comparison is now just the folder
        // against the folder, with no list of which ones are allowed to have contents.
        List<PublishedService> visible =
        [
            .. services.Where(service => DirectoryLists(service, folder, current, seesStopped)),
        ];

        // The folder is advertised at the root whether or not anything in it is
        // visible to this caller. Hiding an empty folder would make its
        // emptiness depend on who is asking, and a client that caches the root
        // would then never look inside it again.
        //
        // <b>Read rather than typed, since 2026-08-17.</b> This was the literal
        // list `["hosted", "Utilities"]`, so a service in any other folder was
        // reachable at its URL and invisible to every client that browses the
        // catalogue — the owner asked for a `turkiye` folder and it would not
        // have appeared here. Migration 18 made folders a register; this reads
        // it, unioned with what the services in hand actually say, so a folder
        // cannot be advertised-but-absent or present-but-hidden.
        //
        // <b>The register is read through the same fallback the services are.</b>
        // A folder list is not authorization-sensitive and must survive a
        // platform-store outage (ADR-026): if the register cannot be read, the
        // folders the visible services name are still the truth about where
        // those services are.
        IReadOnlyList<Graticula.Platform.Catalog.Document> serviceDocuments =
            await DirectoryServices.DocumentsAsync(context, folder, blind, cancellation).ConfigureAwait(false);

        string[] folders = folder is null
            ? await DirectoryServices.FoldersAsync(context, catalog.Catalog!, system, services, serviceDocuments, current, blind, cancellation)
                .ConfigureAwait(false)
            : [];

        List<(string Name, string Type)> systemServices =
            await DirectoryServices.BesideAsync(context, system, serviceDocuments, folder, current, blind, cancellation).ConfigureAwait(false);

        // <b>Which services have tile services is `ServiceFaces.Tileable`, below</b> —
        // hosted, registered PostGIS and DuckDB-read layers since ADR-095 (Q-67 said
        // hosted only). The spatial reference does not decide: a layer keeps the
        // projection it arrived in and the tile path transforms per request (owner
        // correction 2026-08-15, Q-96). Filtering on 3857 here would hide a tile
        // service that works.
        // <b>A folder that is not a folder answers 404, rather than an empty directory.</b>
        // Before the register existed every folder name "existed" and listed nothing, so a
        // typo looked like an empty folder and no client could tell the two apart. The
        // register makes the difference knowable: one it holds lists — empty is a legitimate
        // state for a folder somebody just made — and a name nothing points at is not a
        // folder at all.
        //
        // <b>Not privilege-dependent, deliberately.</b> A registered folder lists for
        // everybody and its contents are already filtered by sharing above. Making a
        // folder's existence depend on who asks is what the comment below warns against.
        // <b>Not asked while blind, and the answer would have been the same.</b>
        // `FolderExistsAsync` already answers *yes* when it cannot read — a 404 about a folder
        // this server cannot look up would be a claim it is in no position to make — so the
        // read buys four seconds and no information.
        if (folder is not null && visible.Count == 0 && systemServices.Count == 0 && !blind
            && !await FolderExistsAsync(catalog.Catalog!, folder, cancellation)
                .ConfigureAwait(false))
        {
            string missing = $"No folder '{folder}'. A folder is created by publishing "
                + "into it, or through POST /admin/folders.";

            return RestDirectory.RefusesAsPage(context.Request)
                ? Results.Content(
                    RestDirectory.Refusal(context.Request.Path, "Not found", missing),
                    "text/html; charset=utf-8",
                    statusCode: 404)
                : Results.Json(
                    new { error = new { code = 404, message = missing, details = Array.Empty<string>() } },
                    statusCode: 404);
        }

        // <b>The tile face's own rule, not a copy of it.</b> This read `IsHosted` until 2026-09-13,
        // which was the same rule until GeoParquet layers gained tiles that day (ADR-066 §9,
        // amended): their VectorTileServer answered and the directory never listed it, so a
        // client browsing for it could not find what a client holding the URL could use.
        // <b>And the owner's switches, since 2026-10-13</b> (D-291): the data deciding a face exists
        // is half of it, and a face turned off answers 404 at its door, so listing it was a broken
        // link and a disclosure ADR-031 condition 2 forbids.
        List<PublishedService> tileable =
        [
            .. visible.Where(ServiceFaces.AnswersTiles),
        ];

        // <b>Every service with a drawable layer also has a MapServer</b>, added
        // 2026-08-20 with ADR-041. A face a client cannot find in the catalogue is a
        // face only somebody who already knew the URL can use, which is the same
        // argument the WFS link on a service page made three commits earlier.
        List<PublishedService> drawable =
        [
            .. visible.Where(ServiceFaces.AnswersMap),
        ];

        List<PublishedService> featured =
        [
            .. visible.Where(ServiceFaces.AnswersFeatures),
        ];

        /*
          <b>Image services, ADR-043, and they are the first entry here that is not a
          second face on a layer.</b> The three above are the same published data under
          three types; a coverage is its own thing with no layer behind it, so it is
          read from its own catalogue and filtered by the same sharing rule rather than
          inheriting one.

          <b>Stopped ones follow the rule the others follow</b> — visible only to
          somebody who may manage the server — so a service an operator switched off
          does not vanish from their own directory.
        */
        // Empty while blind, for the reason the system services are: its catalogue has no
        // memory in front of it, and the wait is the whole of what asking would buy.
        List<PublishedCoverage> imagery = blind
        ?
        []
        :
        [
            .. (await coverages.ListAsync(cancellation).ConfigureAwait(false))
                .Where(c => DirectoryLists(c, folder, current, seesStopped)),
        ];

        List<(string Name, string Type)> everything =
        [
            .. featured.Select(s => (s.QualifiedName, Type: "FeatureServer")),
            .. drawable.Select(s => (s.QualifiedName, Type: "MapServer")),
            .. tileable.Select(s => (s.QualifiedName, Type: "VectorTileServer")),
            .. imagery.Select(c => (c.QualifiedName, Type: "ImageServer")),
            .. systemServices,
        ];

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            // <b>How many services each folder holds, for the root's folder cards</b> — UX sweep
            // 2026-10-19: an empty folder looked the same as a full one. Counted by the rules the
            // folder page lists by, so a card never promises more than the folder shows this reader.
            // Not counted while blind: the system and image catalogues are not read then, and a count
            // missing them would be a wrong number rather than an absent one.
            IReadOnlyDictionary<string, int>? counts = folder is null && !blind
                ? await FolderCountsAsync(
                        services, system, coverages, current, seesStopped, cancellation,
                        context.RequestServices.GetService<Graticula.Host.Geocoding.GeocoderSettings>())
                    .ConfigureAwait(false)
                : null;

            // ADR-322 and ADR-323: the network services and the routing service, counted by the rules their folders list by.
            if (counts is not null)
            {
                Dictionary<string, int> more = new(counts, StringComparer.OrdinalIgnoreCase);
                int networks = (await Network.NetworkServiceEndpoints.VisibleAsync(context, current, cancellation).ConfigureAwait(false)).Count;

                if (networks > 0)
                {
                    more[Network.NaServerEndpoints.Folder] = networks;
                }

                if (Graticula.Host.Routing.RoutingNaServerEndpoints.DirectoryLists(
                        context.RequestServices.GetService<Graticula.Host.Routing.RoutingSettings>(), Graticula.Host.Routing.RoutingSettings.Folder, current))
                {
                    more[Graticula.Host.Routing.RoutingSettings.Folder] = more.GetValueOrDefault(Graticula.Host.Routing.RoutingSettings.Folder) + 1;
                }

                // D-516 and D-529: the stream services the hosted folder lists, and the locators folder's own.
                int streams = DirectoryDocuments.Streams(serviceDocuments, current);
                int locators = DirectoryDocuments.Locators(serviceDocuments, current);

                if (streams > 0)
                {
                    more[DirectoryDocuments.StreamFolder] = more.GetValueOrDefault(DirectoryDocuments.StreamFolder) + streams;
                }

                if (locators > 0)
                {
                    more[DirectoryDocuments.LocatorFolder] = locators;
                }

                counts = more;
            }

            return Results.Content(
                RestDirectory.Folder(
                    context.Request.Path,
                    folder,
                    FeatureServerMetadataWriter.CurrentVersion,
                    folders,
                    everything,

                    // <b>The front door names the other faces — Q-102.</b> A service page
                    // and a layer page have carried these since 2026-08-20 and the root
                    // listing did not, which is the page `/` redirects to: the first thing
                    // an anonymous reader sees advertised one protocol out of four. On the
                    // root only, because a face is a property of the server rather than of
                    // a folder, and repeating them down the tree would say otherwise.
                    folder is null
                        ? [
                            WfsEndpoints.DirectoryLink(null),
                            WmsEndpoints.DirectoryLink(null, null, 0),
                            OgcFeaturesEndpoints.DirectoryLink(null),

                            // ADR-097: the standard tile faces are the server's too.
                            OgcTilesEndpoints.DirectoryLink(),
                            WmtsEndpoints.DirectoryLink(),
                            OgcProcessesEndpoints.DirectoryLink(),
                            OgcMapsEndpoints.DirectoryLink(),

                            // ADR-176: and the styles those tiles are drawn with.
                            OgcStylesEndpoints.DirectoryLink(),

                            // ADR-177: the catalogue of everything above, for a client that searches.
                            OgcRecordsEndpoints.DirectoryLink(),
                        ]
                        : null,
                    counts),
                "text/html; charset=utf-8");
        }

        return Results.Ok(FeatureServerMetadataWriter.Catalogue(
            featured.Select(s => s.Name),
            folders,
            folder,
            tileable.Select(s => s.Name),
            systemServices,
            drawable.Select(s => s.Name),
            imagery.Select(c => c.Name)));
    }

    /// <summary>
    /// The qualified service path out of a directory request path.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>/rest/services/hosted/parcels/FeatureServer/1</c> yields
    /// <c>hosted/parcels</c>, and <c>/rest/services/parcels/FeatureServer</c>
    /// yields <c>parcels</c>. Everything between the directory root and the
    /// service type, whatever the folder depth.
    /// </para>
    /// <para>
    /// <b>Read from the request rather than rebuilt from the model.</b> A layer
    /// carries its bare service name, so composing a URL from it silently drops
    /// the folder — which is how a link to a hosted layer pointed at a
    /// root-folder service that does not exist. The path being answered is the
    /// one thing guaranteed to name the service the caller actually reached.
    /// </para>
    /// </remarks>
    private static string ServicePathOf(PathString path)
    {
        string text = path.Value ?? string.Empty;
        const string root = "/rest/services/";

        int start = text.IndexOf(root, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return string.Empty;
        }

        start += root.Length;

        int end = text.IndexOf("/FeatureServer", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            end = text.IndexOf("/VectorTileServer", start, StringComparison.OrdinalIgnoreCase);
        }

        return end < 0 ? text[start..].Trim('/') : text[start..end].Trim('/');
    }

    /// <summary>
    /// A service's layers and groups, depth-first, with their nesting depth.
    /// </summary>
    /// <remarks>
    /// <b>Depth-first from the roots, not a sort by index.</b> Sorting by index
    /// puts a group's children next to it only while nothing was added
    /// afterwards; a layer published into group 0 after group 5 exists would sit
    /// at the bottom of the list under the wrong heading. Walking the tree is
    /// the only ordering that stays true.
    /// </remarks>
    private static List<(string Label, string Href, int Depth)> LayerTree(
        PublishedService service, string path)
    {
        List<(string Label, string Href, int Depth)> entries = [];

        void Walk(int? parent, int depth)
        {
            foreach (int index in service.ChildrenOf(parent))
            {
                bool isGroup = service.Group(index) is not null;

                entries.Add((
                    Label: NameOf(service, index),
                    Href: $"{path}/{index}",
                    Depth: depth));

                if (isGroup)
                {
                    Walk(index, depth + 1);
                }
            }
        }

        Walk(null, 0);

        // Tables sit in no group, so they follow the tree, as a service document lists them after its layers (ADR-213).
        foreach (PublishedLayer table in service.Tables)
        {
            entries.Add((Label: NameOf(service, table.LayerIndex), Href: $"{path}/{table.LayerIndex}", Depth: 0));
        }

        return entries;
    }

    /// <summary>
    /// Answers a query that asked for something other than features.
    /// </summary>
    /// <remarks>
    /// <b>Every one of these runs the same parsed query through the same
    /// source.</b> A count computed by a different code path from the features
    /// it counts is a count that can disagree with them, and the disagreement
    /// appears only when somebody compares the two.
    /// </remarks>
    private static async Task AlternateShapeAsync(
        HttpContext context,
        PublishedLayer layer,
        LayerDescription described,
        IFeatureSource source,
        FeatureQuery query,
        QueryShape shape,
        bool html,
        CancellationToken cancellation,
        bool pbf = false)
    {
        // <b>Unwrapped, and the slot is held for the whole of it.</b> `LayerConnections` hands out a
        // `BudgetedFeatureSource` (ADR-007 §4.8's connection cap) and the shape queries below are
        // `IFeatureSummaries`'s rather than `IFeatureSource`'s, so the provider itself is needed here.
        // Taking the lease first is what keeps a count inside the bound — a filtered `count(*)` is one
        // of the more expensive statements this server issues, and it is the first thing an ArcGIS
        // client asks for.
        BudgetedFeatureSource? budgeted = source as BudgetedFeatureSource;

        using ConnectionBudget.Lease lease = budgeted is not null
            ? await budgeted.LeaseAsync(cancellation).ConfigureAwait(false)
            : default;

        if (budgeted is not null)
        {
            source = budgeted.Inner;
        }

        if (source is not IFeatureSummaries summaries)
        {
            // <b>Both providers in this build answer these (ADR-066 §5)</b>, so this is a
            // sentence for a third one that does not, rather than an InvalidCastException in a
            // stack trace. A refusal is not kept: the lifetime the caller set describes an answer (D-266).
            context.Response.Headers.Remove(Microsoft.Net.Http.Headers.HeaderNames.CacheControl);
            context.Response.Headers.Remove(Microsoft.Net.Http.Headers.HeaderNames.ETag);
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 501,
                        message =
                            "Counts, ids, extents and statistics are not implemented by the "
                            + "provider this layer is served by.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status501NotImplemented)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        /*
          <b>Reported to the breaker, because this path is invisible to the decorator it
          just unwrapped.</b> D-131: the shape queries are the provider's own methods, so a
          failure here told the breaker nothing and a `returnCountOnly` during an outage
          kept paying the full four seconds — which is the request an ArcGIS client makes
          first, so it is the one that matters most.

          <b>Nothing is swallowed.</b> `Observe` returns false for a database that
          answered, and a false filter leaves the exception to the middleware unchanged.
        */
        try
        {
            await ShapedAsync(
                    context, layer, described, source, summaries, query, shape, html, cancellation, pbf)
                .ConfigureAwait(false);

            budgeted?.Observe(null);
            return;
        }
        catch (Exception failure) when (budgeted?.Observe(failure) ?? false)
        {
            throw;
        }
    }

    private static async Task ShapedAsync(
        HttpContext context,
        PublishedLayer layer,
        LayerDescription described,
        IFeatureSource source,
        IFeatureSummaries summaries,
        FeatureQuery query,
        QueryShape shape,
        bool html,
        CancellationToken cancellation,
        bool pbf = false)
    {
        switch (shape)
        {
            case QueryShape.Count:
            {
                long count = await source.CountAsync(query, cancellation).ConfigureAwait(false);

                if (pbf)
                {
                    context.Response.ContentType = FeatureCollectionPbfWriter.ContentType;
                    await FeatureCollectionPbfWriter.WriteCountAsync(context.Response.Body, count, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                if (html)
                {
                    await QueryPage
                        .WriteCountAsync(context, layer, described, count, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                // What an ArcGIS client asks before it starts paging.
                await Results.Json(new { count }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            case QueryShape.Ids:
            {
                IReadOnlyList<long> ids = await summaries
                    .ObjectIdsAsync(query, cancellation).ConfigureAwait(false);

                if (pbf)
                {
                    context.Response.ContentType = FeatureCollectionPbfWriter.ContentType;
                    await FeatureCollectionPbfWriter
                        .WriteIdsAsync(context.Response.Body, layer.Definition.IntegerIdentityColumn!, ids, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                if (html)
                {
                    await QueryPage
                        .WriteIdsAsync(context, layer, described, ids, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                await Results.Json(new
                {
                    objectIdFieldName = layer.Definition.IntegerIdentityColumn,
                    objectIds = ids,
                }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            case QueryShape.Extent:
            {
                (Envelope? extent, long count) = await summaries
                    .ExtentAsync(query, cancellation).ConfigureAwait(false);

                int srid = query.OutSrid ?? layer.Definition.Srid;

                if (pbf)
                {
                    context.Response.ContentType = FeatureCollectionPbfWriter.ContentType;
                    await FeatureCollectionPbfWriter
                        .WriteExtentAsync(context.Response.Body, extent, count, srid, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                if (html)
                {
                    await QueryPage
                        .WriteExtentAsync(context, layer, described, extent, count, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                await Results.Json(new
                {
                    count,
                    extent = extent is { } box
                        ? new
                        {
                            xmin = box.MinX,
                            ymin = box.MinY,
                            xmax = box.MaxX,
                            ymax = box.MaxY,
                            spatialReference = new { wkid = srid, latestWkid = srid },
                        }
                        : null,
                }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            default:
            {
                // ADR-309 §4: the same statistics query, grouped by bin.
                if (context.Items[BinRequestKey] is BinRequest binRequest)
                {
                    try
                    {
                        await Results.Json(await QueryBins.AnswerAsync(binRequest, query, summaries, cancellation).ConfigureAwait(false))
                            .ExecuteAsync(context).ConfigureAwait(false);
                    }
                    catch (BinRefusedException refused)
                    {
                        await Results.Json(
                            new { error = new { code = 400, message = refused.Message, details = Array.Empty<string>() } },
                            statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
                    }

                    return;
                }

                IReadOnlyList<IReadOnlyDictionary<string, object?>> rows = await summaries
                    .StatisticsAsync(query, cancellation).ConfigureAwait(false);

                if (html)
                {
                    await QueryPage
                        .WriteStatisticsAsync(context, layer, described, rows, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                // <b>Shaped as features with no geometry, which is what ArcGIS
                // returns.</b> A client reads statistics through the same code
                // path it reads features with; inventing a different envelope
                // would mean every client needed a special case for us.
                await Results.Json(new
                {
                    displayFieldName = string.Empty,
                    fields = FieldsOf(rows),
                    // A date as a number, as in every other answer — V-69.
                    features = rows.Select(r => new
                    {
                        attributes = r.ToDictionary(
                            cell => cell.Key,
                            cell => FeatureServerQueryWriter.EpochMilliseconds(cell.Value) is { } epoch
                                ? (object?)epoch
                                : cell.Value,
                            StringComparer.Ordinal),
                    }),
                }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }
    }

    /// <summary>The field list for a statistics response, from its first row.</summary>
    /// <remarks>
    /// <b>From the row rather than from the request</b>, because the grouping
    /// fields and the computed ones both appear and only the database knows what
    /// type an average of an integer column came back as.
    /// </remarks>
    private static object[] FieldsOf(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        List<object> fields = [];

        foreach (KeyValuePair<string, object?> cell in rows[0])
        {
            fields.Add(new
            {
                name = cell.Key,
                alias = cell.Key,
                type = cell.Value switch
                {
                    null => "esriFieldTypeString",
                    long or int or short => "esriFieldTypeInteger",
                    double or float or decimal => "esriFieldTypeDouble",
                    DateTime => "esriFieldTypeDate",
                    _ => "esriFieldTypeString",
                },
            });
        }

        return [.. fields];
    }

    /// <summary>What sits at an index — a layer's name, a group's, or the number.</summary>
    private static string NameOf(PublishedService service, int index)
    {
        if (service.LayerOrTable(index) is { } layer)
        {
            return $"{layer.Definition.Name} ({index})";
        }

        if (service.Group(index) is { } group)
        {
            return $"{group.Name} ({index}) — group";
        }

        return index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A layer's relationships, in the shape an ArcGIS client reads.
    /// </summary>
    /// <remarks>
    /// <b>Both sides, with the role named.</b> A relationship appears on each
    /// participating layer — a parcel's document lists its owners and the
    /// owners' lists its parcels — and reporting only the ones where this layer
    /// is the origin makes half of them undiscoverable.
    /// </remarks>
    /// <remarks>
    /// <para>
    /// <b>Null when the platform store is unreachable, and empty when there are none —
    /// [ADR-026](../../docs/adr/ADR-026-serving-through-a-platform-store-outage.md)
    /// condition 3.</b> Relationships live only in the platform store, so while blind there is
    /// no way to report them and no remembered copy to report from (Q-95). This method used to
    /// return an empty list for both, and the document could not tell them apart: *reporting
    /// none is a lie by omission unless the caller is told*. The remark that used to sit here
    /// said the caller was told by <c>catalogStale</c> on the layer document, **and there was no
    /// such field** — so the only distinguishing signal was the <c>X-Catalog-Age</c> header,
    /// which the ADR itself called thinner than it should be.
    /// </para>
    /// <para>
    /// <b>Two ways to not know, and they are the same answer.</b> The catalogue may already be
    /// blind when this is called, or the relationship read may be the request that discovers the
    /// store has gone. Neither can report relationships and neither is *there are none*.
    /// </para>
    /// </remarks>
    private static async Task<IEnumerable<object>?> RelationshipsForAsync(
        PublishedLayer layer,
        PostgresRelationshipCatalog relationships,
        CatalogFallback catalog,
        CancellationToken cancellation)
    {
        if (catalog.Catalog is not { } layers)
        {
            return null;
        }

        IReadOnlyList<LayerRelationship> declared;

        try
        {
            declared = await relationships.ForLayerAsync(layer.Id, cancellation)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (CatalogFallback.IsUnreachable(e))
        {
            return null;
        }

        if (declared.Count == 0)
        {
            return [];
        }

        List<object> reported = [];

        foreach (LayerRelationship relationship in declared)
        {
            bool fromOrigin = relationship.OriginLayerId == layer.Id;

            Guid otherId = fromOrigin ? relationship.RelatedLayerId : relationship.OriginLayerId;

            PublishedLayer? other =
                await layers.FindByIdAsync(otherId, cancellation).ConfigureAwait(false);

            // <b>An integer id and the other side's layer id — V-46.</b> ArcGIS clients parse both as
            // numbers; the uuid was the row's key and no client could use it. `relatedTableId` is only
            // true inside one service, which is the only place ArcGIS has relationships at all, so a
            // relationship to another service's layer names the table and leaves the id out.
            reported.Add(new
            {
                id = relationship.Number is { } number ? number : (object)relationship.Id,
                name = relationship.Name,
                relatedTableId = other is not null && other.ServiceId == layer.ServiceId ? other.LayerIndex : (int?)null,
                relatedTableName = other?.Definition.Name,

                // ArcGIS names the direction from the reader's point of view.
                role = fromOrigin ? "esriRelRoleOrigin" : "esriRelRoleDestination",
                keyField = fromOrigin ? relationship.OriginKey : relationship.RelatedKey,
                cardinality = relationship.Cardinality == RelationshipCardinality.OneToOne
                    ? "esriRelCardinalityOneToOne"
                    : "esriRelCardinalityOneToMany",
                composite = relationship.Composite,
            });
        }

        return reported;
    }

    /// <summary>The audit detail for a read override.</summary>
    /// <remarks>
    /// Built with the JSON writer rather than by concatenation, so that a scope
    /// name containing a quote could never break the column's <c>jsonb</c> parse
    /// — which would turn an audit write into a failed request.
    /// </remarks>
    private static string SharingDetail(SharingScope sharing) =>
        JsonSerializer.Serialize(new { sharing = sharing.ToString().ToLowerInvariant() });

    /// <summary>
    /// Whether any layer is shared with anybody but its owner.
    /// </summary>
    /// <remarks>
    /// Asked once at startup so that a server whose layers are all private says
    /// so, rather than presenting as a working server that 404s everything.
    /// ADR-018 §3b's private default is correct and surprising — and after an
    /// upgrade it is surprising to somebody who had published those layers
    /// openly, which is condition 4.
    /// </remarks>
    private static async Task<bool> AnythingIsSharedAsync(IServiceProvider services, ILogger logger)
    {
        PostgresLayerCatalog catalog = services.GetRequiredService<PostgresLayerCatalog>();

        try
        {
            // <b>Two counts, not every layer — D-152.</b> This used to call `ListAsync`, which
            // decrypts every registered data source on its way to a `Sharing` field, so a single
            // credential sealed with another key took the whole server down for a check whose
            // only job is deciding whether one sentence is worth printing.
            return await catalog.AnythingSharedAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // <b>And it still must not be fatal.</b> The query above needs no credential, so
            // reaching here means the platform store itself is unreadable — which the health
            // endpoints report and which serving already degrades through (ADR-026). A startup
            // aside is the last thing that should decide whether a server exists.
            Log.SharingUnknownAtStartup(logger, failure);
            return true;
        }
    }



    /// <summary>
    /// The service's own document, <c>FeatureServer?f=json</c>, as this caller is answered it — built from a request the
    /// caller holds, written by <see cref="ServiceMetadataAsync"/> to its response and by a map area's packaging into a
    /// replica's file (ADR-288 §11a), so the two cannot differ.
    /// </summary>
    internal static async Task<object> ServiceDocumentAsync(
        HttpContext context,
        PublishedService service,
        ServiceContexts contexts,
        HostSettings settings,
        IProjector projector,
        CancellationToken cancellation)
    {
        // <b>Every layer's extent, which means every layer's shape query.</b>
        // ServiceContexts caches those for thirty seconds, so a three-layer
        // service costs three cached reads rather than three round trips — but
        // a service with fifty layers would pay fifty on a cold cache, and that
        // is the cost of a document that states a real full extent.
        List<FeatureServerMetadataWriter.ServiceLayer> layers = [];

        // <b>Kept so the capabilities string can be the intersection over all of them</b> —
        // [D-231](../../docs/architecture-debt.md). The describes below were already happening
        // for the extents; this only stops throwing away the half of each answer that says
        // whether the database will take a write.
        List<LayerDescription> shapes = [];

        foreach (PublishedLayer layer in service.Layers)
        {
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation)
                .ConfigureAwait(false);

            shapes.Add(described);

            // <b>The reference this service answers in, and the extent moved into it.</b>
            // ADR-057 §5c. The writer takes each layer's own reference and unions the extents,
            // so handing it the served pair here makes the document's `spatialReference` and
            // its `fullExtent` right together with no second rule inside the writer. A layer
            // whose extent will not go there keeps its own, which is the one thing the document
            // can still prove — see `ServedExtent`.
            Envelope? moved = service.Srid is { } wanted
                ? await ServedExtent
                    .InAsync(described.Extent, layer.Definition.Srid, wanted, projector, cancellation)
                    .ConfigureAwait(false)
                : null;

            layers.Add(new FeatureServerMetadataWriter.ServiceLayer(
                layer.LayerIndex,
                layer.DisplayName,
                layer.RequireGeometryType(),
                moved is null ? layer.Definition.Srid : service.Srid!.Value,
                moved ?? described.Extent)
            {
                ParentId = layer.ParentIndex,
                CatalogName = layer.Definition.Name,
                MinScale = layer.VisibleRange.MinScale,
                OrientedImagery = layer.OrientedImagery is not null,
                MaxScale = layer.VisibleRange.MaxScale,

                // Where a map of it opens, when its whole extent is outside its range — InitialExtents.
                Initial = InitialExtents.Known(
                    layer, moved is null ? layer.Definition.Srid : service.Srid!.Value, moved ?? described.Extent,
                    contexts, projector),
            });
        }

        // <b>Its tables — ADR-213 — described too</b>, because whether the database takes a write to one is part of
        // what the service may offer, exactly as it is for a layer. They have no extent to add to the service's.
        List<FeatureServerMetadataWriter.ServiceTable> tables = [];

        foreach (PublishedLayer table in service.Tables)
        {
            (_, LayerDescription described) = await contexts.GetAsync(table, cancellation).ConfigureAwait(false);
            shapes.Add(described);
            tables.Add(new FeatureServerMetadataWriter.ServiceTable(table.LayerIndex, table.DisplayName)
            {
                CatalogName = table.Definition.Name,
            });
        }

        List<FeatureServerMetadataWriter.ServiceGroup> groups =
        [
            .. service.Groups.Select(g => new FeatureServerMetadataWriter.ServiceGroup(
                g.Index, g.Name, g.ParentIndex, service.ChildrenOf(g.Index))),
        ];

        // <b>The service's own row ceiling, advertised rather than only enforced.</b>
        // ADR-031: what is served is the intersection, and a document that reports the
        // server's figure while the query path applies a lower one sends every paging
        // client to a page size that does not exist. <b>The page size, since V-70 (ADR-084)</b>:
        // a service that set none advertised the deployment's ceiling, 50000, over queries
        // answering 1000, and a script paging by this number skipped rows.
        string serviceCapabilities = CapabilitiesFor(context, service, WritabilityOf(shapes));
        object document = FeatureServerMetadataWriter.Service(
            layers,
            serviceCapabilities,
            service.Description,
            groups,
            service.Limits.Cost.PageSize(
                await ServerPageSize.OfAsync(context, cancellation).ConfigureAwait(false),
                settings.MaximumRecordCount),

            // <b>The deployment's own ceiling, since 2026-08-19.</b> It was a compile-time constant, so
            // an operator who wanted *nothing on this server returns more than two thousand* had to set
            // it service by service and every new service started at 50,000 again. Advertised here as
            // well as enforced in the parser, because a client sizes its paging from this number.
            settings.MaximumRecordCount,
            service.CopyrightText,
            tables);

        // ADR-113: a view says so, and so does a source with views.
        document = ViewFlags.Apply(context, document, service.ViewOf is not null, service.HasViews, serviceCapabilities, service.Joins is not null);

        // ADR-288: a sync-enabled hosted service says so, and offers Sync to a caller who may edit it.
        document = SyncFlags.ApplyToService(context, document, service);

        // ADR-311: a hosted service that tracks its changes says ChangeTracking, and what extractChanges takes. The
        // shapes were read layers first, then tables, which is the order they are paired in here.
        IReadOnlyList<(PublishedLayer Layer, LayerDescription Described)> paired =
            [.. ((IEnumerable<PublishedLayer>)[.. service.Layers, .. service.Tables]).Zip(shapes)];
        document = ChangeTrackingFlags.ApplyToService(
            context, document, service,
            paired,
            service.ChangeTracking
                // D-401: the serverGen a client starts extracting from is no later than any transaction still writing.
                ? await OfflineReplicaEndpoints.ClosedGenerationAsync(
                    context.RequestServices.GetRequiredService<LayerConnections>(), [.. service.Layers, .. service.Tables],
                    context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(), context.RequestAborted).ConfigureAwait(false)
                : context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());

        // ADR-369: a branch-versioned service says so.
        document = BranchVersioning.ApplyToService(context, document, service);

        // ADR-370: a service with a network names it.
        document = await Graticula.Host.Network.UtilityNetworkFace.ApplyToServiceAsync(context, document, service).ConfigureAwait(false);

        // ADR-371: and one with a parcel fabric names that.
        document = await Graticula.Host.Network.ParcelFabricFace.ApplyToServiceAsync(context, document, service).ConfigureAwait(false);

        // ADR-312: a service with a layer that serves contingent values says the one format they are answered in, so
        // Field Maps does not ask for protobuf (D-474).
        document = ContingentValueEndpoints.ApplyToService(context, document, paired);

        // ADR-310: a service with a hosted layer takes the service-level append, and says so once it does.
        document = AppendFlags.Apply(context, document, service);

        // The portal item this face is, as ArcGIS's service documents name it (ServiceItem).
        string serviceItemId = PortalEndpoints.ItemIdOf(service, "FeatureServer");
        document = ServiceItem.Apply(context, document, serviceItemId);

        return document;
    }

    /// <summary>
    /// The service's own document as the text <c>FeatureServer?f=json</c> answers this caller, built from a request the
    /// caller holds and serialised as a response is (ADR-288 §11a).
    /// </summary>
    internal static async Task<string> ServiceDocumentTextAsync(
        HttpContext context, PublishedService service, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;
        object document = await ServiceDocumentAsync(
            context, service, services.GetRequiredService<ServiceContexts>(), services.GetRequiredService<HostSettings>(),
            services.GetRequiredService<IProjector>(), cancellation).ConfigureAwait(false);

        return System.Text.Json.JsonSerializer.Serialize(document, ResponseJson(context));
    }

    /// <summary>
    /// A layer's or table's own document as the text <c>FeatureServer/{id}?f=json</c> answers this caller, or null when the
    /// service has no such layer.
    /// </summary>
    internal static async Task<string?> LayerDocumentTextAsync(
        HttpContext context, PublishedService service, int layerId, CancellationToken cancellation)
    {
        if (service.LayerOrTable(layerId) is not { } layer)
        {
            return null;
        }

        IServiceProvider services = context.RequestServices;
        (object document, _) = await LayerDocumentAsync(
            context, layer, services.GetRequiredService<ServiceContexts>(), services.GetRequiredService<PostgresRelationshipCatalog>(),
            services.GetRequiredService<CatalogFallback>(), services.GetRequiredService<HostSettings>(),
            services.GetRequiredService<IProjector>(), cancellation, service).ConfigureAwait(false);

        return System.Text.Json.JsonSerializer.Serialize(document, ResponseJson(context));
    }

    /// <summary>The serialiser options a minimal-API response is written with.</summary>
    private static System.Text.Json.JsonSerializerOptions ResponseJson(HttpContext context) =>
        context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
            .Value.SerializerOptions;

    private static async Task ServiceMetadataAsync(
        HttpContext context,
        string serviceName,
        CatalogFallback catalog,
        ServiceContexts contexts,
        HostSettings settings,
        IProjector projector,
        CancellationToken cancellation)
    {
        // <b>The feature face's door, which carries the <c>AllowsFeatures</c> check.</b> ADR-031
        // condition 2: a service whose feature face is configured off answers as absent. This
        // used to be three lines written out here, and being written out here is how two other
        // routes came to be missing them — see `ServiceLookup.FeatureServiceAsync`.
        PublishedService? service = await ServiceLookup
            .FeatureServiceAsync(context, catalog, serviceName, cancellation)
            .ConfigureAwait(false);

        if (service is null)
        {
            return;
        }

        object document = await ServiceDocumentAsync(context, service, contexts, settings, projector, cancellation)
            .ConfigureAwait(false);

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path,
                    $"{service.QualifiedName} (FeatureServer)",
                    document,

                    // <b>View In, as an ArcGIS Server directory offers it —
                    // added 2026-08-16.</b> The layers themselves are the tree
                    // below; this is the thing somebody does before reading any
                    // of it, which is look at the service on a map. Without a
                    // layer id the viewer draws every feature layer the service
                    // has, because "View In" on a service means the service.
                    //
                    // Not ArcGIS Online's viewer: that hands this URL to
                    // arcgis.com and needs an ArcGIS account, which is the
                    // account this product exists for people not to need.
                    links:
                    [
                        ("Map", "/studio/view.html"
                            + $"?service={Uri.EscapeDataString(service.QualifiedName)}"),

                        // ADR-079: a new, unsaved web map with this service in it — the page a
                        // user keeps, where `Map` is the operator's look at one service.
                        ("Map Viewer", "/studio/webmap.html"
                            + $"?service={Uri.EscapeDataString(service.QualifiedName)}"),
                        // ADR-366: the ArcGIS SDK link is gone — Esri's terms do not allow the SDK in this product.
                    ],
                    linksLabel: "View in",
                    tree: LayerTree(service, context.Request.Path),

                    // <b>The format line, which is where an ArcGIS Server
                    // directory prints JSON | SOAP | WMS | WFS.</b> This server
                    // has spoken WFS since 2026-08-19 and no service page said
                    // so, which made the surface discoverable only to somebody
                    // who already knew it existed.
                    formats:
                    [
                        WfsEndpoints.DirectoryLink(null),
                        WmsEndpoints.DirectoryLink(null, null, 0),
                        OgcFeaturesEndpoints.DirectoryLink(null),
                    ],
                    serviceItemId: PortalEndpoints.ItemIdOf(service, "FeatureServer")),
                "text/html; charset=utf-8")
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        await Results.Ok(document).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Every layer and table of a service, in one document.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found 2026-09-08 by ADR-057 condition 5, which is what that condition is for.</b> The
    /// condition asks for a grouped service to be opened by a real ArcGIS client rather than
    /// checked against the specification, and Esri's own JavaScript API — <c>Layer</c>.
    /// <c>fromArcGISServerUrl</c> against a multi-layer FeatureServer — asks for
    /// <c>/FeatureServer?f=json</c> and then immediately for <c>/FeatureServer/layers?f=json</c>.
    /// This server answered <b>404</b>, and the API gave up on the whole service:
    /// <c>request:server, Unable to load … status: 404</c>. The service document was correct in
    /// every particular and the client never got past the second request.
    /// </para>
    /// <para>
    /// <b>It is <i>All Layers and Tables</i> in the REST specification</b> — one document holding
    /// the full definition of every layer, so a client can build its tree without a request per
    /// layer. A service of fifty layers is fifty round trips otherwise, which is why the
    /// resource exists and why a client reaches for it before the individual ones.
    /// </para>
    /// <para>
    /// <b>Built from the same function <c>/FeatureServer/{id}</c> answers with.</b> Two writers
    /// producing "the same" layer document is [D-46](../../docs/architecture-debt.md) waiting to
    /// happen: the extent in the served reference, the symbology and the relationship list have
    /// all been added since that document was first written, and a copy would have missed each
    /// one silently.
    /// </para>
    /// <para>
    /// <b><c>tables</c> is empty and is emitted anyway.</b> A table in ArcGIS is a layer with no
    /// geometry, which this server does not publish — every layer it has is spatial. A client
    /// reading the document still expects the key, and omitting it is the kind of nearly-right
    /// that costs somebody an afternoon.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="serviceName">The service.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="contexts">Where each layer's shape comes from.</param>
    /// <param name="relationships">Declared relationships.</param>
    /// <param name="settings">The server's record ceiling.</param>
    /// <param name="projector">What moves an extent into the served reference.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task AllLayersAsync(
        HttpContext context,
        string serviceName,
        CatalogFallback catalog,
        ServiceContexts contexts,
        PostgresRelationshipCatalog relationships,
        HostSettings settings,
        IProjector projector,
        CancellationToken cancellation)
    {
        /*
          <b>The feature face's door, and this route went through the other one from the day it
          was written until the next morning.</b> `ServiceAsync` answers about *sharing*; whether
          the feature face is configured on is a second question, and this document — every
          layer's field names, extent, symbology and capabilities string — was answering it
          wrongly.

          <b>Measured on a running fixture rather than reasoned about.</b> With `servesFeatures`
          false on a public service, `/FeatureServer` answered 404 and `/FeatureServer/0`
          answered 404, while this route answered **200 to an anonymous caller**. The operator
          had turned the feature face off and two of the three routes honoured it, which is worse
          than none of them doing so: the two that refuse are the evidence that the setting works.
        */
        PublishedService? owning = await ServiceLookup
            .FeatureServiceAsync(context, catalog, serviceName, cancellation)
            .ConfigureAwait(false);

        if (owning is null)
        {
            return;
        }

        List<object> layers = [];

        // <b>The layers are built before the groups now, and only because of
        // [D-231](../../docs/architecture-debt.md).</b> A group's capabilities string is the
        // service's, and the service's is the intersection over every layer's relation — so it
        // cannot be assembled until every layer has been described. Nothing in the answer moves:
        // the array is sorted by id below, which is what a client matches on.
        List<LayerDescription> shapes = [];

        foreach (PublishedLayer layer in owning.Layers.OrderBy(l => l.LayerIndex))
        {
            (object one, LayerDescription described) = await LayerDocumentAsync(
                context, layer, contexts, relationships, catalog, settings, projector,
                cancellation, owning).ConfigureAwait(false);

            shapes.Add(described);
            layers.Add(one);
        }

        // Its tables, each as its own document says it (ADR-213), in the array ArcGIS keeps them in.
        List<object> tables = [];

        foreach (PublishedLayer table in owning.Tables)
        {
            (object one, LayerDescription described) = await LayerDocumentAsync(
                context, table, contexts, relationships, catalog, settings, projector,
                cancellation, owning).ConfigureAwait(false);

            shapes.Add(described);
            tables.Add(one);
        }

        string serviceCapabilities = CapabilitiesFor(context, owning, WritabilityOf(shapes));

        // <b>In index order, which is the order the service document lists them in.</b> A client
        // matching this document against that one by position rather than by id is doing
        // something fragile, and it is doing it against every ArcGIS Server too — so the order
        // is the same one rather than whatever the catalogue returned.
        foreach (FeatureServerMetadataWriter.ServiceGroup group in
            owning.Groups
                .Select(g => new FeatureServerMetadataWriter.ServiceGroup(
                    g.Index, g.Name, g.ParentIndex, owning.ChildrenOf(g.Index)))
                .OrderBy(g => g.Id))
        {
            layers.Add(FeatureServerMetadataWriter.GroupLayerDocument(
                group, serviceCapabilities));
        }

        if (await Graticula.Host.Network.UtilityNetworkFace.LayerAsync(
                context, owning, () => ServiceDocumentAsync(context, owning, contexts, settings, projector, cancellation)).ConfigureAwait(false) is { } network)
        {
            layers.Add(network);
        }

        if (await Graticula.Host.Network.ParcelFabricFace.LayerAsync(
                context, owning, () => ServiceDocumentAsync(context, owning, contexts, settings, projector, cancellation)).ConfigureAwait(false) is { } fabric)
        {
            layers.Add(fabric);
        }

        object document = new
        {
            layers = layers.OrderBy(Index).ToArray(),
            tables = tables.ToArray(),
        };

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path,
                    $"{owning.Name} - all layers and tables",
                    document,
                    [.. owning.LayersAndTables
                        .Select(l => (
                            Label: l.Definition.Name,
                            Href: $"/rest/services/{owning.QualifiedName}/FeatureServer/{l.LayerIndex}"))],
                    linksLabel: "Layers"),
                "text/html; charset=utf-8")
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        await Results.Ok(document).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The <c>id</c> of a layer or group document, for ordering one list of both.</summary>
    /// <remarks>
    /// <b>Read off the anonymous object rather than tracked beside it.</b> The two writers each
    /// produce their own shape and both carry <c>id</c>; a parallel list of indices would be a
    /// second thing to keep in step with a document that already says it.
    /// </remarks>
    /// <param name="document">A layer or group document.</param>
    /// <returns>Its id, or <see cref="int.MaxValue"/> when it has none.</returns>
    private static int Index(object document) => document switch
    {
        // A table's document is the dictionary AsTable makes of a layer's (ADR-213).
        IReadOnlyDictionary<string, object?> fields => fields.TryGetValue("id", out object? id) && id is int number
            ? number
            : int.MaxValue,
        System.Text.Json.Nodes.JsonObject node => node["id"]?.GetValue<int>() ?? int.MaxValue,
        _ => document.GetType().GetProperty("id")?.GetValue(document) is int id ? id : int.MaxValue,
    };

    /// <summary>
    /// The document one feature layer answers with, wherever it is being asked for.
    /// </summary>
    /// <remarks>
    /// <b>Extracted 2026-09-08 because a second route needed it, which is the moment
    /// [D-46](../../docs/architecture-debt.md) says to stop copying.</b>
    /// <c>/FeatureServer/{id}</c> built this inline; <c>/FeatureServer/layers</c> has to build
    /// the same thing for every layer at once, and a copy would have drifted the first time
    /// either learnt something — the served extent, the symbology, the relationship list are all
    /// things this has gained since it was written.
    /// </remarks>
    /// <param name="context">The request, for the capability evaluation.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="contexts">Where its shape comes from.</param>
    /// <param name="relationships">Its declared relationships.</param>
    /// <param name="catalog">The catalogue, for the relationship lookup.</param>
    /// <param name="settings">The server's record ceiling.</param>
    /// <param name="projector">What moves the extent into the served reference.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <param name="owning">Its service, for the item it names; null names none.</param>
    /// <returns>
    /// The layer document, and the shape it was built from.
    /// <para>
    /// <b>Both, because the HTML directory needs the extent and asking twice would be a second
    /// call for an answer already in hand.</b> <c>ServiceContexts</c> would serve it from memory,
    /// so the cost is small — but a function that hands back one of the two things it computed
    /// invites its caller to recompute the other, which is how a cheap call becomes a habit.
    /// </para>
    /// </returns>
    internal static async Task<(object Document, LayerDescription Description)> LayerDocumentAsync(
        HttpContext context,
        PublishedLayer layer,
        ServiceContexts contexts,
        PostgresRelationshipCatalog relationships,
        CatalogFallback catalog,
        HostSettings settings,
        IProjector projector,
        CancellationToken cancellation,
        PublishedService? owning = null)
    {
        (IFeatureSource source, LayerDescription description) = await contexts.GetAsync(layer, cancellation)
            .ConfigureAwait(false);

        // <b>The layer's time, measured the way WMS measures it and remembered in the same place</b>
        // — so the two faces report one extent, and a layer document does not pay a min and a max
        // on every read. Null when the layer has no single date field and none is declared.
        Graticula.Api.Wms.TimeDimension? time = await WmsEndpoints
            .TimeOfAsync(source, layer, description, contexts, cancellation)
            .ConfigureAwait(false);

        // <b>Null is *the platform store could not be asked*, and it is not the same as
        // none</b> — ADR-026 condition 3. The document is told which, so a client that saved it
        // can still see that this field was unknown rather than empty when it was written.
        IEnumerable<object>? declared =
            await RelationshipsForAsync(layer, relationships, catalog, cancellation)
                .ConfigureAwait(false);

        // <b>The extent in the reference this service answers in, or nothing.</b> ADR-057 §5c.
        // `ServedExtent` moves the box rather than relabelling it and answers null when PROJ
        // cannot put it there — in which case the document reports the table's reference, which
        // is the one thing it can still prove. D-229 is the row this closes.
        // <b>A written reference moves the box the same way a code does.</b> `ServedExtent`
        // takes either since 2026-09-06 — the projector transforms to a definition with the
        // same `ST_Transform` it uses for a code, so the only difference is which of the two
        // the service named.
        Envelope? served = layer.ServedSrid is { } wanted
            ? await ServedExtent
                .InAsync(description.Extent, layer.Definition.Srid, wanted, projector, cancellation)
                .ConfigureAwait(false)
            : layer.ServedWkt is { Length: > 0 } written
                ? await ServedExtent
                    .InAsync(
                        description.Extent, layer.Definition.Srid, written, projector, cancellation)
                    .ConfigureAwait(false)
                : null;

        string layerCapabilities = CapabilitiesFor(context, layer, description.Writable);
        object document = FeatureServerMetadataWriter.Layer(
            layer.Definition,
            layer.GeometryType,
            description,

            // <b>The shape's own answer about writes, not only the caller's privileges</b> —
            // [D-231](../../docs/architecture-debt.md). This document is what an ArcGIS client
            // reads before it shows an edit button, and it was offering one over relations
            // PostgreSQL refuses every write to.
            layerCapabilities,
            declared ?? [],
            layer.LayerIndex,

            // The page size, as the service document gives it and the query applies it — V-70.
            layer.Cost.PageSize(
                await ServerPageSize.OfAsync(context, cancellation).ConfigureAwait(false),
                settings.MaximumRecordCount),
            settings.MaximumRecordCount,

            // ADR-033 §5a: the stored canonical document, or null for the generated
            // appearance. The writer decides which; this only carries it.
            layer.Symbology,
            relationshipsKnown: declared is not null,
            servedExtent: served,
            servedSrid: served is null ? null : layer.ServedSrid,
            servedWkt: served is null ? null : layer.ServedWkt,

            // <b>The group it is in, which this document did not carry until 2026-09-08.</b>
            // The service document said so and the layer's own did not, so a client reading one
            // layer could not tell it was inside a group — ADR-057 condition 5.
            parentLayerId: layer.ParentIndex,

            // ADR-070: the scales it draws at.
            minScale: layer.VisibleRange.MinScale,
            maxScale: layer.VisibleRange.MaxScale,
            time: time is null ? null : (time.Field, time.From, time.Until),
            editOwnOnly: layer.EditOwnOnly && description.Tracking.Creator is not null,
            copyrightText: layer.ServiceCopyrightText,

            // ADR-101 #3: the lifetime `query` is sent with, in the field ArcGIS publishes it in.
            cacheMaxAge: (int)QueryResponseCaching.LifetimeOf(layer, settings.TileCacheLifetime, description.Writable).TotalSeconds,

            // 2026-10-18: the title when the layer has one, which is what Pro called the layer it published.
            displayName: layer.DisplayName,

            // ADR-207: a registered layer keeps attachments where an administrator switched them on.
            attachments: layer.KeepsAttachments);

        // ADR-113: a view layer says so, and so does a source's.
        document = ViewFlags.Apply(context, document, layer.ViewOf is not null, layer.HasViews, layerCapabilities, layer.Join is not null);

        // ADR-288: a layer of a sync-enabled hosted service says Sync, and that it can return its changes.
        document = SyncFlags.ApplyToLayer(context, document, layer);

        // ADR-311: a layer of a hosted service that tracks its changes says ChangeTracking.
        document = ChangeTrackingFlags.ApplyToLayer(context, document, layer, description);
        // ADR-369: a layer of a branch-versioned service says so.
        document = BranchVersioning.ApplyToLayer(context, document, layer);
        // ADR-312: a layer that keeps contingent values says so.
        document = ContingentValueEndpoints.ApplyToLayer(context, document, layer, description);
        // ADR-374: a layer whose points are cameras says so, and what its images are.
        document = OrientedImagery.OrientedImageryEndpoints.ApplyToLayer(context, document, layer);

        // The service's item and when the layer last changed, as ArcGIS's layer document says them (2026-11-03).
        if (owning is not null)
        {
            document = ServiceItem.ApplyToLayer(context, document, PortalEndpoints.ItemIdOf(owning, "FeatureServer"), layer);
        }

        return (document, description);
    }

    private static async Task LayerMetadataAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        PostgresRelationshipCatalog relationships,
        HostSettings settings,
        IProjector projector,
        CancellationToken cancellation)
    {
        // <b>A group answers at its own index.</b> The service document lists
        // it, so a client following subLayerIds — or a person clicking it in the
        // directory — arrives here, and a 404 for an id the service advertised
        // is the kind of self-contradiction that makes a client abandon the
        // whole service.
        // <b>The feature face's door, and the group branch below is why it has to be here.</b>
        // `ServiceLookup.LayerAsync` carries the same check, but a group layer never reaches it:
        // the branch answers from the service alone. So a service with its feature face off
        // still served its group documents — found 2026-09-09 while closing the same hole in
        // `/FeatureServer/layers`, and it is the third route of four that had it.
        PublishedService? owning = await ServiceLookup
            .FeatureServiceAsync(context, catalog, serviceName, cancellation)
            .ConfigureAwait(false);

        if (owning is null)
        {
            return;
        }

        if (layerId == Graticula.Host.Network.UtilityNetworks.NetworkLayerId
            && await Graticula.Host.Network.UtilityNetworkFace.LayerAsync(
                context, owning, () => ServiceDocumentAsync(context, owning, contexts, settings, projector, cancellation)).ConfigureAwait(false) is { } network)
        {
            await (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept)
                    ? Results.Content(RestDirectory.Document(context.Request.Path, $"{owning.Name} - {network["name"]}", network), "text/html; charset=utf-8")
                    : Results.Json(network))
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (layerId == Graticula.Host.Network.ParcelFabrics.FabricLayerId
            && await Graticula.Host.Network.ParcelFabricFace.LayerAsync(
                context, owning, () => ServiceDocumentAsync(context, owning, contexts, settings, projector, cancellation)).ConfigureAwait(false) is { } fabric)
        {
            await (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept)
                    ? Results.Content(RestDirectory.Document(context.Request.Path, $"{owning.Name} - {fabric["name"]}", fabric), "text/html; charset=utf-8")
                    : Results.Json(fabric))
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (owning.Group(layerId) is { } group)
        {
            FeatureServerMetadataWriter.ServiceGroup entry = new(
                group.Index, group.Name, group.ParentIndex, owning.ChildrenOf(group.Index));

            /*
              <b>This route reads the database now, and it did not before —
              [D-231](../../docs/architecture-debt.md).</b> A group layer has no relation of its
              own, so its capabilities string is the service's, and the service's is the
              intersection over every layer's. Answering it without asking would leave this one
              document advertising `Create,Update,Delete` while the service document and
              `/FeatureServer/layers` — both of which describe every layer already — said
              `Query`. Three documents, one service, and no way for a client to tell which is
              right: that is [D-179](../../docs/architecture-debt.md)'s failure exactly, and it
              was worth a round trip then too.

              <b>The cost is the service document's cost, not a new one.</b> `ServiceContexts`
              remembers each shape for its own lifetime, and the two neighbouring routes have
              always paid this on a cold cache — so a fifty-layer service pays fifty describes
              here for the same thirty seconds it pays them there. A group document is not a hot
              path, and the alternative was answering from whatever happened to be cached, which
              would make the document depend on what somebody else had asked for a moment ago.
            */
            object groupDocument = FeatureServerMetadataWriter.GroupLayerDocument(
                entry,
                CapabilitiesFor(
                    context,
                    owning,
                    await WritabilityOfAsync(owning, contexts, cancellation)
                        .ConfigureAwait(false)));

            if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
            {
                await Results.Content(
                    RestDirectory.Document(
                        context.Request.Path,
                        $"{owning.Name} - {group.Name} ({group.Index}, group layer)",
                        groupDocument,
                        [.. entry.ChildIds.Select(id => (
                            Label: NameOf(owning, id),
                            Href: $"/rest/services/{owning.QualifiedName}/FeatureServer/{id}"))],
                        linksLabel: "Contains"),
                    "text/html; charset=utf-8")
                    .ExecuteAsync(context).ConfigureAwait(false);

                return;
            }

            await Results.Ok(groupDocument).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return;
        }

        (object document, LayerDescription description) = await LayerDocumentAsync(
            context, layer, contexts, relationships, catalog, settings, projector, cancellation, owning)
            .ConfigureAwait(false);

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path,
                    $"{layer.ServiceName} - {layer.Definition.Name} ({layer.LayerIndex})",
                    document,
                    // <b>The query page, and nothing that runs a query.</b>
                    // This link carried where=1%3D1&outFields=*&f=json until
                    // 2026-08-15, because there was no page to send anybody to —
                    // so clicking Query in a browser executed an unfiltered read
                    // and printed a wall of JSON. Opening a form is what the
                    // link should do; running the query is what the button in it
                    // is for.
                    //
                    // <b>And a map, added 2026-08-16.</b> An ArcGIS Server
                    // directory offers "View In" here and it is the first thing
                    // somebody does with a layer they did not publish: see whether
                    // it draws, and where. The viewer was already in this
                    // repository and nothing linked to it.
                    //
                    // <b>Deliberately not ArcGIS Online's map viewer</b>, which is
                    // the other half of what Esri offers. That link hands this
                    // service's URL to arcgis.com and needs an ArcGIS account —
                    // the account this product exists for people not to need — and
                    // on an internal server it tells a third party the URL exists.
                    // <b>The service path comes from the request, not from the
                    // model.</b> `layer.ServiceName` is the bare name, so building
                    // the link from it dropped the folder and produced
                    // `?service=look_EarlyAlert` for a layer that lives at
                    // `hosted/look_EarlyAlert` — the same class of guess as D-45,
                    // one edit later. The path being answered already carries the
                    // qualified name exactly.
                    //
                    // <b>Two viewers, because they do two jobs.</b> `Map` is
                    // OpenLayers, vendored, no third-party request — what somebody
                    // opens to look at their data. `ArcGIS SDK` is Esri's own
                    // client from Esri's CDN, which is ADR-020 §4's argument kept
                    // where it belongs: a compatibility probe. Offering both makes
                    // the two jobs visible as two jobs instead of one page trying
                    // to be both.
                    [
                        ("Map", "/studio/view.html"
                            + $"?service={Uri.EscapeDataString(ServicePathOf(context.Request.Path))}"
                            + $"&layer={layer.LayerIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
                        ("Map Viewer", "/studio/webmap.html"
                            + $"?service={Uri.EscapeDataString(ServicePathOf(context.Request.Path))}"
                            + $"&layer={layer.LayerIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
                        // ADR-366: the ArcGIS SDK link is gone — Esri's terms do not allow the SDK in this product.
                        ("Query", context.Request.Path + "/query"),
                    ],

                    // The layer's own WFS schema, on the format line beside JSON.
                    // The WFS type name is the layer's name, which is why this is
                    // built here and not from the path: the ArcGIS layer id and
                    // the WFS type name are different identifiers for one layer.
                    // <b>The WMS link draws the layer rather than fetching its
                    // capabilities.</b> A capabilities document on a layer page says
                    // nothing about that layer, and the one thing somebody clicking
                    // here wants to know is whether it draws — which is also the
                    // fastest way to see that its stored symbology is wrong.
                    formats:
                    [
                        WfsEndpoints.DirectoryLink(layer.Definition.Name),
                        WmsEndpoints.DirectoryLink(
                            layer.Definition.Name,
                            InitialExtents.Known(layer, layer.Definition.Srid, description.Extent, contexts, projector)
                                ?? description.Extent,
                            layer.Definition.Srid,
                            layer.VisibleRange.MinScale),
                        OgcFeaturesEndpoints.DirectoryLink(layer.Definition.Name),
                    ]),
                "text/html; charset=utf-8")
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        await Results.Ok(document).ExecuteAsync(context).ConfigureAwait(false);
    }


    /// <summary>
    /// ArcGIS <c>applyEdits</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The privilege mapping is Portal's on a layer that records who created each row —
    /// ADR-064.</b> Portal separates <em>edit</em> — add, and change your own features — from
    /// <em>full edit</em>, which reaches everybody's. Adds need <c>features:edit</c>. Updates
    /// and deletes need <c>features:fullEdit</c>, or <c>features:edit</c> for the caller's own
    /// features on an editor-tracked layer. On a layer that records no creator the server
    /// cannot tell whose a feature is, and treating an update as "probably yours" would be a
    /// guess with somebody else's data, so there it stays <c>features:fullEdit</c> — which is
    /// where D-20's narrowing used to apply to every layer.
    /// </para>
    /// <para>
    /// <b>Editing requires being able to read.</b> The sharing scope is checked
    /// first, and a layer that is not visible to the caller answers exactly as it
    /// does for a query — 404, indistinguishable from absent, so the endpoint
    /// cannot be used to discover layer names.
    /// </para>
    /// </remarks>
    /// <summary>Which endpoint asked, and therefore where the features go.</summary>
    private enum EditOperation
    {
        /// <summary>applyEdits: adds, updates and deletes together.</summary>
        Apply,

        /// <summary>addFeatures: one list, in "features".</summary>
        Add,

        /// <summary>updateFeatures: one list, in "features".</summary>
        Update,

        /// <summary>deleteFeatures: object ids, in "objectIds".</summary>
        Delete,
    }

    private static async Task ApplyEditsAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        LayerConnections connections,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation,
        EditOperation operation = EditOperation.Apply)
    {
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return;
        }

        if (!layer.Definition.HasIntegerIdentity)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message =
                            $"Layer '{layer.Definition.Name}' has no integer object-id column, so its features "
                            + "cannot be addressed for update or delete (ADR-013 §2a).",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // <b>The request-body ceiling, checked before the body is read</b> — Q-113.
        // Content-Length is advisory and a chunked request carries none, so this
        // refuses a request that *declares* too much while Kestrel's own limit stays
        // the backstop for one that lies. Checking it here rather than after parsing
        // is the whole point: an edit batch is parsed into memory, so a ceiling
        // applied afterwards would already have paid the cost it exists to avoid.
        if (layer.Cost.MaximumRequestBytes is { } maximumRequest
            && context.Request.ContentLength is { } declared
            && declared > maximumRequest)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 413,
                        message =
                            $"This request declares {declared} bytes and this service accepts at "
                            + $"most {maximumRequest}. Send the edits in smaller batches: "
                            + "applyEdits is transactional per call, so several calls are several "
                            + "transactions rather than one partial one.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status413PayloadTooLarge)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        // <b>One shape underneath.</b> The single-operation endpoints spell
        // their input differently — "features" for add and update, "objectIds"
        // for delete — and mean exactly one third of what applyEdits means.
        // Translating here rather than duplicating the handler keeps one writer,
        // one audit record and one rollback rule.
        string? features = Field(form, context, "features");

        string? adds = operation switch
        {
            EditOperation.Apply => Field(form, context, "adds"),
            EditOperation.Add => features,
            _ => null,
        };

        string? updates = operation switch
        {
            EditOperation.Apply => Field(form, context, "updates"),
            EditOperation.Update => features,
            _ => null,
        };

        string? deletes = operation switch
        {
            EditOperation.Apply => Field(form, context, "deletes"),
            EditOperation.Delete => Field(form, context, "objectIds"),
            _ => null,
        };

        // <b>deleteFeatures also takes a where clause in ArcGIS, and this
        // refuses it.</b> Deleting by predicate is a different risk from
        // deleting by identity: one mistyped clause removes a layer, and there
        // is nothing to undo it with — no versioning, no soft delete, no
        // preview of what would go. Refusing is recoverable and a wiped layer is
        // not, so the caller is told to resolve the clause to ids first with a
        // query they can look at.
        if (operation == EditOperation.Delete && Field(form, context, "where") is { } clause)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message =
                            "deleteFeatures accepts 'objectIds' and not 'where' on this server. "
                            + "Deleting by predicate removes an unknown number of features and "
                            + "nothing here can undo it \u2014 there is no versioning and no soft "
                            + "delete. Run the same clause through /query with returnIdsOnly=true, "
                            + $"look at what it selects, and pass those ids. (where: {clause})",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // <b>What would change the meaning of an edit is refused, not dropped — 2026-09-15.</b>
        // `useGlobalIds=true` asks for features to be matched by a GlobalID this server does not
        // keep, and `attachments` asks for files to be written in the same transaction; both were
        // accepted and ignored, so the caller was told its edits succeeded as a different edit than
        // the one it sent. `query` has refused a parameter it could not honour since 2026-08-15
        // and this route had never been held to the same rule.
        if (EditParameterRefusal(form, context, globalIdsHonoured: operation == EditOperation.Apply,
                expectedDatesHonoured: operation == EditOperation.Apply, versioned: layer.ServiceBranchVersioned) is { } refusedParameter)
        {
            await Results.Json(
                new { error = new { code = 400, message = refusedParameter, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // A single-operation endpoint called with nothing to do is a client
        // sending the wrong parameter name, not a request to do nothing.
        if (operation != EditOperation.Apply && adds is null && updates is null && deletes is null)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message = operation == EditOperation.Delete
                            ? "deleteFeatures needs 'objectIds': a comma-separated list."
                            : $"{(operation == EditOperation.Add ? "addFeatures" : "updateFeatures")}"
                              + " needs 'features': an array of ArcGIS features.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        /*
          <b>Shared update: a group can carry the edit, and it carries the whole of it.</b>
          [ADR-036](../../docs/adr/ADR-036-groups.md) §4a as amended 2026-08-25 by owner
          decision — a layer shared with a group whose `item_update` is `allItems` is editable
          by that group's members. `item_update` has been stored and shown since groups
          shipped and was consulted nowhere, which is the D-67 shape: a setting the server
          keeps and does not honour.

          <b>Why it satisfies `fullEdit` and not only `edit`.</b> The narrower privilege
          exists because editor tracking is deferred (Q-58) and the server cannot tell whose
          feature is whose — so *change your own* is unenforceable and updates ask for the
          wider grant. A group with `allItems` is the case where that distinction has no work
          to do: every member may change everything shared with the group, by the group's own
          setting, so there is nothing for editor tracking to decide.

          <b>And since 2026-09-16 it is one of three grounds, and the privilege is no longer one
          of them — [ADR-075](../../docs/adr/ADR-075-a-layer-is-edited-by-its-owner.md).</b> A
          layer is written to by its owner, by an administrator, or by a shared-update group;
          `Authorize.RequireEditAsync` asks that once for adds, updates and deletes.

          <b>Read access was settled long before this line.</b> `ServiceLookup` answered 404
          for a layer this caller cannot see, so nothing here can widen reading — and
          `EditableGroups` is a subset of `Groups` by construction, so a group that lands here
          is one that already passed the read check.
        */
        // <b>The service's capability ceiling, which this path never consulted —
        // [D-179](../../docs/architecture-debt.md).</b> ADR-031 §2 calls the capability set *a
        // ceiling intersected with the caller's privileges* and says the advertisement follows
        // the enforcement; it was the other way round. Checked before the privileges below
        // because a ceiling is a fact about the service rather than about the caller, so the
        // answer is the same for everybody and there is no reason to make an administrator
        // pass a privilege test to be told the service is refusing.
        if (await PrepareEditAsync(
                context, layer, adds, updates, deletes, RollbackOnFailure(form, context), contexts, cancellation,
                UsesGlobalIds(form, context) ? connections : null,
                operation == EditOperation.Apply ? Field(form, context, ExpectedEditDates.Parameter) : null)
            .ConfigureAwait(false) is not { } prepared)
        {
            return;
        }

        (LayerDescription description, ApplyEditsRequest.Parsed parsed, EditBatch batch) = prepared;

        if (!await RoutesFollowAsync(context, layer, batch, cancellation).ConfigureAwait(false))
        {
            return;
        }

        EditOutcome outcome = await connections
            .WriterFor(layer, description.Fields, description.Tracking, description.Subtypes)
            .ApplyAsync(batch, cancellation)
            .ConfigureAwait(false);

        // ADR-300 §5.5: the compared updates' results carry their GlobalIDs and the form client's words.
        bool preconditions = false;

        if (context.Items[ExpectedEditDates.ItemKey] is ExpectedEditDates.Report report)
        {
            outcome = ExpectedEditDates.Decorate(outcome, report);
            preconditions = true;
        }

        DateTimeOffset? editMoment = string.Equals(
                Field(form, context, "returnEditMoment"), "true", StringComparison.OrdinalIgnoreCase)
            ? layer.ServiceBranchVersioned ? await connections.DatabaseNowAsync(layer, cancellation).ConfigureAwait(false) : context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()
            : null;

        await AuditEditsAsync(
            context, audit, $"{serviceName}/{layerId}", parsed, outcome, cancellation)
            .ConfigureAwait(false);

        // <b>ArcGIS answers each single-operation endpoint with only its own
        // results array.</b> A client posting addFeatures reads addResults and
        // nothing else; handing it three arrays, two of them empty, is a
        // different document from the one it was written against.
        await Results.Json(operation switch
        {
            EditOperation.Add =>
                ApplyEditsResponse.One(outcome, parsed, ApplyEditsResponse.EditKind.Add, editMoment),
            EditOperation.Update =>
                ApplyEditsResponse.One(outcome, parsed, ApplyEditsResponse.EditKind.Update, editMoment),
            EditOperation.Delete =>
                ApplyEditsResponse.One(outcome, parsed, ApplyEditsResponse.EditKind.Delete, editMoment),
            _ => ApplyEditsResponse.Build(outcome, parsed, editMoment, preconditions),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Why an edit request carries a parameter this server cannot honour without changing the edit,
    /// or null when it carries none.
    /// </summary>
    /// <remarks>
    /// <b>Only the two whose omission changes what is written.</b> <c>sessionID</c> names an edit session this server does
    /// not have, and the edit it describes is the one applied to the only version there is, so ignoring it loses
    /// nothing. <c>useGlobalIds=false</c> and an empty <c>attachments</c> ask for nothing extra. <b><c>gdbVersion</c> is
    /// refused when it names a version other than the default since 2026-11-21 (ADR-309 §2)</b>: it was ignored on the same
    /// argument, and an edit a client directed at another version would have been written to the default one.
    /// </remarks>
    internal static string? EditParameterRefusal(
        IFormCollection form, HttpContext context, bool globalIdsHonoured = false, bool expectedDatesHonoured = false, bool versioned = false)
    {
        // <b>Honoured by applyEdits since 2026-09-15</b> (<see cref="GlobalIdEdits"/>); the single
        // operations take object ids by definition — deleteFeatures names its parameter objectIds.
        if (!globalIdsHonoured
            && string.Equals(Field(form, context, "useGlobalIds"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return "useGlobalIds=true is honoured by applyEdits, not by this operation, which addresses "
                + "features by objectId. Send the edit to applyEdits, or identify the features by objectId.";
        }

        // ADR-300 §5.5: compared by a layer's applyEdits alone, whose object ids are that layer's. Refused elsewhere rather
        // than ignored, since ignoring it would apply an edit its client asked to have refused if the record had moved.
        if (!expectedDatesHonoured && Field(form, context, ExpectedEditDates.Parameter) is not null)
        {
            return "expectedEditDates is compared by a layer's applyEdits, not by this operation. Send the updates to "
                + "the layer's applyEdits.";
        }

        if (!versioned && FeatureServerQueryParameters.GdbVersionRefusal(Field(form, context, "gdbVersion")) is { } versionRefusal)
        {
            return versionRefusal + " Nothing was applied.";
        }

        string? attachments = Field(form, context, "attachments")?.Trim();

        if (attachments is not null && attachments != "{}" && attachments != "[]" && attachments != "null")
        {
            return "'attachments' in applyEdits is refused: attachments are written through "
                + "addAttachment, and a file cannot join this edit's transaction. Nothing was "
                + "applied; send the feature edits without it and add each file with addAttachment.";
        }

        return null;
    }

    /// <summary>Whether an applyEdits request addresses its features by GlobalID.</summary>
    private static bool UsesGlobalIds(IFormCollection form, HttpContext context) =>
        string.Equals(Field(form, context, "useGlobalIds"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a field from the form, falling back to the query string.</summary>
    /// <remarks>
    /// ArcGIS clients POST <c>applyEdits</c> form-encoded. The query string is
    /// accepted too because it makes the endpoint testable with a plain URL, and
    /// because some clients do it for small batches.
    /// </remarks>
    private static string? Field(IFormCollection form, HttpContext context, string name)
    {
        if (form.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues value)
            && !string.IsNullOrWhiteSpace(value))
        {
            return value.ToString();
        }

        return context.Request.Query.TryGetValue(name, out value) && !string.IsNullOrWhiteSpace(value)
            ? value.ToString()
            : null;
    }

    /// <summary>
    /// <c>validateSQL</c>: whether a where clause would be accepted by this layer's query, and why not.
    /// </summary>
    /// <remarks>
    /// <b>The same parser the query uses, against the same columns</b>, so a clause this calls valid
    /// is one the query accepts. Only <c>sqlType=where</c> exists here; the other kinds name SQL this
    /// server never takes from a caller.
    /// </remarks>
    private static async Task ValidateSqlAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        CancellationToken cancellation)
    {
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return;
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        string sqlType = Field(form, context, "sqlType") ?? "where";

        if (!string.Equals(sqlType, "where", StringComparison.OrdinalIgnoreCase))
        {
            await Results.Json(
                new { error = new { code = 400, message = $"sqlType '{sqlType}' is not validated here: only 'where' is, because a where clause is the only SQL this server takes from a caller.", details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        Dictionary<string, FieldType> types = new(StringComparer.OrdinalIgnoreCase);

        foreach (FieldDescription field in described.Fields)
        {
            types[field.Name] = field.Type;
        }

        // V-45: a clause the query would answer is a clause this says is valid — `1=1` and `(1=1) AND …` too.
        (bool? constant, string rest) = FeatureServerQueryParameters.Reduce(Field(form, context, "sql") ?? string.Empty);
        string? error = null;

        bool valid = constant is not null
            || WhereClause.TryParse(
                rest,
                [.. described.Fields.Select(f => f.Name)],
                Graticula.Catalog.LayerDefinition.Quote,
                out _,
                out error,
                types);

        await Results.Json(new
        {
            isValidSQL = valid,
            validationErrors = valid
                ? Array.Empty<object>()
                : [new { errorCode = 400, description = error }],
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>queryDomains</c>: the domains of the named layers — or of every layer — once each by name.
    /// </summary>
    /// <summary>What a network and its layers are, as ArcGIS Pro and field apps read it before they open one — ADR-370 §5.6.</summary>
    private static async Task QueryDataElementsAsync(
        HttpContext context, string serviceName, CatalogFallback catalog, ServiceContexts contexts, HostSettings settings, IProjector projector,
        CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is { } service)
        {
            await Graticula.Host.Network.UtilityNetworkFace.DataElementsAsync(
                context, service, () => ServiceDocumentAsync(context, service, contexts, settings, projector, cancellation), cancellation).ConfigureAwait(false);
        }
    }

    private static async Task QueryDomainsAsync(
        HttpContext context,
        string serviceName,
        CatalogFallback catalog,
        ServiceContexts contexts,
        CancellationToken cancellation)
    {
        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        List<int> asked = [];
        string raw = (Field(form, context, "layers") ?? string.Empty).Trim().Trim('[', ']');

        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int id))
            {
                await Results.Json(
                    new { error = new { code = 400, message = $"'{part}' in 'layers' is not a layer id.", details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status400BadRequest)
                    .ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            asked.Add(id);
        }

        if (asked.Count == 0)
        {
            PublishedService? service = await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false);

            if (service is null)
            {
                return;
            }

            asked = [.. service.LayersAndTables.Select(l => l.LayerIndex)];
        }

        Dictionary<string, object> domains = new(StringComparer.Ordinal);

        foreach (int id in asked)
        {
            PublishedLayer? layer = await ServiceLookup
                .LayerAsync(context, catalog, serviceName, id, cancellation)
                .ConfigureAwait(false);

            if (layer is null)
            {
                return;
            }

            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            IEnumerable<Graticula.Catalog.FieldDomain> found = described.Fields
                .Select(f => f.Domain)
                .Concat(described.Subtypes?.Types.SelectMany(t => t.Domains.Values) ?? [])
                .OfType<Graticula.Catalog.FieldDomain>();

            foreach (Graticula.Catalog.FieldDomain domain in found)
            {
                domains.TryAdd(domain.Name, FeatureServerMetadataWriter.Domain(domain));
            }
        }

        await Results.Json(new { domains = domains.Values }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>calculate</c>: sets fields to values on every feature a where clause selects, as one edit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A value, never an expression.</b> <c>calcExpression</c> may carry <c>sqlExpression</c>, which
    /// is SQL written by the caller and run against the table; it is refused, for the reason the where
    /// grammar exists. <c>{"field": …, "value": …}</c> is what a field calculator's constant is.
    /// </para>
    /// <para>
    /// <b>Through the edit path, not beside it.</b> The selected ids become an update batch and go
    /// through <see cref="PrepareEditAsync"/> and the layer's writer, so domains, editor tracking,
    /// ownership, the capability ceiling and the transaction size apply exactly as they do to
    /// <c>applyEdits</c>, and the edit is all or nothing.
    /// </para>
    /// </remarks>
    private static async Task CalculateAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        LayerConnections connections,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return;
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        Task Refuse(string message) =>
            Results.Json(new { error = new { code = 400, message, details = Array.Empty<string>() } }, statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context);

        if (!layer.Definition.HasIntegerIdentity)
        {
            await Refuse($"Layer {layerId} has no integer object-id column, so its features cannot be addressed (ADR-013 §2a).").ConfigureAwait(false);
            return;
        }

        Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);

        try
        {
            foreach (JsonElement expression in JsonDocument.Parse(Field(form, context, "calcExpression") ?? "[]").RootElement.EnumerateArray())
            {
                string? name = expression.TryGetProperty("field", out JsonElement f) ? f.GetString() : null;

                if (expression.TryGetProperty("sqlExpression", out _))
                {
                    await Refuse("'sqlExpression' is refused: it is SQL written by the caller and run against the table. Send the value to set as 'value'.").ConfigureAwait(false);
                    return;
                }

                if (name is null || !expression.TryGetProperty("value", out JsonElement value))
                {
                    await Refuse("Each 'calcExpression' entry needs 'field' and 'value'.").ConfigureAwait(false);
                    return;
                }

                values[name] = value.Clone();
            }
        }
        catch (JsonException)
        {
            await Refuse("'calcExpression' must be a JSON array of {\"field\", \"value\"}.").ConfigureAwait(false);
            return;
        }

        if (values.Count == 0)
        {
            await Refuse("'calcExpression' names no field to set.").ConfigureAwait(false);
            return;
        }

        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        Dictionary<string, FieldType> types = new(StringComparer.OrdinalIgnoreCase);

        foreach (FieldDescription field in described.Fields)
        {
            types[field.Name] = field.Type;
        }

        // <b>V-45: the constant idioms first.</b> With no `where` this defaulted to the literal `1=1` and handed it
        // straight to a grammar that refuses a comparison of two constants, so `calculate` without a where
        // clause answered *'1' is not a field of this layer*.
        (bool? constant, string rest) = FeatureServerQueryParameters.Reduce(Field(form, context, "where") ?? string.Empty);
        ParsedWhere? where = constant switch
        {
            true => null,
            false => FeatureServerQueryParameters.Nothing,
            _ => null,
        };

        if (constant is null)
        {
            if (!WhereClause.TryParse(
                    rest,
                    [.. described.Fields.Select(f => f.Name)],
                    Graticula.Catalog.LayerDefinition.Quote,
                    out ParsedWhere parsed,
                    out string? whereError,
                    types))
            {
                await Refuse($"'where' could not be parsed. {whereError}").ConfigureAwait(false);
                return;
            }

            where = parsed;
        }

        int ceiling = Math.Min(layer.Cost.MaximumEditsPerTransaction ?? FeatureQuery.MaximumLimit, FeatureQuery.MaximumLimit);
        string oid = layer.Definition.IntegerIdentityColumn!;
        List<long> ids = [];

        await foreach (Feature feature in source
            .ReadAsync(new FeatureQuery(Math.Min(ceiling + 1, FeatureQuery.MaximumLimit), fields: [oid], includeGeometry: false, where: where), cancellation)
            .ConfigureAwait(false))
        {
            ids.Add(Convert.ToInt64(feature[oid], System.Globalization.CultureInfo.InvariantCulture));
        }

        if (ids.Count > ceiling)
        {
            await Refuse($"More than {ceiling} features match, and one calculate is one transaction of at most that many. Narrow the where clause and calculate in parts.").ConfigureAwait(false);
            return;
        }

        string updates = JsonSerializer.Serialize(ids.Select(id =>
        {
            Dictionary<string, object> attributes = new(StringComparer.Ordinal) { [oid] = id };

            foreach ((string name, JsonElement value) in values)
            {
                attributes[name] = value;
            }

            return new { attributes };
        }));

        if (await PrepareEditAsync(context, layer, null, ids.Count == 0 ? null : updates, null, rollbackOnFailure: true, contexts, cancellation)
                .ConfigureAwait(false) is not { } prepared)
        {
            return;
        }

        if (!await RoutesFollowAsync(context, layer, prepared.Batch, cancellation).ConfigureAwait(false))
        {
            return;
        }

        EditOutcome outcome = ids.Count == 0
            ? new EditOutcome([], [], [], RolledBack: false)
            : await connections
                .WriterFor(layer, prepared.Description.Fields, prepared.Description.Tracking, prepared.Description.Subtypes)
                .ApplyAsync(prepared.Batch, cancellation)
                .ConfigureAwait(false);

        await AuditEditsAsync(context, audit, $"{serviceName}/{layerId}", prepared.Parsed, outcome, cancellation).ConfigureAwait(false);

        EditResult? failed = outcome.Updates.Where(u => !u.Succeeded).Cast<EditResult?>().FirstOrDefault();

        await Results.Json(
            outcome.RolledBack
                ? (object)new
                {
                    success = false,
                    updatedFeatureCount = 0,
                    error = new { code = 400, description = $"Nothing was changed: feature {failed?.Identity} refused the value. {failed?.Error}" },
                }
                : new { success = true, updatedFeatureCount = outcome.Updates.Count(u => u.Succeeded) })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>FeatureServer/applyEdits</c>: several layers' edits in one request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Written 2026-09-15, after a review from an ArcGIS user's side found it answered 405.</b>
    /// Runtime's service geodatabase and Field Maps send a feature and its related records here
    /// together, as <c>edits=[{"id":0,"adds":[…]},{"id":1,"updates":[…]}]</c>.
    /// </para>
    /// <para>
    /// <b>Every layer passes the same checks the layer's own applyEdits makes</b>
    /// (<see cref="PrepareEditAsync"/>) before anything is written, so one refused layer refuses the
    /// request rather than half of it.
    /// </para>
    /// <para>
    /// <b>All or nothing is kept across layers, or the request is not taken.</b> With
    /// <c>rollbackOnFailure</c> true — the default — the layers are written in one transaction, which
    /// needs them to be in one database; layers in two databases are refused with that reason, because
    /// committing the first and failing the second is exactly the half-applied edit the flag forbids.
    /// With it false each layer is its own transaction, which is what the caller asked for.
    /// </para>
    /// </remarks>
    private static async Task ServiceApplyEditsAsync(
        HttpContext context,
        string serviceName,
        CatalogFallback catalog,
        LayerConnections connections,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        // ADR-369: what gdbVersion means is asked again of each layer, where the service is known (PrepareEditAsync).
        if (EditParameterRefusal(form, context, globalIdsHonoured: true, versioned: true) is { } refusedParameter)
        {
            await Results.Json(
                new { error = new { code = 400, message = refusedParameter, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        List<(int Id, string? Adds, string? Updates, string? Deletes)> entries = [];

        try
        {
            string raw = Field(form, context, "edits") ?? string.Empty;

            if (raw.Trim().Length == 0)
            {
                throw new JsonException("empty");
            }

            foreach (JsonElement entry in JsonDocument.Parse(raw).RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("id", out JsonElement id) || !id.TryGetInt32(out int layerId))
                {
                    throw new JsonException("no id");
                }

                string? Part(string name) =>
                    entry.TryGetProperty(name, out JsonElement part) && part.ValueKind is not JsonValueKind.Null
                        ? part.GetRawText()
                        : null;

                entries.Add((layerId, Part("adds"), Part("updates"), Graticula.Host.Network.UtilityNetworkFace.Deletes(entry)));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message = "'edits' must be a JSON array of {\"id\": layer id, \"adds\", \"updates\", "
                            + "\"deletes\"}, one entry per layer.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (entries.Select(e => e.Id).Distinct().Count() != entries.Count)
        {
            await Results.Json(
                new { error = new { code = 400, message = "'edits' names a layer more than once; send one entry per layer.", details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        bool rollbackOnFailure = RollbackOnFailure(form, context);
        List<(int Id, PublishedLayer Layer, LayerDescription Description, ApplyEditsRequest.Parsed Parsed, EditBatch Batch)> prepared = [];

        foreach ((int id, string? adds, string? updates, string? deletes) in entries)
        {
            PublishedLayer? layer = await ServiceLookup
                .LayerAsync(context, catalog, serviceName, id, cancellation)
                .ConfigureAwait(false);

            if (layer is null)
            {
                return;
            }

            if (!layer.Definition.HasIntegerIdentity)
            {
                await Results.Json(
                    new { error = new { code = 400, message = $"Layer {id} has no integer object-id column, so its features cannot be addressed for update or delete (ADR-013 §2a).", details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status400BadRequest)
                    .ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            if (await PrepareEditAsync(
                        context, layer, adds, updates, deletes, rollbackOnFailure, contexts, cancellation,
                        UsesGlobalIds(form, context) ? connections : null)
                    .ConfigureAwait(false) is not { } ready)
            {
                return;
            }

            prepared.Add((id, layer, ready.Description, ready.Parsed, ready.Batch));
        }

        List<LayerConnections.LayerEdit> edits =
            [.. prepared.Select(p => new LayerConnections.LayerEdit(p.Layer, p.Description, p.Batch))];

        IReadOnlyList<EditOutcome> outcomes;

        if (rollbackOnFailure && edits.Count > 1)
        {
            if (!LayerConnections.OneTransactionHolds(edits))
            {
                await Results.Json(
                    new
                    {
                        error = new
                        {
                            code = 400,
                            message = "These layers are not in one database, so their edits cannot be kept or "
                                + "discarded together, and rollbackOnFailure asks for exactly that. Send "
                                + "rollbackOnFailure=false to write each layer on its own, or send the layers "
                                + "in separate requests.",
                            details = Array.Empty<string>(),
                        },
                    },
                    statusCode: StatusCodes.Status400BadRequest)
                    .ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        foreach (LayerConnections.LayerEdit edit in edits)
        {
            if (!await RoutesFollowAsync(context, edit.Layer, edit.Batch, cancellation).ConfigureAwait(false))
            {
                return;
            }
        }

        if (rollbackOnFailure && edits.Count > 1)
        {
            outcomes = await connections.ApplyTogetherAsync(edits, cancellation).ConfigureAwait(false);
        }
        else
        {
            List<EditOutcome> each = [];

            foreach (LayerConnections.LayerEdit edit in edits)
            {
                each.Add(await connections
                    .WriterFor(edit.Layer, edit.Description.Fields, edit.Description.Tracking, edit.Description.Subtypes)
                    .ApplyAsync(edit.Batch, cancellation)
                    .ConfigureAwait(false));
            }

            outcomes = each;
        }

        DateTimeOffset? editMoment = string.Equals(
                Field(form, context, "returnEditMoment"), "true", StringComparison.OrdinalIgnoreCase)
            ? prepared.Count > 0 && prepared[0].Layer.ServiceBranchVersioned
                ? await connections.DatabaseNowAsync(prepared[0].Layer, cancellation).ConfigureAwait(false)
                : context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()
            : null;

        List<object> response = [];

        for (int i = 0; i < prepared.Count; i++)
        {
            await AuditEditsAsync(
                context, audit, $"{serviceName}/{prepared[i].Id}", prepared[i].Parsed, outcomes[i], cancellation)
                .ConfigureAwait(false);

            Dictionary<string, object> one = new() { ["id"] = prepared[i].Id };

            foreach ((string key, object value) in (Dictionary<string, object>)ApplyEditsResponse.Build(outcomes[i], prepared[i].Parsed, editMoment))
            {
                one[key] = value;
            }

            response.Add(one);
        }

        await Results.Json(response).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Everything one layer's edits have to pass before they are written: the capability ceiling,
    /// the edit privileges, the parse and the transaction size — or null when a refusal has been
    /// written.
    /// </summary>
    /// <remarks>
    /// <b>Extracted 2026-09-15 for the service-level <c>applyEdits</c></b>, which asks the same
    /// questions of every layer it names. A second copy of these checks is how one surface comes
    /// to allow an edit the other refuses.
    /// </remarks>
    internal static async Task<(LayerDescription Description, ApplyEditsRequest.Parsed Parsed, EditBatch Batch)?> PrepareEditAsync(
        HttpContext context,
        PublishedLayer layer,
        string? adds,
        string? updates,
        string? deletes,
        bool rollbackOnFailure,
        ServiceContexts contexts,
        CancellationToken cancellation,
        LayerConnections? byGlobalId = null,
        string? expectedEditDates = null)
    {
        if (await RefusedByCeilingAsync(context, layer, adds, updates, deletes)
            .ConfigureAwait(false))
        {
            return null;
        }

        Task RefuseRequest(string message) =>
            Results.Json(new { error = new { code = 400, message, details = Array.Empty<string>() } }, statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context);

        // ADR-370 §5.6: a network's own layers are the server's to write, and an association's type may come in words.
        (string? notTheirs, adds, updates) = await Graticula.Host.Network.UtilityNetworkFace.EditsAsync(context, layer, adds, updates).ConfigureAwait(false);

        if (notTheirs is null)
        {
            // ADR-371 §5.6: and so are those of a parcel fabric.
            (notTheirs, adds, updates) = await Graticula.Host.Network.ParcelFabricFace.EditsAsync(context, layer, adds, updates, deletes).ConfigureAwait(false);
        }

        if (notTheirs is not null)
        {
            await RefuseRequest(notTheirs).ConfigureAwait(false);
            return null;
        }

        // ADR-300 §5.5: read before anything is resolved, so a malformed one refuses the request and nothing else is asked.
        Dictionary<string, long?>? expectedDates = null;

        if (expectedEditDates is not null)
        {
            if (!ExpectedEditDates.TryParse(expectedEditDates, out Dictionary<string, long?> read, out string? unreadableDates))
            {
                await RefuseRequest(unreadableDates!).ConfigureAwait(false);
                return null;
            }

            expectedDates = read;
        }

        Dictionary<Guid, long>? resolvedGlobalIds = null;
        HashSet<long> placeholders = [];

        // <b>Whose layer it is, for adds, updates and deletes alike — ADR-075.</b> Adds used to ask
        // for features:edit and changes for features:fullEdit or, on a tracked layer, the caller's
        // own features (ADR-064); none of it asked whose layer this was. Owner, administrator or a
        // shared-update group now, and one question for all three kinds of edit.
        if ((adds is not null || updates is not null || deletes is not null)
            && !await Authorize.RequireEditAsync(context, Privilege.FeaturesEdit, layer, addsOnly: updates is null && deletes is null,
                    updatesThroughView: updates is not null && deletes is null && (adds is null || Authorize.AddsThroughView(layer)))
                .ConfigureAwait(false))
        {
            return null;
        }

        // ADR-369 §5.5: the version is one the caller may edit, and no other session is editing it.
        if (await BranchVersioning.EditRefusalAsync(context, layer, cancellation).ConfigureAwait(false) is { } notInVersion)
        {
            await Results.Json(
                    new { error = new { code = notInVersion.Status, message = notInVersion.Message, details = Array.Empty<string>() } },
                    statusCode: notInVersion.Status)
                .ExecuteAsync(context).ConfigureAwait(false);
            return null;
        }

        (_, LayerDescription description) = await contexts.GetAsync(layer, cancellation)
            .ConfigureAwait(false);

        // <b>`useGlobalIds=true`: resolved to object ids after the privileges and before the parse</b>,
        // so the edit that is checked and written is the one every other door writes (GlobalIdEdits).
        if (byGlobalId is not null)
        {
            Task Refuse(string message) =>
                Results.Json(new { error = new { code = 400, message, details = Array.Empty<string>() } }, statusCode: StatusCodes.Status400BadRequest)
                    .ExecuteAsync(context);

            if (GlobalIds.FieldOf(description.Fields) is not { } globalIdField)
            {
                await Refuse(
                    $"useGlobalIds=true: layer '{layer.Definition.Name}' has no GlobalID field, so no feature can be "
                    + $"named by one. An administrator adds it with POST /admin/hosted/{layer.Definition.Name}/global-ids.")
                    .ConfigureAwait(false);
                return null;
            }

            if (!GlobalIdEdits.TryCollect(updates, deletes, globalIdField, out HashSet<Guid> referenced, out string? unreadable))
            {
                await Refuse(unreadable!).ConfigureAwait(false);
                return null;
            }

            IReadOnlyDictionary<Guid, long> objectIds = await byGlobalId
                .ObjectIdsOfAsync(layer, globalIdField, referenced, cancellation)
                .ConfigureAwait(false);

            // <b>ADR-300 §5.5: with expectedEditDates, a GlobalID nothing carries is that feature's 404, not the request's
            // 400</b> — a record deleted while its device was offline. It stands as an identity no row has, so the writer
            // answers it as missing in its place, and the response gives it back its GlobalID.
            if (expectedDates is not null)
            {
                Dictionary<Guid, long> withPlaceholders = new(objectIds);
                long next = long.MaxValue;

                foreach (Guid absent in referenced.Where(r => !objectIds.ContainsKey(r)))
                {
                    withPlaceholders[absent] = next;
                    placeholders.Add(next);
                    next--;
                }

                objectIds = withPlaceholders;
                resolvedGlobalIds = withPlaceholders;
            }

            (updates, deletes) = GlobalIdEdits.Rewrite(
                updates, deletes, globalIdField, layer.Definition.IntegerIdentityColumn!, objectIds, out List<Guid> missing);

            if (missing.Count > 0)
            {
                await Refuse(GlobalIdEdits.Unknown(missing)).ConfigureAwait(false);
                return null;
            }
        }

        ApplyEditsRequest.Parsed? parsed = ApplyEditsRequest.TryParse(
            adds, updates, deletes,
            rollbackOnFailure,
            layer.Definition, description.Fields,
            out string? malformed);

        if (parsed is null)
        {
            await Results.Json(
                new { error = new { code = 400, message = malformed, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return null;
        }

        // <b>The edit ceiling, after parsing and before writing</b> — Q-113. It has
        // to be here: the count is only known once the batch has parsed, and the
        // thing being bounded is the transaction, not the parse. A batch refused at
        // this point has cost memory and no database work, which is the cheaper half
        // of the two.
        //
        // <b>Refused rather than truncated, and this is the one ceiling in Q-113 that
        // must not truncate.</b> Shortening a response is a smaller answer to the
        // same question; shortening a transaction is a *different edit* than the one
        // the caller asked for, applied silently. `rollbackOnFailure` exists so a
        // caller can insist on all-or-nothing, and a server that quietly applied
        // half would break that guarantee while reporting success.
        if (layer.Cost.MaximumEditsPerTransaction is { } maximumEdits
            && parsed.Batch.Count > maximumEdits)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message =
                            $"This batch carries {parsed.Batch.Count} edits and this service "
                            + $"accepts at most {maximumEdits} in one transaction. It is refused "
                            + "rather than trimmed: applying part of a batch would be a different "
                            + "edit than the one requested, and rollbackOnFailure exists so a "
                            + "caller can require all or nothing.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return null;
        }

        // ADR-378 §5.8: where routes and events are is edited by the linear referencing system, which has the rest follow.
        (string? kept, EditBatch coming) = await Graticula.Host.Network.LinearReferencingEndpoints.ComingAsync(context, layer, parsed.Batch, cancellation).ConfigureAwait(false);

        if (kept is not null)
        {
            await RefuseRequest(kept).ConfigureAwait(false);
            return null;
        }

        Dictionary<long, long?>? expectsEdited = null;

        if (expectedDates is not null)
        {
            if (!ExpectedEditDates.TryResolve(expectedDates, resolvedGlobalIds, out Dictionary<long, long?> byIdentity, out string? unresolved))
            {
                await RefuseRequest(unresolved!).ConfigureAwait(false);
                return null;
            }

            expectsEdited = byIdentity;
            context.Items[ExpectedEditDates.ItemKey] = new ExpectedEditDates.Report(
                resolvedGlobalIds?.ToDictionary(pair => pair.Value, pair => pair.Key) ?? [], placeholders);
        }

        // <b>The account signs what it writes, and own-only rides on the batch — ADR-064.</b> The
        // writer fills a tracked layer's creator and editor columns with this name and, for a
        // features:edit caller, changes only rows whose creator it is.
        return (description, parsed, coming with
        {
            Editor = context.Features.Get<RequestPrincipal>()!.QualifiedName,
            OwnOnly = OwnOnlyFor(context, layer, description),
            KeepsGlobalIds = byGlobalId is not null,
            ExpectsEdited = expectsEdited,
        });
    }

    /// <summary>Lets routes follow a centerline that is about to be drawn again (ADR-378 §5.8); false when the refusal is written.</summary>
    internal static async Task<bool> RoutesFollowAsync(HttpContext context, PublishedLayer layer, EditBatch batch, CancellationToken cancellation)
    {
        if (await Graticula.Host.Network.LinearReferencingEndpoints.FollowAsync(context, layer, batch, cancellation).ConfigureAwait(false) is not { } refused)
        {
            return true;
        }

        await Results.Json(new { error = new { code = refused.Status, message = refused.Message, details = Array.Empty<string>() } }, statusCode: refused.Status)
            .ExecuteAsync(context).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// Whether this caller's updates and deletes reach only the rows they added — ADR-115. The layer asks for it, it
    /// records who added each row, and the caller is neither its owner nor an administrator.
    /// </summary>
    internal static bool OwnOnlyFor(HttpContext context, PublishedLayer layer, LayerDescription description)
    {
        if (!layer.EditOwnOnly || description.Tracking?.Creator is null)
        {
            return false;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return !LayerAccess.MayManage(layer.Owner, current.Principal, current.Authorization);
    }

    /// <summary>
    /// Whether one failure abandons the batch.
    /// </summary>
    /// <remarks>
    /// <b>Defaults to true, where ArcGIS defaults to false.</b> Partial
    /// application leaves the client responsible for reconciling a half-applied
    /// batch, and a client that does not read the per-feature results has
    /// silently lost data it believes it saved. The dangerous mode is available
    /// and has to be asked for.
    /// </remarks>
    private static bool RollbackOnFailure(IFormCollection form, HttpContext context)
    {
        string? value = Field(form, context, "rollbackOnFailure");

        return value is null
            || !bool.TryParse(value, out bool requested)
            || requested;
    }

    internal static Task AuditEditsAsync(
        HttpContext context,
        IAuditLog audit,
        string layerName,
        ApplyEditsRequest.Parsed parsed,
        EditOutcome outcome,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        int failed = 0;

        foreach (IReadOnlyList<EditResult> results in
            (IReadOnlyList<EditResult>[])[outcome.Adds, outcome.Updates, outcome.Deletes])
        {
            foreach (EditResult result in results)
            {
                if (!result.Succeeded)
                {
                    failed++;
                }
            }
        }

        // Counts, not the features themselves. An audit row per edited feature
        // would make a ten-thousand-feature sync write ten thousand audit rows,
        // and the question an audit answers here is "who changed this layer and
        // how much", not "what were the coordinates".
        return audit.RecordAsync(
            new AuditEvent(
                current.Principal.Id,
                current.QualifiedName,
                CallerAddress.Of(context)?.ToString(),
                "layer.applyEdits",
                layerName,
                JsonSerializer.Serialize(new
                {
                    adds = parsed.Batch.Adds.Count,
                    updates = parsed.Batch.Updates.Count,
                    deletes = parsed.Batch.Deletes.Count,
                    rejected = parsed.RejectedAdds.Count + parsed.RejectedUpdates.Count
                        + parsed.RejectedDeletes.Count,
                    failed,
                    outcome.RolledBack,
                }),

                // Rejections count. Counting only writer failures reported a
                // batch as successful when a feature never reached the writer,
                // which is the same mistake that made all-or-nothing a lie.
                !outcome.RolledBack && failed == 0
                    && parsed.RejectedAdds.Count == 0
                    && parsed.RejectedUpdates.Count == 0
                    && parsed.RejectedDeletes.Count == 0),
            cancellation);
    }

    /// <summary>
    /// What this caller may actually do with this layer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Per caller, not per service.</b> A client reads this string to decide
    /// whether to show an edit button, so reporting the service's theoretical
    /// capability would put that button in front of somebody who will be refused
    /// when they press it — never-degrade-silently, inverted.
    /// </para>
    /// <para>
    /// A layer with no integer object id can never be edited whatever the
    /// caller holds, because there is no way to name a row (ADR-013 §2a).
    /// </para>
    /// </remarks>
    /// <summary>
    /// What the caller may do across a whole service.
    /// </summary>
    /// <remarks>
    /// <b>The intersection, not the union.</b> One layer that cannot be served
    /// through ArcGIS — no integer identity, ADR-013 §2a — makes the service
    /// read-only, because a client reads one capabilities string for the service
    /// and offers one edit button. Claiming Update because two layers of three
    /// support it puts that button in front of a refusal. Since 2026-09-10 one layer whose
    /// relation the database will not write to does the same, by
    /// <see cref="WritabilityOf(System.Collections.Generic.IEnumerable{LayerDescription})"/>
    /// — [D-231](../../docs/architecture-debt.md).
    /// </remarks>
    /// <summary>
    /// What this caller may do in this service — the intersection of three things.
    /// </summary>
    /// <remarks>
    /// <b>ADR-031, and the shape is the decision.</b> Effective capability is what
    /// the data supports, intersected with what the service is configured to offer,
    /// intersected with what the caller's privileges allow. The first two lines
    /// below are the data; <c>PrivilegedCapabilities</c> is the caller;
    /// <c>Limits.Restrict</c> is the configuration, and it can only remove. There is
    /// no branch here that adds a capability, which is what stops a configured
    /// service from handing out what a role does not carry.
    /// </remarks>
    /// <param name="context">The request, for the caller's privileges.</param>
    /// <param name="service">The service.</param>
    /// <param name="writable">
    /// Whether the database will take writes to every layer's relation, from
    /// <see cref="WritabilityOf(System.Collections.Generic.IEnumerable{LayerDescription})"/>,
    /// or null where no layer was described.
    /// </param>
    /// <returns>The capability string.</returns>
    private static string CapabilitiesFor(
        HttpContext context, PublishedService service, bool? writable)
    {
        if (service.LayersAndTables.Count == 0 || service.LayersAndTables.Any(l => !l.Definition.HasIntegerIdentity))
        {
            return Join(service.Limits.Restrict(["Query"]));
        }

        return CapabilitiesFor(context, service.LayersAndTables[0], service.Limits, writable);
    }

    /// <summary>
    /// What this caller may do with a whole service, exactly as its document says it — for ADR-288's replica
    /// operations, which a caller may use where the document offers them an edit.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="contexts">Where a layer's shape comes from, cached.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The capabilities string, before <c>Sync</c> is added.</returns>
    internal static async Task<string> ServiceCapabilitiesAsync(
        HttpContext context, PublishedService service, ServiceContexts contexts, CancellationToken cancellation) =>
        CapabilitiesFor(context, service, await WritabilityOfAsync(service, contexts, cancellation).ConfigureAwait(false));

    /// <summary>The service-wide answer, for a caller holding a service rather than its shapes.</summary>
    /// <param name="service">The service.</param>
    /// <param name="contexts">Where a layer's shape comes from, cached.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>What <see cref="WritabilityOf"/> makes of every layer.</returns>
    /// <remarks>
    /// <b>For the group-layer document, which is the one place that has a service and no
    /// shapes.</b> The service document and <c>/FeatureServer/layers</c> describe every layer
    /// on their way to the answer and pass what they already have; this route answered from
    /// the catalogue alone, and after [D-231](../../docs/architecture-debt.md) that is no longer
    /// enough to know what the service may offer.
    /// </remarks>
    private static async Task<bool?> WritabilityOfAsync(
        PublishedService service, ServiceContexts contexts, CancellationToken cancellation)
    {
        List<LayerDescription> shapes = [];

        foreach (PublishedLayer layer in service.LayersAndTables)
        {
            (_, LayerDescription described) =
                await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            shapes.Add(described);
        }

        return WritabilityOf(shapes);
    }

    /// <summary>
    /// Whether the database will take a write to every one of these layers.
    /// </summary>
    /// <param name="described">The shapes, one per layer of a service.</param>
    /// <returns>False if any refuses writes, true if all take them, null if any was unknown.</returns>
    /// <remarks>
    /// <para>
    /// <b>The same intersection the identity rule uses, for the same reason —
    /// [D-231](../../docs/architecture-debt.md).</b> A client reads one capabilities string
    /// for a service and offers one edit button, so a service holding one materialized view
    /// beside three tables must not advertise editing: three of the four edits would work and
    /// the fourth would be refused by PostgreSQL after the client had already committed to
    /// the batch.
    /// </para>
    /// <para>
    /// <b>Unknown propagates and does not become a no.</b> A layer nobody could describe is
    /// not a layer known to be read-only, and taking a capability away on an absence would
    /// make an outage look like a configuration choice — indistinguishable, in the document,
    /// from an operator having set the ceiling.
    /// </para>
    /// </remarks>
    private static bool? WritabilityOf(IEnumerable<LayerDescription> described)
    {
        bool? all = true;

        foreach (LayerDescription one in described)
        {
            if (one.Writable is false)
            {
                return false;
            }

            if (one.Writable is null)
            {
                all = null;
            }
        }

        return all;
    }

    /// <summary>The capability string for a layer resolved without its service.</summary>
    /// <remarks>
    /// <b>This passed `Unset` until 2026-08-26 — [D-179](../../docs/architecture-debt.md).</b>
    /// The layer document is what an ArcGIS client reads before deciding whether it may edit,
    /// and it was the one document on this server that ignored the service's capability
    /// ceiling: a service configured to `Query` advertised `Query,Create,Update,Delete` here
    /// while the service document, which resolves a service and therefore had the ceiling in
    /// hand, said `Query`. Two documents, one service, and the wrong one is the one clients
    /// read. `PublishedLayer` now carries the ceiling beside the cost ceilings it always
    /// carried.
    /// </remarks>
    private static string CapabilitiesFor(
        HttpContext context, PublishedLayer layer, bool? writable) =>
        CapabilitiesFor(context, layer, CeilingOf(layer), writable);

    /// <summary>The service's capability ceiling as limits, from a layer alone.</summary>
    private static ServiceCapabilityLimits CeilingOf(PublishedLayer layer) =>
        layer.CapabilityCeiling is null
            ? ServiceCapabilityLimits.Unset
            : new ServiceCapabilityLimits(null, null, layer.CapabilityCeiling, null);

    /// <summary>What this caller may do with this layer, under this ceiling.</summary>
    /// <param name="context">The request, for the caller's privileges.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="limits">The service's configured ceiling.</param>
    /// <param name="writable">
    /// Whether the database will take writes to the relation behind it —
    /// <see cref="LayerDescription.Writable"/> — or null when nothing asked.
    /// </param>
    /// <returns>The capability string.</returns>
    /// <remarks>
    /// <para>
    /// <b><c>internal</c> rather than <c>private</c> so a test can drive the decision
    /// directly.</b> The alternative was a conformance test needing a running server, a
    /// registered data source and a materialized view built by hand, which is a test nobody
    /// runs before pushing — and this decision is exactly the kind that has to be falsified
    /// rather than read. <c>TheLayerDocumentDoesNotOfferAnEditTheDatabaseRefusesTests</c>.
    /// </para>
    /// </remarks>
    internal static string CapabilitiesFor(
        HttpContext context, PublishedLayer layer, ServiceCapabilityLimits limits, bool? writable)
    {
        if (!layer.Definition.HasIntegerIdentity)
        {
            return Join(limits.Restrict(["Query"]));
        }

        /*
          <b>The database's answer, and it used to be nobody's — [D-231](../../docs/architecture-debt.md),
          2026-09-10.</b> Everything below this line reasons about the *caller*:
          `PrivilegedCapabilities` reads their privileges and `Limits.Restrict` reads the
          service's configuration. Neither asks whether the thing underneath will take a write,
          so a layer over a materialized view or a join view — relations PostgreSQL refuses
          every write to — advertised `Query,Create,Update,Delete` and then answered `42809` or
          `55000` to every edit. Measured across four relation kinds on 2026-09-10: all four
          advertised editing, two of them accepted none of it.

          <b>Advertising an operation the store will refuse is [ADR-008](../../docs/adr/ADR-008-query-engine.md)
          §2 broken outright</b> — *never degrade silently*, whose whole point is that a
          capability report exists so a client does not have to discover a limit by hitting it.

          <b>The same shape as the identity guard above, deliberately.</b> That one is *there is
          no way to name a row*; this one is *there is no way to write one*. Both are facts about
          the data rather than about the caller, both remove rather than add, and both leave
          `Query` — a relation nobody can write to is still one anybody may read.

          <b>`is false`, not `is not true`.</b> Null means nothing asked — a service document
          assembled without a describe, or a source that could not be reached — and taking a
          capability away on an absence would make an outage indistinguishable, in the document,
          from an operator having configured the service read-only.
        */
        if (writable is false)
        {
            return Join(limits.Restrict(["Query"]));
        }

        // ADR-075: whose layer it is, asked exactly as the write path asks it. `Create` came off a layer with
        // Z or M in v1.0.113 and back on when `applyEdits` learnt to store them — ADR-077 §10.
        List<string> offered = PrivilegedCapabilities(context, layer);

        return Join(limits.Restrict(offered));
    }

    /// <summary>Whether the service offers export to this caller as a reader — ADR-106 §5.5.</summary>
    /// <remarks>
    /// <para>
    /// <b><c>Extract</c> is not in any capability string this server writes — the ArcGIS veteran's review of
    /// 2026-11-03, ADR-106 §5.5 as amended that day.</b> From 2026-09-30 it was named to a signed-in caller where the owner had chosen it, as ArcGIS Online names it where
    /// others may export. What an ArcGIS client does on reading it is call <c>createReplica</c>: the ArcGIS API for
    /// Python's <c>replicas.create</c> returns nothing without <c>Extract</c> or <c>syncEnabled</c> and posts
    /// <c>createReplica</c> with it (<c>arcgis/features/layer.py</c>, read 2026-11-03), and that operation was not served
    /// here (ADR-082) — so the word invited a 404 and answered nothing an ArcGIS client could reach. Since ADR-288 it is
    /// served, but only to a caller who may edit a sync-enabled hosted service and only as a mobile geodatabase, so
    /// <c>Extract</c> offered to a reader would still invite a refusal. Online's own
    /// <i>Export Data</i> is a portal operation (<c>content/users/{u}/export</c>), not served here either (ADR-106).
    /// </para>
    /// <para>
    /// <b>The owner's choice is kept, enforced and still read</b>: Studio's <i>Export data</i> asks the content listing's
    /// <c>exportsData</c>, which is this or managing the item, and the export route asks the same
    /// ceiling at the start and at every download. <c>updateDefinition</c> and the administration document still carry
    /// <c>Extract</c> as the owner's setting, which is what they describe.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="ceiling">The service's ceiling as served: the administrator's, narrowed to what the owner chose.</param>
    internal static bool OffersExtract(HttpContext context, PublishedLayer layer, IReadOnlyCollection<string>? ceiling)
    {
        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();

        return current is { Principal.IsAnonymous: false } && ceiling?.Contains("Extract") == true;
    }

    /// <summary>
    /// Refuses a request for one capability the service's ceiling excludes.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="capability">What this request needs — `Query`, `Extract`.</param>
    /// <returns>True when it has answered and the caller must stop.</returns>
    /// <remarks>
    /// <b>[D-180](../../docs/architecture-debt.md): reading was the half that kept
    /// answering.</b> ADR-031 §2a keeps `Query` revocable because *a service that exists and
    /// answers nothing is a legitimate state during an incident*, and that state was
    /// advertised and not entered — the document said `Create` and the query returned rows.
    /// Editing was repaired first ([D-179](../../docs/architecture-debt.md)) and leaving
    /// reading behind made the setting worse rather than better: half a control is one an
    /// operator tests once and trusts twice.
    /// </remarks>
    private static Task<bool> RefusedByCeilingAsync(
        HttpContext context, PublishedLayer layer, string capability) =>
        RefusedByCeilingAsync(
            context,
            layer,
            [capability],
            layer.CapabilityCeiling);

    /// <summary>
    /// Refuses an edit the service's capability ceiling excludes, and says which.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer being edited.</param>
    /// <param name="adds">The adds payload, or null.</param>
    /// <param name="updates">The updates payload, or null.</param>
    /// <param name="deletes">The deletes payload, or null.</param>
    /// <returns>True when it has answered and the caller must stop.</returns>
    /// <remarks>
    /// <para>
    /// <b>403 rather than 400 or 404 — [D-179](../../docs/architecture-debt.md).</b> The
    /// request is well formed, so 400 would be a lie; the service exists and the caller can
    /// already see it, so 404 would hide nothing it has not already shown. ADR-031 §2a's
    /// wording is the one to answer with: this service *is running and refusing*, and the
    /// message says so and names the setting rather than the caller, because nothing about the
    /// caller would change the answer.
    /// </para>
    /// <para>
    /// <b>Every excluded operation in the batch is named, not the first.</b> An `applyEdits`
    /// carrying adds and deletes against a `Query,Create` ceiling fails for one reason, and an
    /// operator who fixes only the half the message mentioned would come straight back.
    /// </para>
    /// </remarks>
    private static async Task<bool> RefusedByCeilingAsync(
        HttpContext context,
        PublishedLayer layer,
        string? adds,
        string? updates,
        string? deletes)
    {
        List<string> needed = [];

        if (adds is not null)
        {
            needed.Add("Create");
        }

        if (updates is not null)
        {
            needed.Add("Update");
        }

        if (deletes is not null)
        {
            needed.Add("Delete");
        }

        return await RefusedByCeilingAsync(context, layer, needed, layer.CapabilityCeiling)
            .ConfigureAwait(false);
    }

    /// <summary>The one place a ceiling refusal is written, for every capability.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="needed">What this request needs.</param>
    /// <param name="ceiling">The service's ceiling, or null when it has none.</param>
    /// <returns>True when it has answered.</returns>
    private static async Task<bool> RefusedByCeilingAsync(
        HttpContext context,
        PublishedLayer layer,
        IReadOnlyList<string> needed,
        IReadOnlyList<string>? ceiling)
    {
        // A one-way copy offers only reading, and the synchronisation that keeps it writes it all the same (ADR-372 §5.6).
        if (ceiling is null || context.Items.ContainsKey(Authentication.SynchronisingKey))
        {
            return false;
        }

        string[] refused = [.. needed.Where(c => CapabilityCeilings.Refuses(layer, c))];

        if (refused.Length == 0)
        {
            return false;
        }

        await Results.Json(
            new
            {
                error = new
                {
                    code = 403,
                    message = CapabilityCeilings.Explain(layer, refused),
                    details = Array.Empty<string>(),
                },
            },
            statusCode: StatusCodes.Status403Forbidden)
            .ExecuteAsync(context).ConfigureAwait(false);

        return true;
    }

    /// <summary>What this caller may do to this layer, before the service and the data narrow it.</summary>
    /// <remarks>
    /// <para>
    /// <b>Whose layer it is — owner decision 2026-09-16,
    /// [ADR-075](../../docs/adr/ADR-075-a-layer-is-edited-by-its-owner.md).</b> The owner, an
    /// administrator and a shared-update group are offered <c>Create</c>, <c>Update</c> and
    /// <c>Delete</c>; everybody else is offered <c>Query</c>. The answer is
    /// <see cref="Authorize.EditRightOf"/>, the same call the write path makes, because an
    /// advertisement that follows a second copy of the rule is how a client is offered an edit
    /// button that answers 403 (ADR-008 §2).
    /// </para>
    /// <para>
    /// <b>It was privileges alone before</b>: <c>features:edit</c> offered <c>Create</c> on every
    /// readable layer, and <c>features:fullEdit</c> — or <c>features:edit</c> on a layer that
    /// records its creators (ADR-064) — offered <c>Update</c> and <c>Delete</c>. And a shared-update
    /// group, which the write path honoured, was offered nothing here, so its members were refused
    /// by the document and admitted by the endpoint.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    private static List<string> PrivilegedCapabilities(HttpContext context, PublishedLayer layer)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return Authorize.EditRightOf(current, layer) == LayerAccess.EditRight.None
            ? ["Query"]
            : ["Query", "Create", "Update", "Delete"];
    }

    /// <summary>
    /// The capability string, and an empty set is spelled as the empty string.
    /// </summary>
    /// <remarks>
    /// <b>A service configured to offer nothing says so.</b> ADR-031 §2a keeps
    /// <c>Query</c> revocable on purpose — a service that is running and refusing is
    /// a state distinct from stopped — so this has to be able to produce an empty
    /// value rather than quietly falling back to <c>Query</c>, which would make the
    /// setting look applied while doing nothing.
    /// </remarks>
    private static string Join(IReadOnlyList<string> capabilities)
    {
        /*
          <b><c>Editing</c> is derived, not chosen — [Q-145](../../docs/open-questions.md),
          answered 2026-09-09 from the published specification.</b> The ArcGIS REST reference
          states the rule in one sentence: *the `Editing` capability is included if `Create`,
          `Delete`, and `Update` is enabled and `allowGeometryUpdates` is `true`.* That is a
          derivation, so emitting it is not a guess and not an unrequested capability (§82) —
          it is a restatement of three tokens already advertised.

          <b>No client needs it, and that is why this stayed open.</b> The granular three are
          what an editing client acts on, nothing had been reported, and Q-145 recommended
          waiting for a measurement rather than emitting a token on a hunch. The measurement
          turned out to be unnecessary: the specification says when the token appears, and this
          server met every part of that condition while omitting it.

          <b>Derived here rather than in `PrivilegedCapabilities`, because here is the final
          set.</b> A service's configured ceiling restricts before this point ([ADR-031](../../docs/adr/ADR-031-service-capability-configuration.md)),
          so a deployment that turns `Delete` off stops advertising `Editing` in the same
          breath — which is the whole reason configuration only ever restricts.

          <b><c>allowGeometryUpdates</c> needs no separate test.</b> `FeatureServerMetadataWriter`
          computes it as *the set contains `Update`*, so it is true whenever the three are, and
          checking it again here would be one fact asked in two places.
        */
        bool editing =
            capabilities.Contains("Create")
            && capabilities.Contains("Update")
            && capabilities.Contains("Delete");

        return string.Join(",", editing ? [.. capabilities, "Editing"] : capabilities);
    }

    /// <summary>How long a first-start setup token lasts.</summary>
    /// <remarks>
    /// Long enough to read a log and make a request; short enough that a token
    /// sitting in the log of a server nobody finished setting up is not a
    /// standing invitation.
    /// </remarks>
    private static readonly TimeSpan SetupTokenLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// ADR-015 §6: issues a one-time setup token if there is no administrator.
    /// </summary>
    /// <remarks>
    /// Runs after the schema handshake, so a server that is about to refuse to
    /// start does not first print a credential into the log.
    /// </remarks>
    /// <summary>
    /// Registers the datastore as a data source, so hosted data can exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This repairs a feature that was never reachable.</b> <c>is_hosted</c>
    /// has been a column since schema version 1 and every insert wrote
    /// <c>false</c>, so no layer was ever hosted, so Q-67's rule — vector tiles
    /// come only from hosted data — refused every layer that has ever existed.
    /// The gap was invisible because the tile surface did not exist to be
    /// refused by it.
    /// </para>
    /// <para>
    /// <b>A failure here is loud and not fatal.</b> Feature services do not need
    /// the datastore registered; only hosted data does — and, until ADR-095 made
    /// registered PostGIS layers tileable (2026-09-29), every tile did. Refusing to
    /// start would take a working server down over a capability the deployment may
    /// never use.
    /// </para>
    /// </remarks>
    private static async Task EnsureDatastoreAsync(
        IServiceProvider services, HostSettings settings, ILogger logger)
    {
        try
        {
            await services.GetRequiredService<IAdminCatalog>()
                .EnsureDatastoreAsync(DatastoreConnection(settings.PlatformStore), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (NpgsqlException e)
        {
            Log.DatastoreNotRegistered(logger, e.Message);
        }
    }

    /// <summary>
    /// The one route that must answer while every dependency is gone.
    /// </summary>
    /// <remarks>
    /// <b>A name rather than four string literals, because three of the four were a
    /// guard and the fourth was the route itself.</b> Setup, the dirty-password gate and
    /// the anonymous-surface list each exempt this path, and every exemption is only as
    /// good as somebody spelling it the same way. The middleware exemption added
    /// 2026-08-20 is the fourth, and it is the one whose absence made the other three
    /// pointless during an outage.
    /// </remarks>
    private const string LivenessPath = "/healthz/live";

    /// <summary>Where a rewritten HEAD remembers what the client actually sent.</summary>
    /// <remarks>
    /// <b>[D-121](../../docs/architecture-debt.md).</b> The rewrite that makes every GET route
    /// answer HEAD has to happen in front of routing, and the request log runs behind it, so the
    /// method the log would read is the rewritten one. One item, read in the one place that cares.
    /// </remarks>
    private const string AskedWith = "graticula.asked-with";

    /// <summary>What the client sent, whether or not it was rewritten on the way in.</summary>
    /// <param name="context">The request.</param>
    /// <returns>The method as the client wrote it.</returns>
    private static string AskedMethod(HttpContext context) =>
        context.Items.TryGetValue(AskedWith, out object? asked) && asked is string method
            ? method
            : context.Request.Method;

    /// <summary>
    /// A gate that refuses while one database is out of service.
    /// </summary>
    /// <param name="quiesce">The register of what an operator has taken out.</param>
    /// <param name="connectionString">The database this gate is about.</param>
    /// <returns>An action that throws when that database is quiesced.</returns>
    /// <remarks>
    /// <b>For pools that are not <see cref="LayerConnections"/>'s.</b> Every registered source is
    /// handed out through <c>PoolFor</c>, which carries this check; the datastore has a second
    /// pool of its own, and this is how that one gets the same refusal. See
    /// <c>PostGisImporter.OpenAsync</c> for what it cost to find that out.
    /// </remarks>
    private static Action RefusalWhen(SourceQuiesce quiesce, string connectionString) => () =>
    {
        if (quiesce.Holding(connectionString) is { } held)
        {
            throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
        }
    };

    /// <summary>The key for the datastore's own connection pool.</summary>
    internal const string DatastorePool = "datastore";

    /// <summary>The key for the pool the job pollers claim on.</summary>
    /// <remarks>
    /// <b>[D-110](../../docs/architecture-debt.md): a pool that prunes correctly cannot prune one
    /// somebody keeps knocking on.</b> The row's repayable form, in its own words, is *their own
    /// data source, bounded at one connection per worker kind, so the shared pool can reach the
    /// floor of zero ADR-007 §4.8 claims and the polling cost is one connection per kind by
    /// construction rather than by luck*. This is the key that separates them.
    /// </remarks>
    private const string JobPool = "jobs";
    private const string WebhookPool = "webhooks";

    /// <summary>
    /// The datastore connection, derived from the platform store's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The search path is deliberately dropped, and this was a real bug.</b>
    /// The platform store's connection sets <c>SearchPath</c> to the schema
    /// holding <c>layer</c>, <c>principal</c> and the rest. Reusing that string
    /// verbatim for the datastore inherits it — and PostGIS is installed
    /// somewhere else, usually <c>public</c>. Every spatial function then
    /// resolves to nothing: the first vector tile request came back
    /// <c>42883 function st_tileenvelope does not exist</c>, against a database
    /// that was up, connected and had PostGIS installed the whole time.
    /// </para>
    /// <para>
    /// Cleared rather than set to something: the empty value restores
    /// PostgreSQL's default of <c>"$user", public</c>, which finds a normally
    /// installed PostGIS without this code having to guess where it went.
    /// </para>
    /// </remarks>
    private static string DatastoreConnection(string platformStore) =>
        new NpgsqlConnectionStringBuilder(platformStore) { SearchPath = null }.ConnectionString;

    /// <summary>
    /// Whether a budget key names the same database as <paramref name="datastore"/>: host, port and database, not the
    /// whole string, because a hosted layer's connection may differ from the datastore's in its other keys.
    /// </summary>
    private static Func<string, bool> SameDatabaseAs(string datastore)
    {
        NpgsqlConnectionStringBuilder theirs = new(datastore);

        return source =>
        {
            try
            {
                NpgsqlConnectionStringBuilder one = new(source);
                return string.Equals(one.Host, theirs.Host, StringComparison.OrdinalIgnoreCase)
                    && one.Port == theirs.Port
                    && string.Equals(one.Database, theirs.Database, StringComparison.Ordinal);
            }
            catch (ArgumentException)
            {
                // A key that is not a connection string — an image file's — is no organisation's shared database.
                return false;
            }
        };
    }

    private static async Task BootstrapAsync(IServiceProvider services, MachineRole role, ILogger logger)
    {
        IIdentityStore identity = services.GetRequiredService<IIdentityStore>();
        ServerState state = services.GetRequiredService<ServerState>();

        if (await identity.AnyUserExistsAsync(CancellationToken.None).ConfigureAwait(false))
        {
            // Users exist, so the setup flow is over — but that is not the same
            // as the server being administrable. A store upgraded from before
            // ADR-018 has accounts and no grants, which is ADR-018 §4's failure
            // reached by a different road: an administrator who cannot
            // administer, on a server with nobody able to fix it.
            //
            // <b>Said, not repaired.</b> Issuing a fresh setup token here would
            // be a credential printed to a log whenever the last administrator's
            // grant disappears, and "the last administrator's grant disappeared"
            // is a state an attacker would like to arrange. Refusing to start
            // would take a working read-only server down for a problem that does
            // not affect reads. So it is loud, and the fix is one statement.
            if (!await identity
                .AnyPrincipalHoldingAsync(Roles.Administrator, CancellationToken.None)
                .ConfigureAwait(false))
            {
                Log.NoAdministrator(logger);
            }

            return;
        }

        state.RequireSetup();
        _ = state.LearnAsync(identity.AnyUserExistsAsync, services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);

        // ADR-396 §5.2: a machine for notebooks has no setup to answer, so a token in its log would be one nobody looks for there.
        if (role == MachineRole.Notebooks)
        {
            Log.SetupIsElsewhere(logger);
            return;
        }

        ISetupStore setup = services.GetRequiredService<ISetupStore>();
        DateTimeOffset now = services.GetRequiredService<TimeProvider>().GetUtcNow();

        if (await setup.HasUsableTokenAsync(now, CancellationToken.None).ConfigureAwait(false))
        {
            // A restart during setup must not print a second working token: two
            // live credentials for a one-time act is what condition 4 is about.
            Log.SetupStillPending(logger);
            return;
        }

        string token = await setup
            .IssueAsync(now + SetupTokenLifetime, CancellationToken.None)
            .ConfigureAwait(false);

        Log.SetupTokenIssued(
            logger,
            token,
            (int)SetupTokenLifetime.TotalMinutes,
            AuthEndpoints.MinimumPasswordLength);
    }

    private static long Microseconds(long ticks) =>
        ticks * 1_000_000 / Stopwatch.Frequency;

    /// <summary>Marks a request that came in as <c>queryTopFeatures</c>.</summary>
    private const string TopFeaturesKey = "graticula.topFeatures";

    /// <summary>Marks a request that came in as <c>queryBins</c> (ADR-309 §4).</summary>
    private const string BinsKey = "graticula.queryBins";

    /// <summary>Carries a <c>queryBins</c> request's parsed bins from the parameter step to the answer.</summary>
    private const string BinRequestKey = "graticula.queryBins.request";

    private static async Task QueryAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        ILoggerFactory loggerFactory,
        HostSettings settings,
        IProjector projector,
        DatumShiftNotices datumShifts,
        CancellationToken cancellation)
    {
        // <b>D-30: the clock starts before the catalogue read, not after.</b>
        // The first version began timing just before the body and reported a
        // 1-row query as 17 ms with 5 ms accounted for. The missing twelve were
        // everything this handler does first — which is exactly the part a
        // measurement is supposed to expose rather than leave as a remainder.
        ILogger queryLog = loggerFactory.CreateLogger("query");

        bool tracing = queryLog.IsEnabled(LogLevel.Debug);
        long handlerStarted = tracing ? Stopwatch.GetTimestamp() : 0;

        // <b>Through ServiceLookup like everything else.</b> This endpoint used
        // to resolve the layer itself, and that is exactly how it became the one
        // path where the hosted/registered URL split was not enforced — metadata
        // and applyEdits redirected; query, the most-used of the three, served
        // happily from the wrong folder. A conformance test caught it. The
        // divergence was justified at the time by its refusals differing, and
        // they do not. The justification used to end *the audit below needs the
        // reason*; the audit moved into the resolver on 2026-08-27, so what is
        // left is a handler that resolves like every other one.
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        // <b>The catalogue read is its own number, because it is its own round
        // trip.</b> Lumped into "setup" it looked like parsing overhead; it is
        // a second query to Postgres on every request, deliberately (D-17 —
        // it carries the sharing scope and the started/stopped status, and
        // those are not safe to remember). On a one-row query it is most of the
        // request, which is a fact worth being able to state.
        long lookedUp = tracing ? Stopwatch.GetTimestamp() : 0;

        if (layer is null)
        {
            return;
        }

        // <b>The ceiling, before anything is read — [D-180](../../docs/architecture-debt.md).</b>
        // Checked here rather than after the parameters are parsed, because a service that is
        // refusing gives the same answer to a well-formed query and a malformed one, and
        // spending the parse first would only change how long it takes to say so.
        if (await RefusedByCeilingAsync(context, layer, "Query").ConfigureAwait(false))
        {
            return;
        }

        // ADR-370 §5.3: a network's dirty areas are what is dirty now, not what was when somebody last looked.
        await Graticula.Host.Network.UtilityNetworkFace.ShowAsync(context, layer, cancellation).ConfigureAwait(false);
        await Graticula.Host.Network.ParcelFabricFace.ShowAsync(context, layer, cancellation).ConfigureAwait(false);

        // <b>The override record used to be written here, and only here.</b> ADR-018
        // condition 3 asks that reading under <c>admin:viewAllContent</c> leaves a record. This
        // handler wrote one — re-evaluating the layer's sharing to get the reason — and the other
        // faces that serve the same data wrote nothing, so the condition was met on the one
        // surface a test could have been written against and unmet everywhere else. Measured
        // 2026-08-27: a second administrator read a private service's FeatureServer document and
        // the audit log gained no row. It now belongs to <see cref="SharingAudit"/>, called from
        // the two resolvers every face goes through, and <see cref="ServiceLookup.LayerAsync"/>
        // has written it before this line runs. Keeping both would record every administrator's
        // query twice, and the second evaluation is gone with it.
        if (!layer.Definition.HasIntegerIdentity)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message =
                            $"Layer '{layer.Definition.Name}' has no integer object-id column, so it cannot be "
                            + "served through the ArcGIS surface. It remains servable natively.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // The described shape buys two things — outFields=* and validating a
        // field name against the database before it reaches SQL — and used to
        // cost two round trips on every request to buy them again. It is now
        // remembered for ServiceContexts.Lifetime (D-17). The catalogue read
        // above is still per request, deliberately: it carries the sharing scope
        // and the started/stopped status, and those are not safe to remember.
        (IFeatureSource source, LayerDescription described) = await contexts
            .GetAsync(layer, cancellation).ConfigureAwait(false);

        bool binning = context.Items.ContainsKey(BinsKey);

        // queryBins is a bin operation on a layer that has a source to ask: PostGIS (ADR-309 §4).
        if (binning && !described.AnswersBins)
        {
            await Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message = "queryBins is answered for PostGIS layers, hosted or registered. This layer is served by a source "
                            + "that does not answer it (its document's queryBinsCapabilities is absent).",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        bool html = !binning && RestDirectory.WantsHtml(
            context.Request.Query["f"], context.Request.Headers.Accept);

        // <b>An empty query string in a browser is a request for the form.</b>
        // Running it as an unfiltered read and rendering the answer as a table
        // would make a link somebody clicks into a full scan of the layer.
        if (html && QueryPage.WantsForm(context.Request))
        {
            await QueryPage.WriteFormAsync(context, layer, described, cancellation)
                .ConfigureAwait(false);
            return;
        }

        // Q-113: the service's own cost ceilings, carried on the layer.
        ServiceCostCeilings cost = layer.Cost;

        /*
          <b>The merged view, because this route has always accepted POST and always ignored
          what was posted.</b> [D-139](../../docs/architecture-debt.md) was written as *POST is
          refused*, which is true of `exportImage` and `identify` and is not true here: `query`
          is mapped for both methods, and read `context.Request.Query` either way.

          <b>So a posted query answered a different question in silence.</b> Measured
          2026-08-23: `POST .../query` with `where=1=1&returnCountOnly=true&f=json` in the body
          returned the full attribute set rather than the count — every parameter absent, so
          every default applied. A 405 would have been better: it says it did not work.

          `query` is also the operation that needs a body most. A `where` clause, an input
          geometry and an `outFields` list are exactly what does not fit in a URL, which is
          why the POST route was mapped in the first place.
        */
        ArgumentsForQuery parameters = new(await ArcGisParameters.ReadAsync(context, cancellation).ConfigureAwait(false));
        IQueryCollection forParser = parameters.All;

        if (binning)
        {
            if (!QueryBins.TryRead(
                    parameters.All, described.Fields, layer.Definition.IntegerIdentityColumn!,
                    out BinRequest? bins, out IQueryCollection? shared, out string? binError))
            {
                await Results.Json(
                    new { error = new { code = 400, message = binError, details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            context.Items[BinRequestKey] = bins;
            forParser = shared!;
        }

        if (!FeatureServerQueryParameters.TryParse(
                forParser,
                layer.Definition.IntegerIdentityColumn!,
                layer.Definition.Srid,
                described.Fields,
                out FeatureQuery? query,
                out QueryShape shape,
                out string? error,
                cost,
                await ServerPageSize.OfAsync(context, cancellation).ConfigureAwait(false),
                settings.MaximumRecordCount,

                // <b>The service's reference, when it has named one.</b> It travels on the
                // layer because this handler resolves a layer and never the service over it —
                // the same reason the capability ceiling does, which is D-179.
                layer.ServedSrid,
                layer.ServedWkt,

                // The field `time=` filters on — the one the layer document reports as its time.
                Graticula.Api.Wms.TimeDimension.FieldOf(described.Fields, layer.TimeField),

                // ADR-078: a moment in the past only where the database keeps one.
                described.Archived,
                context.Items.ContainsKey(TopFeaturesKey),
                described.AnswersCentroid && layer.GeometryType is GeometryKind.Polygon or GeometryKind.MultiPolygon))
        {
            // <b>A browser gets its form back with the sentence beside it</b> — UX sweep 2026-10-19. A
            // typo in a where clause replaced the page with raw JSON, and the reader's input went with it.
            if (html)
            {
                await QueryPage.WriteRefusalAsync(context, layer, described, error!, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            await Results.Json(
                new { error = new { code = 400, message = error, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // <b>A moment before a kept history's period is refused, not answered with part of the layer</b> — ADR-078
        // condition 3. The versions that ended before it may have been deleted, so features that were there then
        // would be missing from the answer. A history with no period keeps everything and is not asked.
        if (query.HistoricMoment is { } moment
            && described.HistoryKeepDays is { } keepDays
            && described.ArchivedSince is { } keptFrom
            && moment < keptFrom)
        {
            string before = $"'historicMoment' is before {keptFrom.ToUnixTimeMilliseconds()} "
                + $"({keptFrom:yyyy-MM-dd HH:mm} UTC): this layer keeps {keepDays} days of its history, and "
                + "what it was before then has been deleted. Its document's archivingInfo.startArchivingMoment "
                + "is the earliest moment it answers for.";

            if (html)
            {
                await QueryPage.WriteRefusalAsync(context, layer, described, before, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            await Results.Json(
                new { error = new { code = 400, message = before, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // <b>A table has no extent to return — ADR-213</b>, and ArcGIS's own answers returnExtentOnly on one with a
        // 400 (ServiceRequest/FeatureServer/1, 2026-10-21). Its document says supportsReturningQueryExtent false.
        if (layer.IsTable && shape == QueryShape.Extent)
        {
            const string NoExtent = "'returnExtentOnly' cannot be answered: this is a table, and a table has no "
                + "geometry to take an extent of. Ask for returnCountOnly to count its rows.";

            if (html)
            {
                await QueryPage.WriteRefusalAsync(context, layer, described, NoExtent, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            await Results.Json(
                new { error = new { code = 400, message = NoExtent, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        /*
          <b>`f=pbf` — [ADR-073](../../docs/adr/ADR-073-query-answers-in-pbf.md).</b> The same parsed
          query and the same source as the json answer, written as Esri's published FeatureCollection
          message. Its grid is checked here, before anything is read, so a bad
          `quantizationParameters` is a 400 with a sentence rather than a torn body. Statistics have
          no message of their own in the specification that this server has chosen to fill, and are
          refused rather than answered as json under a pbf request.
        */
        PbfQuantization? quantization = null;

        if (parameters.WantsPbf)
        {
            string? refused = shape is QueryShape.Statistics
                ? "outStatistics is answered as json only: f=pbf carries features, counts, ids and extents here."
                : null;

            int outputSrid = query!.OutSrid ?? layer.Definition.Srid;

            if (refused is null
                && !PbfQuantization.TryParse(
                    parameters.All["quantizationParameters"].ToString(),
                    outputSrid,
                    out quantization,
                    out refused))
            {
                refused ??= "quantizationParameters could not be used.";
            }

            // An extent in another reference — the SDK's 3D tile fetcher sends the layer's own extent with
            // outSR=102100. Its origin corner is projected into the response's reference, as ArcGIS does
            // (PbfQuantization.OriginSrid says what was measured); one this server cannot project is refused.
            if (refused is null && quantization is { OriginSrid: int originSrid })
            {
                try
                {
                    (IReadOnlyList<Geometry> moved, _) = await projector
                        .ProjectAsync([new Point(quantization.OriginX, quantization.OriginY)], originSrid, outputSrid, cancellation)
                        .ConfigureAwait(false);

                    if (moved is [Point corner] && double.IsFinite(corner.X) && double.IsFinite(corner.Y))
                    {
                        quantization = quantization.WithOrigin(corner.X, corner.Y);
                    }
                    else
                    {
                        refused = $"quantizationParameters extent is in wkid {originSrid}, and its corner has no place in "
                            + $"wkid {outputSrid}, the reference the response is written in.";
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    refused = $"quantizationParameters extent is in wkid {originSrid}, which cannot be projected into "
                        + $"wkid {outputSrid}, the reference the response is written in: {e.Message}";
                }
            }

            if (refused is not null)
            {
                await Results.Json(
                    new { error = new { code = 400, message = refused, details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        // <b>`f=geojson` — V-55.</b> A feature collection, so the four other shapes are refused rather than
        // answered in a format that has no place for them; and no M, which ArcGIS refuses with geoJSON too.
        if (parameters.WantsGeoJson)
        {
            string? refused = shape is not QueryShape.Features
                ? "f=geojson answers features. Counts, ids, extents and statistics are answered as json or pbf."
                : parameters.All["returnM"].Any(value => string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                    ? "f=geojson is not produced with returnM=true: GeoJSON has no place for a measure."
                    : null;

            if (refused is not null)
            {
                await Results.Json(
                    new { error = new { code = 400, message = refused, details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        // Parameters accepted and ignored are logged rather than left invisible.
        // Each is a claim that ignoring it cannot lose data, and a claim nobody
        // can see is one nobody checks.
        foreach (string ignored in context.Request.Query.Keys)
        {
            if (FeatureServerQueryParameters.IsIgnored(ignored, out string why))
            {
                Log.QueryParameterIgnored(queryLog, ignored, layer.Definition.Name, why);
            }
        }

        /*
          <b>Q-141: the datum caution goes to the operator, once per layer and reference.</b>
          `outSR` reprojects in SQL — `PostGisFeatureSource.OutputGeometry` wraps the column
          in `st_transform` — so this path never touches `IProjector` and has never produced
          a provenance record. That is [D-32](../../docs/architecture-debt.md)'s remaining
          exposure on the FeatureServer, and it is a gap in who gets told rather than in the
          mechanism.

          <b>Here rather than in the provider.</b> The provider builds SQL and does not know
          the layer's identity or the server's logger, and the four alternate shapes below
          reproject too — `returnExtentOnly` with an `outSR` is the same transformation with
          the same silence. One call above the branch covers all five.

          <b>Awaited rather than fired and forgotten.</b> The first sighting per pair costs
          one round trip to `spatial_ref_sys` and every one after it costs a dictionary
          lookup, which is cheaper than the catalogue read this handler already pays. A
          background task would need its own cancellation and its own failure route to buy
          back a cost that is not there.
        */
        /*
          <b>Asked before anything is written, because afterwards there is nowhere to put the
          answer — [D-252](../../docs/architecture-debt.md).</b> `outSR=999999` reaches
          `st_transform` inside the streaming read, PostGIS raises `XX000: Invalid reserved
          SRID`, and `ErrorResponse.Explain` classifies that as a 400 — correctly, and far too
          late. The status line and headers have already gone, so the middleware cannot change
          them: the caller gets **200 with an empty body and a torn connection**, measured on
          the fixture at `HTTP 200, size 0`.

          <b>The classification is right and the moment was wrong.</b> This is not a second
          copy of that rule — a bad SRID that arrives some other way still meets it. This is
          the one parameter the server can check before it commits to an answer, and checking
          it is what keeps the good sentence reachable.

          <b>`KnowsAsync` is the same question the Publish screen asks</b> and is cached per
          code, so the first sighting costs one round trip to `spatial_ref_sys` and every one
          after it costs a dictionary lookup — less than the catalogue read this handler has
          already paid.
        */
        // <b>Both references the caller can name, because both reach `st_transform`.</b>
        // `outSR` decides what comes back and `inSR`/`bboxSR` decides what the filter geometry
        // is read in; measured on the fixture, an unknown code in either tore the response the
        // same way — `HTTP 200, size 0`. Guarding one and not the other would have left half
        // the defect behind, which is what *what else carries this* is for.
        int? unusable = query!.OutSrid is { } asked
            && !await projector.KnowsAsync(asked, cancellation).ConfigureAwait(false)
                ? asked
                : query.FilterSrid is { } filtered
                    && !await projector.KnowsAsync(filtered, cancellation).ConfigureAwait(false)
                        ? filtered
                        : null;

        if (unusable is not null)
        {
            const string unknownReference = "A coordinate reference system in this request is not one "
                + "this server can use. The server is healthy; check the outSR, "
                + "inSR or bboxSR you sent.";

            if (html)
            {
                await QueryPage.WriteRefusalAsync(context, layer, described, unknownReference, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            await Results.Json(
                new { error = new { code = 400, message = unknownReference, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context)
                .ConfigureAwait(false);

            return;
        }

        if (query!.OutSrid is { } servedAs)
        {
            await datumShifts
                .NoteAsync(
                    layer.Id,
                    layer.Definition.Name,
                    layer.Definition.Srid,
                    servedAs,
                    projector,
                    queryLog,
                    cancellation)
                .ConfigureAwait(false);
        }

        // <b>Four shapes that are not a feature collection.</b> Each replaces
        // the response entirely, which is why the parser refuses a request that
        // asks for two of them: there would be no honest way to answer both.
        if (shape is not QueryShape.Features)
        {
            // <b>Under the layer's lifetime too, since 2026-10-29 (D-266)</b> — a count, the ids, an extent and
            // statistics are what an ArcGIS client asks before it draws, and they were re-asked on every view. Every
            // refusal above has had its turn; past this line the shapes write nothing but their answer, and an
            // exception reaches `UseExceptionHandler`, which clears these headers before writing the error.
            if (!html
                && QueryResponseCaching.IsSafeMethod(context)
                && await QueryResponseCaching
                    .ApplyAsync(context, layer, source, settings.TileCacheLifetime, cancellation, described.Writable)
                    .ConfigureAwait(false))
            {
                return;
            }

            await AlternateShapeAsync(
                context, layer, described, source, query!, shape, html, cancellation, parameters.WantsPbf)
                .ConfigureAwait(false);
            return;
        }

        if (html)
        {
            // <b>The same source and the same parsed query as the JSON path.</b>
            // A second way of running the query is a second set of answers, and
            // the whole point of the page is that it shows what a client will
            // get.
            await QueryPage
                .WriteResultsAsync(context, layer, described, source, query!, cancellation)
                .ConfigureAwait(false);
            return;
        }

        // <b>The layer's own cache lifetime, on a GET, once every other refusal has already had
        // its turn — ADR-069.</b> Everything above this line that could still say no — the
        // ceiling, the identity check, an unusable reference, a POST that carries a body this
        // route has always ignored — has already returned, so a header written from here on
        // describes a response this handler is actually about to send. GET only: `query`
        // answers POST with the same code (D-139) and RFC 9111 §3 never treats POST as
        // cacheable regardless of what a response claims.
        //
        // <b>Ahead of the writer, not after it.</b> A cheap validator — today, only a
        // GeoParquet layer's file stat — lets a matching `If-None-Match` end the request in a
        // 304 before `source.ReadAsync` runs at all, which is the one case where this saves the
        // query and not merely the bytes on the wire.
        if (QueryResponseCaching.IsSafeMethod(context)
            && await QueryResponseCaching
                .ApplyAsync(context, layer, source, settings.TileCacheLifetime, cancellation, described.Writable)
                .ConfigureAwait(false))
        {
            return;
        }

        // <b>The body's size ceiling (Q-113).</b> Passed in rather than read here,
        // because the writer is the only place that knows how many bytes it has
        // committed — and a ceiling enforced anywhere else would have to buffer the
        // response to measure it, which is the allocation A-037 measured as the
        // binding constraint.
        if (quantization is not null)
        {
            // Buffered by the writer and bounded by the same ceiling, so a failure before the last
            // row still has nothing on the wire and meets the exception handler whole.
            FeatureCollectionPbfWriter encoded = new(
                layer.Definition, cost.ResponseBytes(settings.MaximumResponseBytes), described.Fields);

            using MemoryStream buffer = new();
            // ADR-077 §9: what the column declares and the caller asked for, said once in the header.
            await encoded.WriteAsync(
                    buffer,
                    source,
                    query!,
                    layer.GeometryType,
                    quantization,
                    cancellation,
                    described.StoredOrdinates & query!.KeepOrdinates)
                .ConfigureAwait(false);

            context.Response.ContentType = FeatureCollectionPbfWriter.ContentType;
            context.Response.ContentLength = buffer.Length;
            buffer.Position = 0;
            await buffer.CopyToAsync(context.Response.Body, cancellation).ConfigureAwait(false);
            return;
        }

        FeatureServerQueryWriter writer = new(
            layer.Definition, cost.ResponseBytes(settings.MaximumResponseBytes), described.Fields, parameters.WantsGeoJson);

        context.Response.ContentType = writer.ContentType;

        // <b>D-30. Nothing is timed unless the logger that would read it is
        // on</b> — no trace object, no timestamps, and no branch inside the row
        // loop that does any work. That is the only way an instrument earns the
        // right to stay in a hot path. See QueryTrace.
        using QueryTrace.Scope trace = tracing ? QueryTrace.Begin() : default;

        long bodyStarted = tracing ? Stopwatch.GetTimestamp() : 0;

        // <b>The stream, not the pipe — [ADR-062](../../docs/adr/ADR-062-the-query-face-streams.md).</b>
        // This line read `context.Response.BodyWriter` until 2026-09-09, and it was
        // the only place in `/src` that did. `Utf8JsonWriter`'s `IBufferWriter<byte>`
        // overload flushes by `Advance`-ing the pipe and nothing flushed the pipe, so
        // every byte of a 21 MB answer sat in memory until the handler returned:
        // **0 bytes on the wire at t=0.20 s**, `ttfb` within 3% of `total`, against
        // 0.022 s for WFS over the same data. The `Stream` overload is what
        // `OgcFeatureWriter` and every other streaming face here uses, and
        // `FeatureServerQueryWriter` flushes on the same 32 KB threshold they do.
        //
        // <b>A-037's argument is why the writer is shaped as it is, and it was never
        // the thing that was broken</b> — allocation is the binding constraint, and
        // buffering a result *to count it* would double the peak. The writer did
        // write a feature at a time and materialise nothing; the sink defeated it.
        //
        // <b>What it costs is [Q-91](../../docs/open-questions.md), and this face now
        // pays what the others already paid.</b> A failure after the first byte
        // cannot be answered in the ArcGIS envelope, so it aborts — which is what
        // OGC API Features and WFS do, and what `ResponseOutcome.Truncated` exists to
        // record. Before this, the drain happened after the handler returned and
        // outside every `try`, so a client that received 5,374,799 of 21,184,212
        // bytes was logged as a clean 200.
        await using Utf8JsonWriter json = new(context.Response.Body);

        try
        {
            await writer.WriteAsync(json, source, query!, layer.GeometryType, cancellation)
                .ConfigureAwait(false);

            if (tracing && trace.Trace is { } recorded)
            {
                long finished = Stopwatch.GetTimestamp();

                long total = Microseconds(finished - handlerStarted);
                long lookup = Microseconds(lookedUp - handlerStarted);
                long prepare = Microseconds(bodyStarted - lookedUp);
                long body = Microseconds(finished - bodyStarted);

                // <b>Serialise is a remainder, and it is labelled as one.</b>
                // JSON writing and the flush to the socket are interleaved with
                // the row loop, so timing them directly would mean a stopwatch
                // pair per feature — which at a thousand features is the
                // instrument outweighing the thing. Subtracting what is measured
                // from the body is honest as long as nobody reads it as pure
                // encoding, hence the wording of the message.
                long serialise = Math.Max(
                    0, body - recorded.SqlMicroseconds - recorded.DecodeMicroseconds);

                Log.QueryTimings(
                    queryLog,
                    layer.Definition.Name,
                    total,
                    lookup,
                    prepare,
                    recorded.SqlMicroseconds,
                    recorded.DecodeMicroseconds,
                    serialise,
                    recorded.Rows,
                    recorded.Vertices,
                    json.BytesCommitted + json.BytesPending);
            }
        }
        /*
          <b>Answered here rather than by the exception handler — [D-254](../../docs/architecture-debt.md).</b>
          A refusal decided before the first byte — a full connection budget, a quiesced source,
          a reference the projection database rejects — is a clean status with a sentence, and
          `ErrorResponse.Explain` already writes it. It was arriving as **200 with an empty body
          and a torn connection** instead.

          <b>The writer's disposal is what did it, and only a probe found that.</b> Measured with
          the budget cut to one permit: at this point `HasStarted` is **false** and the writer
          holds **zero** bytes committed and pending — so a clean answer is still possible here.
          By the time `UseExceptionHandler` runs it is not, because `await using` has disposed
          the writer on the way out and `Utf8JsonWriter.DisposeAsync` flushes: **a flush of
          nothing still starts the response**, and a started response is one the handler can only
          rethrow past. Kestrel then logs *unhandled* and aborts.

          <b>So the answer is written while the writer is still alive.</b> The empty flush that
          follows appends nothing to a response that already carries its refusal. This is not a
          second copy of `Explain` — it is the same call the exception handler makes, made at the
          only moment it can still succeed.

          <b>Ordered before the truncation arm deliberately.</b> That one is for a failure after
          bytes are on the wire, which cannot be answered and is aborted; this one is for a
          failure before any, which can. The two filters are exclusive and the order says which
          case is which.
        */
        catch (Exception e)
            when (json.BytesCommitted is 0 && json.BytesPending is 0
                && !context.Response.HasStarted)
        {
            await ErrorResponse
                .WriteAsync(context, e, loggerFactory.CreateLogger("query"))
                .ConfigureAwait(false);

            return;
        }
        catch (Exception e) when (json.BytesCommitted > 0 || json.BytesPending > 0)
        {
            // Asked of the writer, not of HttpResponse.HasStarted. The response
            // has not "started" until the pipe flushes to the socket, so
            // HasStarted is still false while a complete JSON header sits in the
            // buffer — and the error handler then writes a second document into
            // the middle of the first. The writer is the only thing that knows.
            //
            // Nothing can rescue this response: the bytes are past the point of
            // recall and the document is truncated. Aborting turns it into an
            // incomplete transfer, which a client detects, instead of malformed
            // JSON, which it does not.
            ErrorResponse.LogTruncated(context, loggerFactory.CreateLogger("query"), e);
            context.Abort();
        }
    }
}

/// <summary>A query's merged parameters, and whether they ask for pbf.</summary>
/// <param name="All">The query string and form body together.</param>
internal sealed record ArgumentsForQuery(ArcGisParameters All)
{
    /// <summary>Whether <c>f</c> is <c>pbf</c> — ADR-073.</summary>
    public bool WantsPbf => All["f"].Any(
        value => string.Equals(value?.Trim(), "pbf", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <c>f</c> is <c>geojson</c> — V-55.</summary>
    public bool WantsGeoJson => All["f"].Any(
        value => string.Equals(value?.Trim(), "geojson", StringComparison.OrdinalIgnoreCase));
}
