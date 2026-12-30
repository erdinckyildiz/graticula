using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The hosting server's admin documents ArcGIS Pro reads before it shares a map image layer that references registered
/// data — ADR-299.
/// </summary>
/// <remarks>
/// <para>
/// <b>Each answer is the shape a federated ArcGIS Server 12.0 gave to the same request</b> (an organization's QA Enterprise, the owner's
/// test Enterprise, 2026-11-10), trimmed to what is true here. The list of requests is not guessed either: it is what Pro
/// 3.7 asked dev.graticula.com, in order, once the SOAP door answered — the root, the directories, the service
/// properties, the MapServer type and its extensions, the machines, the licences, the data config, four data-item
/// searches and <c>canCreateService</c>.
/// </para>
/// <para>
/// <b>The registered databases are the point.</b> Pro asks <c>data/findItems?parentPath=/enterpriseDatabases&amp;types=egdb</c>
/// and compares each item's <c>connectionString</c> with the connection its layers were added through; a layer whose
/// database is on the list is shared by reference, and one that is not gets analyzer 00231. So every registered
/// PostgreSQL source is listed here in the connection-string form Pro writes — <c>SERVER</c>, <c>INSTANCE</c>,
/// <c>DB_CONNECTION_PROPERTIES</c>, <c>DATABASE</c>, <c>USER</c> — <b>and never with its password</b>; Esri's carries an
/// encrypted one, which this server has no reason to hand to a client.
/// </para>
/// </remarks>
internal static partial class PortalEndpoints
{
    /// <summary>Answers the admin documents of the reference-publishing exchange, or null for any other path.</summary>
    private static async Task<IResult?> ProReferenceAdminAsync(HttpContext context, string what, CancellationToken cancellation)
    {
        string trimmed = what.Trim('/');

        switch (trimmed)
        {
            case "services/properties":
                return Results.Ok(new { preferSharedInstances = true });

            case "services/types/providers/ArcObjects11/MapServer":
            case "services/types/providers/ArcObjects11/MapServer/extensions":
                return Results.Ok(MapServerType);

            case var machine when machine.StartsWith("machines/", StringComparison.Ordinal):
                return Results.Ok(new
                {
                    machineName = context.Request.Host.Host.ToUpperInvariant(),
                    platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    ports = new Dictionary<string, int> { [context.Request.IsHttps ? "HTTPS" : "HTTP"] = context.Request.Host.Port ?? (context.Request.IsHttps ? 443 : 80) },
                    adminURL = $"{context.Request.Scheme}://{context.Request.Host}/arcgis/admin",
                    configuredState = "STARTED",
                    synchronize = false,
                    underMaintenance = false,
                });

            case "machines":
                return Results.Ok(new
                {
                    machines = new[]
                    {
                        new
                        {
                            machineName = context.Request.Host.Host.ToUpperInvariant(),
                            adminURL = $"{context.Request.Scheme}://{context.Request.Host}/arcgis/admin",
                            synchronize = false,
                            underMaintenance = false,
                        },
                    },
                    DatastoreMachines = Array.Empty<object>(),
                    Protocol = context.Request.IsHttps ? "HTTPS" : "HTTP",
                });

            case "system/licenses":
                // What the server can do, in the vocabulary Pro reads for analyzer 00147 ("the GIS Server role is not
                // licensed"): a federated 12.0 server lists its roles under `features`, each `isValid`. No expiry and no
                // key: nothing here is licensed by anyone, and nothing pretends to carry a licence file.
                return Results.Ok(new
                {
                    edition = new { name = "svrstandard", version = ServerVersion, canExpire = false, featureName = "esriServerLicenseStandard" },
                    level = new { name = "svrenterprise", version = ServerVersion, canExpire = false },
                    extensions = Array.Empty<object>(),
                    features = new object[]
                    {
                        new { name = "esriServerLicenseStandard", displayName = "GIS Server Standard", version = ServerVersion, canExpire = false, isValid = true },
                        new { name = "esriServerEnterprise", displayName = "Server Enterprise", version = ServerVersion, canExpire = false, isValid = true },
                    },
                });

            case "services/types/extensions":
                return Results.Ok(new { });

            case "data/config":
                return Results.Ok(new { });

            case "data/items":
                return Results.Ok(new { rootItems = DataRootItems });

            case "data/items/enterpriseDatabases":
                return Results.Ok(new
                {
                    path = "/enterpriseDatabases",
                    type = "datadir",
                    childItems = await RegisteredDatabaseItemsAsync(context, cancellation).ConfigureAwait(false),
                });

            case "data/findItems":
                string parent = context.Request.Query["parentPath"].ToString();
                return Results.Ok(new
                {
                    items = string.Equals(parent, "/enterpriseDatabases", StringComparison.OrdinalIgnoreCase)
                        ? await RegisteredDatabaseItemsAsync(context, cancellation).ConfigureAwait(false)
                        : [],
                });

            // ADR-394: which registered source a described connection is.
            case "data/find":
            {
                if (!context.Features.Get<RequestPrincipal>()!.Authorization.Allows(Graticula.Platform.Identity.Privilege.ContentRegisterDataStore))
                {
                    return AdminError(403, "Looking for a data store takes the privilege that registers one (content:registerDataStore).");
                }

                Func<string, string?> asked = await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false);
                (IReadOnlyList<(Guid, bool)>? matches, string? why) = await ServiceSources
                    .FindAsync(context.RequestServices.GetRequiredService<IAdminCatalog>(), asked("inputDatastore"), cancellation).ConfigureAwait(false);
                return matches is null ? AdminError(400, why!) : Results.Ok(ServiceSources.Answer(matches));
            }

            // ADR-394: the file of every service's sources. It is written when it is downloaded, so `generate` has nothing to do.
            case "services/serviceDatastoreRelationships" or "services/serviceDatastoreRelationships/generate"
                or "services/serviceDatastoreRelationships/download":
            {
                if (!context.Features.Get<RequestPrincipal>()!.Authorization.Allows(Graticula.Platform.Identity.Privilege.AdminManageServer))
                {
                    return AdminError(403, "Every service's data stores are said to the server administrator (admin:manageServer).");
                }

                if (trimmed.EndsWith("/download", StringComparison.Ordinal))
                {
                    return Results.File(System.Text.Encoding.UTF8.GetBytes(await ServiceSources.FileAsync(context, cancellation).ConfigureAwait(false)),
                        "text/csv; charset=utf-8", "serviceDatastoreRelationships.csv");
                }

                if (trimmed.EndsWith("/generate", StringComparison.Ordinal))
                {
                    return HttpMethods.IsPost(context.Request.Method)
                        ? Results.Ok(new { status = "success" })
                        : AdminError(405, "'generate' is a POST.");
                }

                return Results.Ok(new
                {
                    fileName = "serviceDatastoreRelationships.csv",
                    format = "CSV",
                    generatedOn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
            }

            // ADR-395: the raster functions registered with the server, at the addresses ArcGIS Server gives them.
            case "services/types/customrasterfunctions" or "services/types/customrasterfunctions/register"
                or "services/types/customrasterfunctions/find":
                return await CustomRasterFunctionsAsync(context, trimmed, cancellation).ConfigureAwait(false);

            case "data/validateDataItem":
                return Results.Ok(new { status = "success" });

            // ADR-299 condition 1: the service definition Pro publishes by reference, kept for the job that publishes it
            // (PortalEndpoints.ProReferencePublish.cs). Reached only by those who may publish (HostingAdminAsync).
            case "uploads/upload" when context.Request.HasFormContentType:
                return await UploadAsync(context, cancellation).ConfigureAwait(false);

            // ArcGIS Server's documented `services/exists` (folderName, serviceName, type → `{"exists": …}`). Pro's Share ›
            // Web Layer pane asks it before uploading, and arcpy does not, so it went unseen until the pane was driven by
            // hand on 2026-11-15: the folder reading answered "Folder 'exists' does not exist" and Pro said "Cannot
            // connect to the server". A folder alone asks whether the folder exists; a name asks for the service.
            case "services/exists":
            {
                IFormCollection? form = context.Request.HasFormContentType
                    ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
                    : null;
                string Read(string key) => (form?[key].ToString() is { Length: > 0 } posted ? posted : context.Request.Query[key].ToString()).Trim();
                string folder = Read("folderName");
                string service = Read("serviceName");
                IAdminCatalog catalog = context.RequestServices.GetRequiredService<IAdminCatalog>();

                if (service.Length > 0)
                {
                    bool found = await catalog.FindServiceAtAsync(folder.Length > 0 ? folder : null, service, cancellation)
                        .ConfigureAwait(false) is not null;
                    return Results.Ok(new { exists = found });
                }

                if (folder.Length == 0)
                {
                    return Results.Ok(new { exists = true });
                }

                IReadOnlyList<AdminFolder> folders = await catalog.ListFoldersAsync(cancellation).ConfigureAwait(false);
                return Results.Ok(new { exists = folders.Any(f => string.Equals(f.Name, folder, StringComparison.OrdinalIgnoreCase)) });
            }

            case "services/canCreateService":
                // A map image layer is published here as a FeatureServer and a MapServer over the same layers (ADR-299 §5d).
                return Results.Ok(new { status = "success" });

            default:
                return null;
        }
    }

    /// <summary>
    /// The custom raster functions as ArcGIS Server's administrator directory lists, registers and finds them — ADR-395 §5.5.
    /// </summary>
    private static async Task<IResult> CustomRasterFunctionsAsync(HttpContext context, string what, CancellationToken cancellation)
    {
        if (!context.Features.Get<RequestPrincipal>()!.Authorization.Allows(Graticula.Platform.Identity.Privilege.ContentPublishTools))
        {
            return AdminError(403, "The raster functions registered here are for who may publish tools (content:publishTools).");
        }

        IRasterFunctionStore store = context.RequestServices.GetRequiredService<IRasterFunctionStore>();

        if (what.EndsWith("/register", StringComparison.Ordinal))
        {
            if (!HttpMethods.IsPost(context.Request.Method))
            {
                return AdminError(405, "'register' is a POST.");
            }

            RasterFunctions.RasterFunctionEndpoints.Outcome outcome =
                await RasterFunctions.RasterFunctionEndpoints.KeepAsync(context, null, cancellation).ConfigureAwait(false);
            return outcome.Made is null ? AdminError(outcome.Code, outcome.Why!) : Results.Ok(new { status = "success" });
        }

        if (what.EndsWith("/find", StringComparison.Ordinal))
        {
            string name = ((await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false))("rftName") ?? string.Empty).Trim();

            // By its name, or by its id: ArcGIS's own refusal speaks of an id.
            return store.List().FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || f.Id.ToString("N").Equals(name.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)) is { } found
                ? Results.Ok(new
                {
                    zipFilename = found.PackageName,
                    portalItemId = found.Id.ToString("N"),
                    rftName = found.Name,
                    rftFileName = found.TemplateName,
                    id = found.Id.ToString("N"),
                    revision = found.Revision,
                })
                : AdminError(500, $"Failed to find registered custom raster function with id '{name}'.");
        }

