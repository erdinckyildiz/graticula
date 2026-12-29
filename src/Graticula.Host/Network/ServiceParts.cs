using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host.Network;

/// <summary>What the values of a field mean.</summary>
/// <param name="Name">The list's name.</param>
/// <param name="Codes">Them.</param>
internal sealed record PartDomain(string Name, (int Code, string Name)[] Codes);

/// <summary>A field of a layer the server makes.</summary>
/// <param name="Name">Its name as ArcGIS spells it.</param>
/// <param name="Type">What it holds: String, Integer, Double, Date or GUID.</param>
/// <param name="Alias">What it is shown as.</param>
/// <param name="Length">How long a text may be.</param>
/// <param name="Domain">What its values mean.</param>
internal sealed record PartColumn(string Name, string Type, string Alias, int Length = 0, PartDomain? Domain = null)
{
    /// <summary>Its name as the table has it.</summary>
    public string Stored => Name.ToLowerInvariant();
}

/// <summary>One layer of what is set up in a service: which it is already, or what to make.</summary>
/// <param name="Key">What it is to the set-up.</param>
/// <param name="LayerId">The layer that is it already.</param>
/// <param name="Name">The name of a new one.</param>
/// <param name="Title">What a new one is shown as.</param>
/// <param name="Geometry">What its shapes are, in ArcGIS's word; null for a table.</param>
/// <param name="Fields">Its fields.</param>
/// <param name="Ordinates">What a shape holds beside its place.</param>
internal sealed record ServicePart(
    string Key, int? LayerId, string Name, string Title, string? Geometry, PartColumn[] Fields, GeometryOrdinates Ordinates = GeometryOrdinates.None);

/// <summary>
/// Makes the layers that a parcel fabric (ADR-371) and a linear referencing system (ADR-378) are kept in, in a hosted service of their owner.
/// </summary>
internal static class ServiceParts
{
    /// <summary>Refuses a request, as the owner's endpoints do.</summary>
    /// <param name="context">The request.</param>
    /// <param name="status">The status.</param>
    /// <param name="message">Why.</param>
    /// <returns>When it is written.</returns>
    public static Task RefuseAsync(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status).ExecuteAsync(context);

    /// <summary>A service of the server.</summary>
    /// <typeparam name="T">Which.</typeparam>
    /// <param name="context">The request.</param>
    /// <returns>It.</returns>
    public static T Service<T>(HttpContext context) where T : notnull => context.RequestServices.GetRequiredService<T>();

