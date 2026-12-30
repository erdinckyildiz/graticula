using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Tiles;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Graticula.Host;

/// <summary>
/// ArcGIS's layer administration operations on a hosted feature layer: <c>addToDefinition</c>,
/// <c>deleteFromDefinition</c>, <c>truncate</c> and — for contingent values only — <c>updateDefinition</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>At the addresses ArcGIS clients compute.</b> The ArcGIS API for Python and ArcGIS Pro reach a
/// hosted layer's administration by rewriting <c>/rest/services/</c> to <c>/rest/admin/services/</c>
/// — ArcGIS Online keeps <c>/FeatureServer/</c> as a segment, ArcGIS Enterprise writes
/// <c>{service}.FeatureServer</c> — so both spellings answer, with or without a folder.
/// </para>
/// <para>
/// <b>Doors onto what already exists, not a second implementation.</b> Each operation resolves the
/// layer and hands it to <see cref="HostedDataEndpoints"/>, whose checks — the privilege, hosted
/// only, the table this server created, the columns something depends on, the two-second lock wait —
/// are the ones <c>/admin/hosted/{layer}/fields</c> applies. Only the envelope differs: ArcGIS's
/// <c>{"success": true}</c>, and its <c>{"error": {...}}</c> for a refusal.
/// </para>
/// <para>
/// <b>Fields only.</b> A definition can also carry indexes, types, templates, relationships and
/// more; each is refused by name rather than ignored, because a caller told <c>success</c> about a
/// definition that was half applied will build on the half that is not there (ADR-008 §2).
/// </para>
/// </remarks>
internal static partial class ArcGisAdminEndpoints
{
    /// <summary>Maps the routes.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // The literal `/rest/admin/` stays in each route, because that is how
        // `No_protocol_face_takes_the_catalogue_without_the_fallback` knows these are administrative:
        // an admin action during a catalogue outage fails rather than acting on remembered state.
        foreach (string folder in (string[])["", "/{folder}"])
        {
            foreach (string service in (string[])["{serviceName}/FeatureServer", "{serviceName}.FeatureServer"])
            {
                app.MapPost($"/rest/admin/services{folder}/{service}/{{layerId:int}}/addToDefinition", AddToDefinitionAsync)
                    .Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
                app.MapPost($"/rest/admin/services{folder}/{service}/{{layerId:int}}/deleteFromDefinition", DeleteFromDefinitionAsync)
                    .Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
                app.MapPost($"/rest/admin/services{folder}/{service}/{{layerId:int}}/truncate", TruncateAsync)
                    .Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
                app.MapPost($"/rest/admin/services{folder}/{service}/{{layerId:int}}/updateDefinition", UpdateLayerDefinitionAsync)
                    .Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
            }
        }