        return Results.Ok(new
        {
            customRasterFunctions = store.List().Select(f => new
            {
                id = f.Id.ToString("N"),
                rftName = f.Name,
                created = f.CreatedAt.ToUnixTimeMilliseconds(),
                updated = f.UpdatedAt.ToUnixTimeMilliseconds(),
                revision = f.Revision,
                rftFileName = f.TemplateName,
                uploadItemId = f.Id.ToString("N"),
            }),
        });
    }

    /// <summary>Each registered PostgreSQL database as an ArcGIS Server data item.</summary>
    private static async Task<List<object>> RegisteredDatabaseItemsAsync(HttpContext context, CancellationToken cancellation)
    {
        IAdminCatalog catalog = context.RequestServices.GetRequiredService<IAdminCatalog>();
        IReadOnlyDictionary<Guid, string> publishers = catalog is Graticula.Platform.Postgres.PostgresAdminCatalog postgres
            ? await postgres.PublisherAddressesAsync(cancellation).ConfigureAwait(false)
            : new Dictionary<Guid, string>();
        List<object> items = [];

        foreach (RegisteredDataSource source in await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (!string.Equals(source.Kind, DataSourceKinds.PostGis, StringComparison.Ordinal))
            {
                continue;
            }

            string? stored;

            try
            {
                stored = await catalog.ConnectionStringOfAsync(source.Id, cancellation).ConfigureAwait(false);
            }
            catch (CryptographicException)
            {
                continue; // Sealed with another key: it cannot be matched, so it is not offered.
            }

            if (stored is not { Length: > 0 } || ArcGisConnection.FromNpgsql(stored) is not { } found)
            {
                continue;
            }

            ArcGisConnection connection = found;

            // ADR-299 §5c: Pro compares with the connection it holds, so a database its publishers reach at another
            // address is listed at that address — ArcGIS's publisher connection. The server keeps its own.
            if (publishers.TryGetValue(source.Id, out string? publisher))
            {
                connection = connection.At(publisher);
            }

            items.Add(new
            {
                path = $"/enterpriseDatabases/{source.Name}",
                type = "egdb",
                id = source.Id.ToString(),
                childItems = Array.Empty<object>(),
                totalRefCount = source.LayerCount,
                info = new
                {
                    dataStoreConnectionType = "shared",
                    isManaged = false,
                    connectionString = connection.ToArcGis(),
                },
            });
        }

        return items;
    }

    private static string ServerVersion => Graticula.Api.ArcGis.FeatureServerMetadataWriter.FullVersion;

    private static readonly string[] DataRootItems = ["/enterpriseDatabases", "/fileShares", "/cloudStores", "/nosqlDatabases"];

    /// <summary>The MapServer service type with the one extension this server has: feature access.</summary>
    private static readonly object MapServerType = new
    {
        Name = "MapServer",
        DisplayName = "Map Service",
        Description = "Map service",
        MaxUploadFileSize = -1,
        AllowedUploadFileTypes = string.Empty,
        Properties = new { },
        Info = new { DefaultWebCapabilities = "Map,Query,Data", AllWebCapabilities = "Map,Query,Data", SupportsSharedInstances = "true" },
        Resources = new { },
        ExtensionTypes = new object[]
        {
            new
            {
                Name = "FeatureServer",
                DisplayName = "Feature Access",
                ParentServiceType = "MapServer",
                Description = "Feature access",
                MaxUploadFileSize = 2000,
                AllowedUploadFileTypes = string.Empty,
                Properties = new { },
                Info = new
                {
                    DefaultWebCapabilities = "Query",
                    AllWebCapabilities = "Query,Create,Update,Delete,Uploads,Extract,Append",
                    SupportsSharedInstances = "true",
                    SupportsMSD = "true",
                },
                Resources = new { },
            },
        },
    };
}