    /// <summary>The service a request names, when its caller manages it; else the refusal is written.</summary>
    /// <param name="context">The request.</param>
    /// <param name="name">The service.</param>
    /// <param name="folder">Its folder.</param>
    /// <param name="does">What is to be done to it.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, or null.</returns>
    public static async Task<PublishedService?> OwnedAsync(
        HttpContext context, string name, string? folder, string does, PostgresLayerCatalog layers, CancellationToken cancellation)
    {
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        return await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            && await AdminEndpoints.ManagesServiceAsync(context, layers, at, name, does, cancellation).ConfigureAwait(false)
                ? await layers.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) : null;
    }

    /// <summary>The unit of a coordinate system.</summary>
    /// <param name="context">The request.</param>
    /// <param name="srid">The coordinate system.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static Task<SpatialUnit> UnitOfAsync(HttpContext context, int srid, CancellationToken cancellation) =>
        SpatialUnits.OfAsync(context.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool), srid, cancellation);

    /// <summary>What a field holds, as far as one can stand for another.</summary>
    /// <param name="type">Its type.</param>
    /// <returns>A word.</returns>
    public static string KindOf(FieldType type) => type switch
    {
        FieldType.Guid => "guid",
        FieldType.Text => "text",
        FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Single or FieldType.Double => "number",
        FieldType.Date => "date",
        _ => type.ToString(),
    };

    /// <summary>What a field to be made holds, in the same words.</summary>
    /// <param name="type">Its type, as a part has it.</param>
    /// <returns>A word.</returns>
    public static string KindOf(string type) => type switch { "GUID" => "guid", "String" => "text", "Date" => "date", _ => "number" };

    /// <summary>A name as the name of a table can have it.</summary>
    /// <param name="name">The name.</param>
    /// <returns>It, without what a table's name cannot have.</returns>
    public static string PlainName(string name)
    {
        StringBuilder made = new();

        foreach (char c in name.Replace('ı', 'i').Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                made.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && made.Length > 0 && made[^1] != '_')
            {
                made.Append('_');
            }
        }

        return made.ToString().Trim('_');
    }

    /// <summary>Runs what answers the request itself, and says why it was refused, if it was.</summary>
    /// <param name="context">The request.</param>
    /// <param name="otherwise">What is said when it gave no reason.</param>
    /// <param name="handler">It.</param>
    /// <returns>Why, or null when it was done.</returns>
    public static async Task<(int Status, string Message)?> DoneAsync(HttpContext context, string otherwise, Func<Task> handler)
    {
        (int status, string? message) = await PortalEndpoints.InnerStatusAsync(context, handler).ConfigureAwait(false);
        return status is >= 200 and < 300 ? null : (status, message ?? otherwise);
    }

    /// <summary>Makes the layers that are missing, and gives those that are there the fields, labels and domains they lack.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="parts">The layers it is to have.</param>
    /// <param name="srid">The coordinate system of new ones.</param>
    /// <param name="drawn">How a new one is drawn; null for as any other.</param>
    /// <param name="failed">What is said when they cannot be made.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="contexts">What describes a layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The service now, the number of the layer of each part, and why it stopped, if it did.</returns>
    public static async Task<(PublishedService Now, int[] Ids, (int Status, string Message)? Failed)> MakeAsync(
        HttpContext context, PublishedService service, ServicePart[] parts, int srid, Func<ServicePart, object?> drawn, string failed, PostgresLayerCatalog layers, ServiceContexts contexts, CancellationToken cancellation)
    {
        ServicePart[] missing = [.. parts.Where(p => p.LayerId is null)];

        if (missing.Length > 0)
        {
            (int status, string? message, _) = await PortalEndpoints.DefineLayersAsync(context, service.Name, srid,
            [
                .. missing.Select(p => JsonSerializer.SerializeToElement(new
                {
                    name = p.Name, type = p.Geometry is null ? "Table" : "Feature Layer", geometryType = p.Geometry, spatialReference = new { wkid = srid },
                    hasZ = p.Ordinates.HasFlag(GeometryOrdinates.Z), hasM = p.Ordinates.HasFlag(GeometryOrdinates.M),
                    fields = p.Fields.Select(f => f.Length > 0
                        ? (object)new { name = f.Stored, alias = f.Alias, type = "esriFieldType" + f.Type, nullable = true, length = f.Length }
                        : new { name = f.Stored, alias = f.Alias, type = "esriFieldType" + f.Type, nullable = true }),
                })),
            ], string.Empty, cancellation).ConfigureAwait(false);

            if (status is < 200 or >= 300)
            {
                return (service, [], (status, $"{failed}: {message}"));
            }
        }

        PublishedService now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? service;
        int[] ids = [.. parts.Select(p => p.LayerId ?? now.LayersAndTables.First(l => l.Definition.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).LayerIndex)];
        IAdminCatalog catalog = Service<IAdminCatalog>(context);

        for (int i = 0; i < parts.Length; i++)
        {
            PublishedLayer layer = now.LayerOrTable(ids[i])!;
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            if (GlobalIds.FieldOf(described.Fields) is null && await DoneAsync(context, $"GlobalIDs were not added to '{layer.DisplayName}'.",
                    () => HostedDataEndpoints.AddGlobalIdsAsync(context, layer.Definition.Name, layers, Service<PostGisImporter>(context), contexts,
                        Service<ITileCache>(context), catalog, Service<IAuditLog>(context), cancellation)).ConfigureAwait(false) is { } without)
            {
                return (now, ids, without);
            }

            foreach (PartColumn column in parts[i].Fields.Where(f => described.Find(f.Stored) is null))
            {
                if (await DoneAsync(context, $"The field '{column.Stored}' was not added to '{layer.DisplayName}'.", async () =>
                    {
                        if (await HostedDataEndpoints.AddFieldToAsync(
                                context, layer, new HostedDataEndpoints.FieldDesign(column.Stored, column.Type switch { "String" => "Text", "GUID" => "Guid", var t => t }, true,
                                    column.Length > 0 ? column.Length : null, Alias: column.Alias),
                                Service<PostGisImporter>(context), contexts, Service<ITileCache>(context), catalog, Service<IAuditLog>(context), cancellation)
                                .ConfigureAwait(false) is not null)
                        {
                            context.Response.StatusCode = 201;
                        }
                    }).ConfigureAwait(false) is { } refused)
                {
                    return (now, ids, refused);
                }
            }
        }

        // The labels and the domains of the fields, beside whatever the owner has said about them already.
        now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? now;

        for (int i = 0; i < parts.Length; i++)
        {
            PublishedLayer layer = now.LayerOrTable(ids[i])!;
            List<FieldOverride> overrides = [.. layer.FieldOverrides];
            bool changed = false;

            foreach (PartColumn column in parts[i].Fields)
            {
                int at = overrides.FindIndex(o => o.Column.Equals(column.Stored, StringComparison.OrdinalIgnoreCase));
                FieldOverride kept = at >= 0 ? overrides[at] : new FieldOverride(column.Stored, column.Alias, Hidden: false);

                if (column.Domain is { } domain && kept.Domain is null)
                {
                    kept = kept with { Domain = FieldDomain.Coded(domain.Name, domain.Codes.Select(c => new CodedValue(DomainValue.Of(c.Code), c.Name))) };
                }
                else if (at >= 0)
                {
                    continue;
                }

                changed = true;

                if (at >= 0)
                {
                    overrides[at] = kept;
                }
                else
                {
                    overrides.Add(kept);
                }
            }

            if (changed)
            {
                await catalog.SetFieldOverridesAsync(layer.Id, overrides, cancellation).ConfigureAwait(false);
            }

            if (parts[i].LayerId is null)
            {
                await catalog.SetLayerTitleAsync(layer.Id, parts[i].Title, cancellation).ConfigureAwait(false);

                if (parts[i].Geometry is not null && drawn(parts[i]) is { } renderer)
                {
                    SymbologyWrite written = SymbologyConversion.Read(JsonSerializer.Serialize(new { renderer }), layer.RequireGeometryType());
                    await catalog.SetSymbologyAsync(layer.Id, written.Canonical, cancellation).ConfigureAwait(false);
                }
            }
        }

        // ADR-311 §5.1: a service that tracks its changes keeps the history of its new layers too.
        if (missing.Length > 0 && now.ChangeTracking
            && await ChangeTrackingFlags.StartHistoryAsync(context.RequestServices, now, [], cancellation).ConfigureAwait(false) is { } untracked)
        {
            return (now, ids, (409, untracked));
        }

        return (now, ids, null);
    }
}