        MapService(app);
        MapWebhooks(app); // ADR-266: a feature service's webhooks — ArcGisAdminEndpoints.Webhooks.cs
    }

    /// <summary>ArcGIS field types this server can add a column for, as the hosted field types.</summary>
    internal static readonly IReadOnlyDictionary<string, string> AddableTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["esriFieldTypeSmallInteger"] = "SmallInteger",
            ["esriFieldTypeInteger"] = "Integer",
            ["esriFieldTypeBigInteger"] = "BigInteger",
            ["esriFieldTypeSingle"] = "Single",
            ["esriFieldTypeDouble"] = "Double",
            ["esriFieldTypeString"] = "Text",
            ["esriFieldTypeDate"] = "Date",
            ["esriFieldTypeGUID"] = "Guid",
        };

    /// <summary>
    /// Reads the <c>fields</c> of an <c>addToDefinition</c> or <c>deleteFromDefinition</c> document.
    /// </summary>
    /// <param name="json">The parameter's value.</param>
    /// <param name="adding">Whether types are needed.</param>
    /// <param name="fields">The fields, when this returns true.</param>
    /// <param name="error">Why not, when it returns false.</param>
    /// <returns>Whether the document can be applied.</returns>
    internal static bool TryDefinition(
        string? json, bool adding, out List<HostedDataEndpoints.FieldDesign> fields, out string? error)
    {
        fields = [];
        error = null;
        string parameter = adding ? "addToDefinition" : "deleteFromDefinition";

        if (string.IsNullOrWhiteSpace(json))
        {
            error = $"'{parameter}' is required.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"'{parameter}' must be a JSON object.";
                return false;
            }

            string[] others = [.. root.EnumerateObject().Select(p => p.Name).Where(n => n != "fields")];

            if (others.Length > 0)
            {
                error =
                    $"'{parameter}' carries {string.Join(", ", others)}, and this server changes a hosted "
                    + "layer's fields only. Nothing was applied: send the fields on their own.";
                return false;
            }

            if (!root.TryGetProperty("fields", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array
                || list.GetArrayLength() == 0)
            {
                error = $"'{parameter}' names no fields.";
                return false;
            }

            foreach (JsonElement field in list.EnumerateArray())
            {
                string? name = field.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString()
                    : null;

                if (string.IsNullOrWhiteSpace(name))
                {
                    error = "Every field needs a 'name'.";
                    return false;
                }

                if (!adding)
                {
                    fields.Add(new HostedDataEndpoints.FieldDesign(name, null, null));
                    continue;
                }

                string? type = field.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString()
                    : null;

                if (type is null || !AddableTypes.TryGetValue(type, out string? hosted))
                {
                    error = type switch
                    {
                        null => $"Field '{name}' has no 'type'.",
                        _ when type.Equals("esriFieldTypeGlobalID", StringComparison.OrdinalIgnoreCase) =>
                            $"Field '{name}' is a GlobalID, which is added with POST /admin/hosted/{{layer}}/global-ids "
                            + "so that every existing row is given one.",
                        _ => $"Field '{name}' has type '{type}', and a hosted layer's column is one of "
                            + string.Join(", ", AddableTypes.Keys) + ".",
                    };
                    return false;
                }

                int? length = type.Equals("esriFieldTypeString", StringComparison.OrdinalIgnoreCase)
                    && field.TryGetProperty("length", out JsonElement l) && l.TryGetInt32(out int characters)
                        ? characters
                        : null;

                // A domain or a default would be a second change folded into this one, and dropping
                // either silently is the half-applied definition this class refuses. An alias is a
                // label (ADR-063), kept beside the table; one longer than ArcGIS allows is refused rather than cut.
                foreach (string unsupported in (string[])["domain", "defaultValue"])
                {
                    if (field.TryGetProperty(unsupported, out JsonElement carried) && carried.ValueKind != JsonValueKind.Null)
                    {
                        error =
                            $"Field '{name}' carries a {unsupported}, which addToDefinition does not set here. "
                            + "Add the field without it, then give it a domain or a default through the layer's field settings (ADR-065).";
                        return false;
                    }
                }

                // Every added column accepts null: rows already in the table have no value for it,
                // which AddFieldToAsync says in its own answer. `nullable: false` is refused
                // rather than silently made nullable.
                if (field.TryGetProperty("nullable", out JsonElement nullable) && nullable.ValueKind == JsonValueKind.False)
                {
                    error =
                        $"Field '{name}' asks for nullable false. A column added to a layer that already has "
                        + "features cannot be required without a default, and this server does not invent one.";
                    return false;
                }

                string? alias = field.TryGetProperty("alias", out JsonElement said) && said.ValueKind == JsonValueKind.String
                    ? said.GetString()
                    : null;

                if (alias is { Length: > 255 })
                {
                    error = $"The alias of '{name}' is {alias.Length} characters, and an alias is at most 255.";
                    return false;
                }

                fields.Add(new HostedDataEndpoints.FieldDesign(name, hosted, true, length, Alias: alias));
            }

            return true;
        }
        catch (JsonException)
        {
            error = $"'{parameter}' is not valid JSON.";
            return false;
        }
    }

    private static async Task AddToDefinitionAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback services,
        PostgresLayerCatalog layers,
        PostGisImporter importer,
        ServiceContexts contexts,
        ITileCache tiles,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await LayerAsync(context, services, layers, serviceName, layerId, "add a field to", cancellation)
            .ConfigureAwait(false) is not { } found)
        {
            return;
        }

        IFormCollection form = await FormAsync(context, cancellation).ConfigureAwait(false);

        // ADR-312 §5.5: a definition carrying contingent values goes to their door, which answers addedContingentValueIds.
        if (ContingentDefinition(form["addToDefinition"].ToString()) is { } contingent)
        {
            await ContingentValueEndpoints.AddToDefinitionAsync(context, found, contingent, contexts, catalog, audit, cancellation)
                .ConfigureAwait(false);
            return;
        }

        if (!TryDefinition(form["addToDefinition"].ToString(), adding: true, out List<HostedDataEndpoints.FieldDesign> fields, out string? error))
        {
            await RefuseAsync(context, 400, error!).ConfigureAwait(false);
            return;
        }

        foreach (HostedDataEndpoints.FieldDesign field in fields)
        {
            if (await HostedDataEndpoints
                .AddFieldToAsync(context, found, field, importer, contexts, tiles, catalog, audit, cancellation)
                .ConfigureAwait(false) is null)
            {
                // The refusal is written. Fields before this one were added — each is its own ALTER,
                // and the answer for that field already says why this one was not.
                return;
            }
        }

        await Results.Json(new { success = true }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task DeleteFromDefinitionAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback services,
        PostgresLayerCatalog layers,
        PostGisImporter importer,
        ServiceContexts contexts,
        ITileCache tiles,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await LayerAsync(context, services, layers, serviceName, layerId, "drop a field from", cancellation)
            .ConfigureAwait(false) is not { } found)
        {
            return;
        }

        IFormCollection form = await FormAsync(context, cancellation).ConfigureAwait(false);

        // ADR-312 §5.5, amended 2026-12-10 (D-475): a definition carrying contingent values goes to their door.
        if (ContingentDefinition(form["deleteFromDefinition"].ToString()) is { } contingent)
        {
            await ContingentValueEndpoints.DeleteFromDefinitionAsync(context, found, contingent, contexts, catalog, audit, cancellation)
                .ConfigureAwait(false);
            return;
        }

        if (!TryDefinition(form["deleteFromDefinition"].ToString(), adding: false, out List<HostedDataEndpoints.FieldDesign> fields, out string? error))
        {
            await RefuseAsync(context, 400, error!).ConfigureAwait(false);
            return;
        }

        foreach (HostedDataEndpoints.FieldDesign field in fields)
        {
            if (await HostedDataEndpoints
                .DropFieldFromAsync(context, found, field.Name!, importer, contexts, tiles, catalog, audit, cancellation)
                .ConfigureAwait(false) is null)
            {
                return;
            }
        }

        await Results.Json(new { success = true }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// A layer's <c>updateDefinition</c> — contingent values (ADR-312 §5.5), what its images are (ADR-374) or how it is
    /// drawn (ADR-377), <b>one at a time</b>. Every other key is refused by name: a layer's fields, domains and subtypes are
    /// changed on its Studio pages here, and a caller told <c>success</c> about a half-applied definition builds on the half
    /// that is not there.
    /// </summary>
    private static async Task UpdateLayerDefinitionAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback services,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        IAdminCatalog catalog,
        IAuditLog audit,
        ThumbnailWarmer thumbnails,
        CancellationToken cancellation)
    {
        if (await LayerAsync(context, services, layers, serviceName, layerId, "change the definition of", cancellation)
            .ConfigureAwait(false) is not { } found)
        {
            return;
        }

        IFormCollection form = await FormAsync(context, cancellation).ConfigureAwait(false);
        string text = form["updateDefinition"].ToString();

        if (string.IsNullOrWhiteSpace(text))
        {
            await RefuseAsync(context, 400, "'updateDefinition' is required.").ConfigureAwait(false);
            return;
        }

        if (ContingentDefinition(text) is { } contingent)
        {
            await ContingentValueEndpoints.UpdateDefinitionAsync(context, found, contingent, contexts, catalog, audit, cancellation)
                .ConfigureAwait(false);
            return;
        }

        string said;

        try
        {
            // ADR-374: what a layer of camera points says of its images, alone in its request as contingent values are.
            if (System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject { Count: 1 } one
                && one.TryGetPropertyValue("orientedImageryInfo", out System.Text.Json.Nodes.JsonNode? imagery))
            {
                await OrientedImagery.OrientedImageryEndpoints
                    .UpdateDefinitionAsync(context, found, imagery, contexts, catalog, audit, cancellation).ConfigureAwait(false);
                return;
            }

            using JsonDocument document = JsonDocument.Parse(text);

            // ADR-377: how the layer is drawn, alone in its request as the two above are.
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().Count() == 1
                && document.RootElement.TryGetProperty("drawingInfo", out JsonElement drawing))
            {
                await UpdateDrawingAsync(
                    context, found, drawing, catalog, audit, layers, contexts, thumbnails, cancellation).ConfigureAwait(false);
                return;
            }

            said = document.RootElement.ValueKind == JsonValueKind.Object
                ? string.Join(", ", document.RootElement.EnumerateObject().Select(p => p.Name))
                : string.Empty;
        }
        catch (JsonException)
        {
            await RefuseAsync(context, 400, "'updateDefinition' is not valid JSON.").ConfigureAwait(false);
            return;
        }

        await RefuseAsync(
            context, 400,
            (said.Length == 0 ? "'updateDefinition' must be a JSON object. " : $"'updateDefinition' carries {said}. ")
            + "A layer's updateDefinition here changes contingentValuesDefinition, orientedImageryInfo or drawingInfo, one at a time; a layer's fields, "
            + "domains and subtypes are changed on its pages in Studio, and the service's properties by the service's updateDefinition. "
            + "Nothing was applied.").ConfigureAwait(false);
    }

    /// <summary>
    /// Stores a <c>drawingInfo</c> a client sent through <c>updateDefinition</c> — ADR-377. The answer is ArcGIS's
    /// <c>success</c>, with <c>losses</c> beside it when something sent is not drawn: the write is a success, and a
    /// caller who is not told what fell out of it finds out from a map.
    /// </summary>
    private static async Task UpdateDrawingAsync(
        HttpContext context,
        PublishedLayer layer,
        JsonElement drawing,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        ThumbnailWarmer thumbnails,
        CancellationToken cancellation)
    {
        if (drawing.ValueKind != JsonValueKind.Object
            || !drawing.TryGetProperty("renderer", out JsonElement renderer)
            || renderer.ValueKind != JsonValueKind.Object)
        {
            await RefuseAsync(
                context, 400,
                "'drawingInfo' must be an object with a 'renderer' object. The generated appearance is put back on the "
                + "layer's page in Studio. Nothing was applied.").ConfigureAwait(false);
            return;
        }

        if (await AdminEndpoints.StoreSymbologyAsync(
                context, layer, drawing.GetRawText(), keepUnusablePictures: false, catalog, audit, layers, contexts,
                thumbnails, cancellation).ConfigureAwait(false) is not { } stored)
        {
            return;
        }

        IResult answer = stored.Losses.Length == 0
            ? Results.Json(new { success = true })
            : Results.Json(new { success = true, losses = stored.Losses });

        await answer.ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task TruncateAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback services,
        PostgresLayerCatalog layers,
        PostGisImporter importer,
        ServiceContexts contexts,
        ITileCache tiles,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await LayerAsync(context, services, layers, serviceName, layerId, "empty", cancellation)
            .ConfigureAwait(false) is not { } found)
        {
            return;
        }

        IFormCollection form = await FormAsync(context, cancellation).ConfigureAwait(false);

        if (IsTrue(form["async"].ToString()))
        {
            // A client that asked for async waits for a statusURL; answering success with none would
            // leave it polling nothing.
            await RefuseAsync(
                context, 400,
                "'async=true' is not offered: truncate is one statement here and answers when it is done. "
                + "Send async=false.").ConfigureAwait(false);
            return;
        }

        if (await HostedDataEndpoints
            .TruncateHostedAsync(context, found, IsTrue(form["attachmentOnly"].ToString()), importer, contexts, tiles, catalog, audit, cancellation)
            .ConfigureAwait(false))
        {
            await Results.Json(new { success = true }).ExecuteAsync(context).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The layer at an admin address, after the privilege — so a caller without it learns nothing
    /// about which services exist.
    /// </summary>
    /// <summary>A hosted layer by its service and index, for a caller who manages it; or the refusal, and null.</summary>
    internal static Task<PublishedLayer?> HostedLayerAtAsync(
        HttpContext context, CatalogFallback services, PostgresLayerCatalog layers, string serviceName, int layerId,
        string what, CancellationToken cancellation) =>
        LayerAsync(context, services, layers, serviceName, layerId, what, cancellation);

    private static async Task<PublishedLayer?> LayerAsync(
        HttpContext context,
        CatalogFallback services,
        PostgresLayerCatalog layers,
        string serviceName,
        int layerId,
        string what,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false))
        {
            return null;
        }

        string? folder = context.Request.RouteValues.TryGetValue("folder", out object? given) ? given as string : null;

        CatalogAnswer answer = await services.FindServiceAsync(folder, serviceName, cancellation).ConfigureAwait(false);

        if (answer.Service?.LayerOrTable(layerId) is not { } layer)
        {
            await RefuseAsync(
                context, 404,
                $"There is no layer {layerId} in a feature service '{(folder is null ? serviceName : folder + "/" + serviceName)}'.")
                .ConfigureAwait(false);
            return null;
        }

        return await HostedDataEndpoints
            .HostedLayerAsync(context, layers, layer.Definition.Name, what, cancellation)
            .ConfigureAwait(false);
    }

    private static async Task<IFormCollection> FormAsync(HttpContext context, CancellationToken cancellation) =>
        context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : new FormCollection(context.Request.Query.ToDictionary(q => q.Key, q => q.Value));

    private static bool IsTrue(string value) => value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>An <c>addToDefinition</c>, <c>deleteFromDefinition</c> or <c>updateDefinition</c> object when it carries a <c>contingentValuesDefinition</c>, or null.</summary>
    /// <param name="json">The parameter's value.</param>
    /// <returns>The object, cloned, or null.</returns>
    internal static JsonElement? ContingentDefinition(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("contingentValuesDefinition", out _)
                    ? document.RootElement.Clone()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Task RefuseAsync(HttpContext context, int code, string message) =>
        Results.Json(new { error = new { code, message, details = Array.Empty<string>() } }, statusCode: code).ExecuteAsync(context);
}