/// <summary>
/// A database connection in the form ArcGIS writes it — <c>SERVER=…;INSTANCE=sde:postgresql:host,port;DBCLIENT=…;
/// DB_CONNECTION_PROPERTIES=host,port;DATABASE=…;USER=…</c> — read from Pro's side and written from this server's (ADR-299).
/// </summary>
/// <param name="Client">The database client, lower case: <c>postgresql</c>.</param>
/// <param name="Host">The host as written.</param>
/// <param name="Port">The port, or null for the client's default.</param>
/// <param name="Database">The database.</param>
/// <param name="User">The user, or null.</param>
internal sealed record ArcGisConnection(string Client, string Host, int? Port, string Database, string? User)
{
    /// <summary>The key two connections share when they reach one database: what <see cref="SourceQuiesce.DatabaseKey"/> says.</summary>
    public string DatabaseKey => SourceQuiesce.DatabaseKey(
        $"Host={Host};Port={(Port ?? 5432).ToString(CultureInfo.InvariantCulture)};Database={Database}");

    /// <summary>Reads Pro's form; null when it names no PostgreSQL database.</summary>
    public static ArcGisConnection? Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        Dictionary<string, string> parts = new(StringComparer.OrdinalIgnoreCase);

        foreach (string part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.IndexOf('=', StringComparison.Ordinal);
            if (at > 0)
            {
                parts[part[..at].Trim()] = part[(at + 1)..].Trim().Trim('"');
            }
        }

        string client = parts.GetValueOrDefault("DBCLIENT", string.Empty).ToLowerInvariant();
        string instance = parts.GetValueOrDefault("INSTANCE", string.Empty);

        if (client.Length == 0 && instance.StartsWith("sde:postgresql:", StringComparison.OrdinalIgnoreCase))
        {
            client = "postgresql";
        }

        if (client != "postgresql" || !parts.TryGetValue("DATABASE", out string? database) || database.Length == 0)
        {
            return null;
        }

        // DB_CONNECTION_PROPERTIES is what the client actually dialled; SERVER and the INSTANCE tail are the same thing
        // written twice more. "host" or "host,port".
        string address = parts.GetValueOrDefault("DB_CONNECTION_PROPERTIES")
            ?? (instance.StartsWith("sde:postgresql:", StringComparison.OrdinalIgnoreCase) ? instance["sde:postgresql:".Length..] : null)
            ?? parts.GetValueOrDefault("SERVER", string.Empty);

        string[] hostPort = address.Split(',', 2, StringSplitOptions.TrimEntries);
        int? port = hostPort.Length == 2 && int.TryParse(hostPort[1], NumberStyles.None, CultureInfo.InvariantCulture, out int p) ? p : null;

        return hostPort[0].Length == 0
            ? null
            : new ArcGisConnection(client, hostPort[0], port, database, parts.GetValueOrDefault("USER"));
    }

    /// <summary>Reads a registered source's Npgsql connection string; null when it is not one.</summary>
    public static ArcGisConnection? FromNpgsql(string stored)
    {
        if (SqlLocators.Is(stored))
        {
            return null;
        }

        string host = string.Empty;
        int? port = null;
        string database = string.Empty;
        string? user = null;

        foreach (string part in stored.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0)
            {
                continue;
            }

            string name = part[..at].Trim().ToLowerInvariant();
            string value = part[(at + 1)..].Trim();

            switch (name)
            {
                case "host" or "server":
                    host = value;
                    break;
                case "port" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p):
                    port = p;
                    break;
                case "database" or "initial catalog":
                    database = value;
                    break;
                case "username" or "user id" or "userid" or "user name" or "uid":
                    user = value;
                    break;
            }
        }

        return host.Length == 0 || database.Length == 0 ? null : new ArcGisConnection("postgresql", host, port, database, user);
    }

    /// <summary>The same database and user at another address — <c>host</c> or <c>host,port</c>.</summary>
    public ArcGisConnection At(string address)
    {
        string[] hostPort = address.Split(',', 2, StringSplitOptions.TrimEntries);
        int? port = hostPort.Length == 2 && int.TryParse(hostPort[1], NumberStyles.None, CultureInfo.InvariantCulture, out int p) ? p : null;
        return this with { Host = hostPort[0], Port = port };
    }

    /// <summary>
    /// Whether a connection Pro published with reaches this registered one: the same database <i>and the same database
    /// user</i>. Owner decision 2026-11-12 (ADR-299): a layer Pro reads as one user is not served as another, so a
    /// different user is no match even when host, port and database agree. A side with no user matches nothing.
    /// </summary>
    /// <remarks>
    /// The user is compared without case: PostgreSQL folds an unquoted role name to lower case, and Pro writes the name
    /// as it was typed into the connection dialog.
    /// </remarks>
    public bool Matches(ArcGisConnection registered) =>
        string.Equals(DatabaseKey, registered.DatabaseKey, StringComparison.Ordinal)
        && User is { Length: > 0 } mine
        && registered.User is { Length: > 0 } theirs
        && string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase);

    /// <summary>Written in ArcGIS's form, without a password.</summary>
    public string ToArcGis()
    {
        string address = Port is { } p && p != 5432 ? $"{Host},{p.ToString(CultureInfo.InvariantCulture)}" : Host;
        return $"SERVER={address};INSTANCE=sde:{Client}:{address};DBCLIENT={Client};DB_CONNECTION_PROPERTIES={address};"
            + $"DATABASE={Database};" + (User is { Length: > 0 } u ? $"USER={u};" : string.Empty) + "AUTHENTICATION_MODE=DBMS";
    }
}
