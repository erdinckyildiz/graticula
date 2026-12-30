using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Coverages;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Graticula.Providers.PostGis;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Runs the server's own analysis tasks — ADR-376: what the plan names written to the run's directory, the task run in the
/// same fenced process as a user's tool, its questions about travel and elevation answered, and each result kept as a layer,
/// a table, an image service or an item of the caller's.
/// </summary>
internal sealed partial class ToolRunner
{
    /// <summary>The most values the slices given to a run may have together: 1.6 GB as doubles.</summary>
    internal const long SliceValueLimit = 200_000_000;

    /// <summary>The cells of elevation read for a terrain task that was given none (INFERRED).</summary>
    private const long ElevationCells = 4_000_000;

    /// <summary>How often one run may end with a question before it is stopped.</summary>
    private const int Rounds = 12;

    private async Task<(JsonObject Results, string Fence)> RunHostedAsync(
        JobRecord job, JsonObject plan, string directory, List<JsonObject> messages, CancellationToken cancellation)
    {
        string service = plan["service"]!.GetValue<string>(), name = plan["task"]!.GetValue<string>();
        HostedTask task = HostedTasks.Find(service, name)
            ?? throw new InvalidOperationException($"'{name}' is not a task this server runs.");
        Caller caller = new(plan["by"]?.GetValue<string>(), plan["from"]?.GetValue<string>());
        Directory.CreateDirectory(Path.Combine(directory, "inputs"));

        if (task.Own)
        {
            return (await RunOwnAsync(job, task, plan, directory, caller, messages, cancellation).ConfigureAwait(false), "not needed");
        }

        JsonObject inputs = await WriteInputsAsync(job, plan, directory, cancellation).ConfigureAwait(false);
        JsonObject run = new()
        {
            ["mode"] = "hosted",
            ["service"] = service,
            ["task"] = name,
            ["parameters"] = plan["parameters"]!.DeepClone(),
            ["inputs"] = inputs,
            ["wanted"] = plan["wanted"]!.DeepClone(),
            ["context"] = plan["context"]!.DeepClone(),
            ["limits"] = ToolSandbox.Limits(_settings),
        };
        (JsonObject result, string fence) = await RunAskingAsync(plan, run, directory, messages, cancellation).ConfigureAwait(false);

        using CancellationTokenSource publishing = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        publishing.CancelAfter(_settings.WallClock);
        JsonObject results = [];
        List<Action> finish = [];

        await AllOrNoneAsync(job, publishing, async withdraw =>
        {
            // What is written over an existing layer goes last: it is the one thing that cannot be taken back.
            foreach (JsonObject output in plan["outputs"]!.AsArray().OfType<JsonObject>().OrderBy(o => o["over"] is null ? 0 : 1))
            {
                string at = output["name"]!.GetValue<string>();

                if (await KeepAsync(job, task, plan, output, result, directory, caller, withdraw, finish, messages, publishing.Token).ConfigureAwait(false) is { } kept)
                {
                    results[at] = new JsonObject
                    {
                        ["paramName"] = at,
                        ["dataType"] = "GPString",
                        ["value"] = kept,
                    };
                }
            }

            if (results.Count == 0)
            {
                throw new InvalidOperationException("The task found nothing, so there is no result to keep.");
            }
        }, cancellation).ConfigureAwait(false);

        // A result the run did not make is still listed, with no value, as a geoprocessing service lists every output it
        // declares: the ArcGIS API for Python fails on a job whose results are fewer than its task's (ADR-376 §5.13).
        foreach (HostedResult declared in task.Results.Where(r => results[r.Name] is null))
        {
            results[declared.Name] = new JsonObject { ["paramName"] = declared.Name, ["dataType"] = "GPString", ["value"] = null };
        }

        foreach (Action done in finish)
        {
            done();
        }

        if (string.Equals(plan["parameters"]!["deleteRouteData"]?.GetValue<string>(), "true", StringComparison.OrdinalIgnoreCase)
            && plan["inputs"]!["routeData"]?["document"]?.GetValue<string>() is { } used
            && await _services.GetRequiredService<IDocumentStore>().FindAsync(used, cancellation).ConfigureAwait(false) is { DeleteProtected: false } routed)
        {
            await _services.GetRequiredService<RecycleBinService>().RecycleRowsAsync(
                "item", Guid.Parse(routed.Id), Guid.Parse(routed.Id), Documents.RecycleKindOf(routed.Kind), routed.Title, routed.Owner, job.Owner, cancellation)
                .ConfigureAwait(false);
            await AuditAsync(job, caller, "document.delete", routed.Id, new { title = routed.Title, job = job.Id }, cancellation).ConfigureAwait(false);
        }

        return (results, fence);
    }

    /// <summary>
    /// Runs the task until it ends with something other than a question. A question names no address and no file: it is
    /// answered from the routing service and the images chosen when the run was submitted (ADR-376 §5.6, §5.7).
    /// </summary>
    private async Task<(JsonObject Result, string Fence)> RunAskingAsync(
        JsonObject plan, JsonObject run, string directory, List<JsonObject> messages, CancellationToken cancellation)
    {
        HostedTravel? travel = null;

        for (int round = 0; round < Rounds; round++)
        {
            File.Delete(Path.Combine(directory, "result.json"));

            if (Directory.Exists(Path.Combine(directory, "outputs")))
            {
                Directory.Delete(Path.Combine(directory, "outputs"), recursive: true);
            }

            await File.WriteAllTextAsync(Path.Combine(directory, "run.json"), run.ToJsonString(), cancellation).ConfigureAwait(false);
            (JsonObject result, string fence) = await RunFencedAsync(directory, messages, cancellation).ConfigureAwait(false);

            if (result["ask"] is not JsonObject question)
            {
                return (result, fence);
            }

            string kind = question["kind"]?.GetValue<string>() ?? string.Empty;

            if (kind == "elevation" && plan["elevation"] is JsonArray surfaces)
            {
                run["inputs"]!["elevationLayer"] = await WriteElevationAsync(surfaces, question, directory, messages, cancellation).ConfigureAwait(false);
                continue;
            }

            if (plan["travel"] is not JsonObject chosen || question["key"]?.GetValue<string>() is not { } key || !QuestionKey().IsMatch(key))
            {
                throw new InvalidOperationException("The task asked for something it is not given.");
            }

            JsonObject answer = chosen["service"]?.GetValue<string>() is not { } service
                ? new JsonObject { ["error"] = chosen["why"]?.GetValue<string>() }
                : await (travel ??= await HostedTravel.OpenAsync(_services, service, cancellation).ConfigureAwait(false))
                    .AnswerAsync(question, cancellation).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(directory, "inputs", $"travel-{key}.json"), answer.ToJsonString(), cancellation).ConfigureAwait(false);
        }

        throw new InvalidOperationException("The task kept asking for travel times and was stopped.");
    }

    [GeneratedRegex("^[0-9a-f]{24}$")]
    private static partial Regex QuestionKey();

    // ------------------------------------------------------------------ inputs

    /// <summary>Everything the plan names, written into the run's directory; each input's file by its name.</summary>
    private async Task<JsonObject> WriteInputsAsync(JobRecord job, JsonObject plan, string directory, CancellationToken cancellation)
    {
        JsonObject written = [];
        AnalysisExtent? within = null;
        Envelope? part = null;
        int partSrid = 4326;

        if (AnalysisEndpoints.ContextOf(plan["context"]!.ToJsonString(), legacy: false).Extent is { } box)
        {
            within = new AnalysisExtent(
                box["xmin"]!.GetValue<double>(), box["ymin"]!.GetValue<double>(), box["xmax"]!.GetValue<double>(), box["ymax"]!.GetValue<double>(),
                partSrid = box["srid"]!.GetValue<int>());
            part = new Envelope(within.XMin, within.YMin, within.XMax, within.YMax);
        }

        // The feature service reads only what overlaps the extent; the raster service's extent is its result's (as documented).
        if (plan["service"]!.GetValue<string>() != "feature")
        {
            within = null;
        }

        long values = 0;
        int index = 0;

        foreach ((string name, JsonNode? named) in plan["inputs"]!.AsObject())
        {
            index++;
            JsonObject input = (JsonObject)named!;

            if (input["document"]?.GetValue<string>() is { } id)
            {
                written[name] = await WriteDocumentAsync(name, id, directory, cancellation).ConfigureAwait(false);
            }
            else if (input["coverage"]?.GetValue<string>() is { } coverageName)
            {
                PublishedCoverage coverage = await CoverageAsync(name, input, cancellation).ConfigureAwait(false);
                await WriteAboutAsync(name, coverage, directory, cancellation).ConfigureAwait(false);

                if (input["slices"]?.GetValue<bool>() == true)
                {
                    (string file, long held) = await WriteSlicesAsync(name, coverage, input["where"]?.GetValue<string>(), directory, values, cancellation)
                        .ConfigureAwait(false);
                    values = held;
                    written[name] = file;
                }
                else
                {
                    (Envelope, long)? only = null;

                    if (input["part"]?.GetValue<bool>() == true && part is not null)
                    {
                        Envelope there = await ImageServerEndpoints.ProjectEnvelopeAsync(
                            part.Value, partSrid, coverage.Info.Srid, _services.GetRequiredService<IProjector>(), cancellation).ConfigureAwait(false)
                            ?? throw new InvalidOperationException($"context's extent has no place in the reference of {name}.");

                        // A little more than asked, for what looks at a cell's neighbours.
                        only = (Grown(there, 0.05), long.MaxValue);
                    }

                    written[name] = only is null && input["rule"] is null && Whole(coverage)
                        ? await CopyImageAsync(name, coverage, directory, cancellation).ConfigureAwait(false)
                        : await WriteRasterAsync(name, coverage.Folder, coverageName, directory, cancellation, only, input["rule"]?.GetValue<string>())
                            .ConfigureAwait(false);
                }
            }
            else
            {
                written[name] = await WriteFeaturesAsync(job, name, index, input, within, directory, cancellation).ConfigureAwait(false);
            }
        }

        return written;
    }

    private static Envelope Grown(Envelope box, double by) => new(
        box.MinX - (box.Width * by), box.MinY - (box.Height * by), box.MaxX + (box.Width * by), box.MaxY + (box.Height * by));

    /// <summary>Whether an image is one file of this server's disk, and within what a run is given: handed over as it is.</summary>
    private static bool Whole(PublishedCoverage coverage) =>
        !Graticula.Raster.Tiff.VrtMosaicReader.IsMosaic(coverage.Path) && File.Exists(coverage.Path)
        && (long)coverage.Info.Width * coverage.Info.Height is var cells
        && cells <= RasterCellLimit && cells * coverage.Info.Bands.Count <= RasterValueLimit;

    private static async Task<string> CopyImageAsync(string name, PublishedCoverage coverage, string directory, CancellationToken cancellation)
    {
        await CopyAsync(coverage.Path, Path.Combine(directory, "inputs", name + ".tif"), cancellation).ConfigureAwait(false);
        return $"inputs/{name}.tif";
    }

    private static async Task CopyAsync(string from, string to, CancellationToken cancellation)
    {
        await using FileStream source = File.OpenRead(from);
        await using FileStream target = File.Create(to);
        await source.CopyToAsync(target, cancellation).ConfigureAwait(false);
    }

    private async Task<PublishedCoverage> CoverageAsync(string name, JsonObject input, CancellationToken cancellation) =>
        _coverages is not null
        && await _coverages.FindAsync(input["folder"]?.GetValue<string>(), input["coverage"]!.GetValue<string>(), cancellation).ConfigureAwait(false) is { } found
            ? found
            : throw new InvalidOperationException($"The image service given as {name} was removed after the run was submitted.");

    /// <summary>What the server knows of an image besides its cells: what it is called and its classes.</summary>
    private static async Task WriteAboutAsync(string name, PublishedCoverage coverage, string directory, CancellationToken cancellation)
    {
        JsonObject about = new() { ["name"] = coverage.ServiceName };

        if (ImageServerEndpoints.AttributeTableOf(coverage) is { } table)
        {
            about["classes"] = new JsonArray([.. table.Classes.Select(c => (JsonNode)new JsonObject
            {
                ["value"] = c.Value,
                ["name"] = c.Name,
                ["color"] = c.Colour is { } colour ? Graticula.Coverages.RasterAttributeTable.Hex(colour) : null,
            })]);
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "inputs", name + ".about.json"), about.ToJsonString(), cancellation).ConfigureAwait(false);
    }

    /// <summary>Every image of a service on its own — a multidimensional one's slices — and the values read so far.</summary>
    private async Task<(string File, long Values)> WriteSlicesAsync(
        string name, PublishedCoverage coverage, string? where, string directory, long values, CancellationToken cancellation)
    {
        HashSet<int>? only = null;

        if (where is not null)
        {
            List<CatalogImage> images = await ImageServerEndpoints.CatalogAsync(coverage, _readers!, cancellation).ConfigureAwait(false);
            (only, string? bad) = await ImageServerEndpoints.WhereAsync(ServerContext(), images, where, cancellation).ConfigureAwait(false);

            if (bad is not null)
            {
                throw new InvalidOperationException($"{name}: {bad}");
            }

            if (only?.Count == 0)
            {
                throw new InvalidOperationException($"{name}: no image of '{coverage.QualifiedName}' fits \"{where}\".");
            }
        }

        // Measured before they are copied: the images of one service are on one grid, the smallest of them no larger than it.
        int count = only?.Count ?? Math.Max(1, coverage.Images?.Count ?? 1);
        long each = ImageServerEndpoints.IsMultidimensional(coverage) ? (long)coverage.Info.Width * coverage.Info.Height * coverage.Info.Bands.Count : 0;
        values += each * count;

        if (values > SliceValueLimit)
        {
            throw new InvalidOperationException($"{name} has {count:N0} slices of {each:N0} values, more than the {SliceValueLimit:N0} values a run is given.");
        }

        (List<CoverageAdminEndpoints.Picture> pictures, string? refusal) = await CoverageAdminEndpoints.CopyPicturesAsync(
            _services, coverage, Path.Combine(directory, "inputs"), only, cancellation).ConfigureAwait(false);

        if (refusal is not null)
        {
            throw new InvalidOperationException($"{name}: {refusal}");
        }

        if (each == 0 && (values += pictures.Sum(p => new FileInfo(p.Path).Length / 2)) > SliceValueLimit * 4)
        {
            throw new InvalidOperationException($"{name}: its {pictures.Count:N0} images are more than a run is given at once.");
        }

        JsonArray slices = [.. pictures.Select(p => (JsonNode)new JsonObject
        {
            ["file"] = $"inputs/{Path.GetFileName(p.Path)}",
            ["variable"] = p.Variable,
            ["dimensions"] = new JsonObject([.. (p.Dimensions ?? new Dictionary<string, double>()).Select(d => KeyValuePair.Create(d.Key, (JsonNode?)d.Value))]),
            ["time"] = p.Acquired?.ToUnixTimeMilliseconds(),
            ["name"] = p.Name,
        })];
        string file = $"inputs/{name}.slices.json";
        await File.WriteAllTextAsync(Path.Combine(directory, file), new JsonObject { ["slices"] = slices }.ToJsonString(), cancellation).ConfigureAwait(false);
        return (file, values);
    }

    private Microsoft.AspNetCore.Http.DefaultHttpContext ServerContext() => new() { RequestServices = _services };

    private async Task<string> WriteDocumentAsync(string name, string id, string directory, CancellationToken cancellation)
    {
        IDocumentStore documents = _services.GetRequiredService<IDocumentStore>();
        Document item = await documents.FindAsync(id, cancellation).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The item given as {name} was removed after the run was submitted.");
        string file = $"inputs/{name}{Path.GetExtension(item.FileName).ToLowerInvariant()}", path = Path.Combine(directory, file);

        if (_services.GetRequiredService<ScenePackageFiles>().PathOf(item.ContentFile) is { } large)
        {
            await CopyAsync(large, path, cancellation).ConfigureAwait(false);
        }
        else
        {
            await File.WriteAllBytesAsync(path, await documents.ContentAsync(id, cancellation).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The item given as {name} has no file."), cancellation).ConfigureAwait(false);
        }

        return file;
    }

    private async Task<string> WriteFeaturesAsync(
        JobRecord job, string name, int index, JsonObject input, AnalysisExtent? within, string directory, CancellationToken cancellation)
    {
        LayerDefinition definition;
        LayerDescription described;
        string? table = null;

        if (input["collection"] is JsonObject sent)
        {
            if (input["filter"] is null && within is null)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "inputs", name + ".esri.json"), sent.ToJsonString(), cancellation).ConfigureAwait(false);
                return $"inputs/{name}.esri.json";
            }

            if (!AnalysisCollections.TryRead(sent, name, out AnalysisCollections.Collection? collection, out string? unread)
                || !AnalysisCollections.TryRows(collection!, name, out IReadOnlyList<CollectionRow> rows, out unread))
            {
                throw new InvalidOperationException(unread);
            }

            table = PostGisImporter.CollectionTableFor(job.Id, index);
            await _importer.WriteCollectionAsync(table, [.. collection!.Columns.Select(c => c.Column)], collection.Srid, rows, cancellation).ConfigureAwait(false);
            (definition, described) = (AnalysisCollections.LayerOf(collection, table).Definition, collection.Described);
        }
        else
        {
            PublishedLayer layer = await _layers.FindByIdAsync(Guid.Parse(input["layer"]!.GetValue<string>()), cancellation).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The layer given as {name} was removed after the run was submitted.");
            (_, described) = await _contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            definition = layer.Definition;
        }

        try
        {
            if (!WhereClause.TryParse(input["filter"]?.GetValue<string>(), [.. described.Fields.Select(f => f.Name)], LayerDefinition.Quote,
                    out ParsedWhere where, out string? bad, described.Fields.ToDictionary(f => f.Name, f => f.Type)))
            {
                throw new InvalidOperationException($"The filter on {name} no longer reads against its fields: {bad}");
            }

            int count = await _importer.WriteGeoJsonAsync(
                // Without the row's own global id: a result is given ids of its own, and the old one would stand beside it as globalid_1.
                new AnalysisInput(definition, [.. described.Fields.Select(f => f.Name).Where(f => !f.Equals("globalid", StringComparison.OrdinalIgnoreCase))], where, within),
                Path.Combine(directory, "inputs", name + ".geojson"), HostedTaskEndpoints.FeatureLimit, cancellation, definition.Name).ConfigureAwait(false);

            return count > HostedTaskEndpoints.FeatureLimit
                ? throw new InvalidOperationException(
                    $"{name} holds more than the {HostedTaskEndpoints.FeatureLimit:N0} features a run is given; filter it, or give context an extent.")
                : $"inputs/{name}.geojson";
        }
        finally
        {
            if (table is not null)
            {
                await _importer.DropAnalysisAsync(table, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The organisation's elevation where the task asked for it — ADR-376 §5.7: of the images its administrator marked as
    /// elevation, the finest that covers the places, clipped to them and what the task may reach.
    /// </summary>
    private async Task<string> WriteElevationAsync(
        JsonArray surfaces, JsonObject question, string directory, List<JsonObject> messages, CancellationToken cancellation)
    {
        double[] asked = [.. question["box"]!.AsArray().Select(v => v!.GetValue<double>())];
        double? reach = question["reach"]?.GetValue<double>();
        Envelope places = new(asked[0], asked[1], asked[2], asked[3]);
        IProjector projector = _services.GetRequiredService<IProjector>();
        List<(PublishedCoverage Surface, Envelope There, bool Covers, double Cell)> found = [];

        foreach (JsonObject surface in surfaces.OfType<JsonObject>())
        {
            if (_coverages is null || await _coverages.FindAsync(surface["folder"]?.GetValue<string>(), surface["coverage"]!.GetValue<string>(), cancellation)
                    .ConfigureAwait(false) is not { } coverage
                || await ImageServerEndpoints.ProjectEnvelopeAsync(places, 4326, coverage.Info.Srid, projector, cancellation).ConfigureAwait(false) is not { } there)
            {
                continue;
            }

            Envelope whole = coverage.Info.Extent;

            if (there.MinX > whole.MaxX || there.MaxX < whole.MinX || there.MinY > whole.MaxY || there.MaxY < whole.MinY)
            {
                continue;
            }

            // Compared in degrees: the width of a cell where the places are, whatever its reference measures in.
            double middleX = (there.MinX + there.MaxX) / 2, middleY = (there.MinY + there.MaxY) / 2, cell = whole.Width / coverage.Info.Width;
            Envelope? size = await ImageServerEndpoints.ProjectEnvelopeAsync(
                new Envelope(middleX, middleY, middleX + cell, middleY + cell), coverage.Info.Srid, 4326, projector, cancellation).ConfigureAwait(false);
            found.Add((coverage, there,
                there.MinX >= whole.MinX && there.MaxX <= whole.MaxX && there.MinY >= whole.MinY && there.MaxY <= whole.MaxY,
                size?.Width ?? double.MaxValue));
        }

        if (found.Count == 0)
        {
            throw new InvalidOperationException(surfaces.Count == 0
                ? "This task needs elevation, and no elevation is shared with you here: give elevationLayer, or an administrator can mark an image service as elevation on its page."
                : "None of this organisation's elevation reaches these places; give elevationLayer.");
        }

        (PublishedCoverage chosen, Envelope box, _, _) = found.OrderByDescending(f => f.Covers).ThenBy(f => f.Cell).First();

        if (reach is { } metres)
        {
            // Around the places in their own degrees, then into the image's reference.
            double up = metres / 110_574 * 1.05, across = Math.Min(180, up / Math.Max(0.05, Math.Cos((asked[1] + asked[3]) / 2 * Math.PI / 180)));
            box = await ImageServerEndpoints.ProjectEnvelopeAsync(
                new Envelope(asked[0] - across, asked[1] - up, asked[2] + across, asked[3] + up), 4326, chosen.Info.Srid, projector, cancellation)
                .ConfigureAwait(false) ?? box;
        }
        else
        {
            // As far as water may run: as much of the image around the places as a run reads.
            double side = Math.Sqrt(ElevationCells) * 0.98 * chosen.Info.Extent.Width / chosen.Info.Width;
            double x = Math.Max(0, (side - box.Width) / 2) + (box.Width * 0.05), y = Math.Max(0, (side - box.Height) / 2) + (box.Height * 0.05);
            box = new Envelope(box.MinX - x, box.MinY - y, box.MaxX + x, box.MaxY + y);
        }

        Say(messages, "esriJobMessageTypeInformative", $"Elevation: {chosen.QualifiedName}.");
        return await WriteRasterAsync("elevationLayer", chosen.Folder, chosen.ServiceName, directory, cancellation, (box, ElevationCells)).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ results

    /// <summary>One result kept as the plan says, and its value; null when the task did not make it.</summary>
    private async Task<JsonNode?> KeepAsync(
        JobRecord job, HostedTask task, JsonObject plan, JsonObject output, JsonObject result, string directory, Caller caller,
        List<Func<Task>> withdraw, List<Action> finish, List<JsonObject> messages, CancellationToken cancellation)
    {
        string name = output["name"]!.GetValue<string>();
        string? kept = output["as"]?.GetValue<string>();

        string kind = output["kind"]!.GetValue<string>();

        // A few tasks write a table in one mode and an image in another under the same name (MultidimensionalPrincipalComponents
        // is one): what the run wrote decides, not what the catalogue expects most often.
        kind = kind switch
        {
            "raster" when result["rasters"]?[name] is null && result["layers"]?[name] is not null => "table",
            "layer" or "table" when result["layers"]?[name] is null && result["rasters"]?[name] is not null => "raster",
            _ => kind,
        };

        switch (kind)
        {
            case "layer" or "table":
                return result["layers"]?[name] is JsonObject layer
                    ? await KeepLayerAsync(job, task, output, name, kept, layer, directory, caller, withdraw, messages, cancellation).ConfigureAwait(false)
                    : null;

            case "raster":
                if (result["rasters"]?[name] is not JsonObject raster)
                {
                    return null;
                }

                PublishedCoverage image = plan["changes"] is JsonObject changes && output["as"] is null && name == task.Results[0].Name
                    ? await ChangeImageAsync(job, changes, name, raster, directory, caller, withdraw, finish, cancellation).ConfigureAwait(false)
                    : await KeepImageAsync(job, name, kept ?? OutputName(name, job), raster, directory, caller, withdraw, cancellation).ConfigureAwait(false);
                await SetClassesAsync(image, raster["classes"] as JsonArray, cancellation).ConfigureAwait(false);
                await PlaceAsync(job, output, image.ServiceId, null, cancellation).ConfigureAwait(false);
                string itemId = PortalEndpoints.CoverageItemId(image);

                // ADR-325 §5.12: the item the portal promised for this output, now standing for what was made.
                if (output["reservation"]?.GetValue<string>() is { } promised)
                {
                    RasterOutputReservations reservations = _services.GetRequiredService<RasterOutputReservations>();

                    if (reservations.Find(promised, job.Owner)?.Details is { } details)
                    {
                        await PortalEndpoints.ApplyDetailsAsync(details, image.ServiceName, _catalog, cancellation).ConfigureAwait(false);
                    }

                    reservations.Fulfil(promised, image.QualifiedName);
                    itemId = promised;
                }

                Say(messages, "esriJobMessageTypeInformative", $"{name}: the image service {image.QualifiedName}.");
                return new JsonObject { ["itemId"] = itemId, ["url"] = $"/rest/services/{image.QualifiedName}/ImageServer" };

            case "file":
                return result["files"]?[name] is JsonObject file
                    ? await KeepFileAsync(job, name, file, output["title"]?.GetValue<string>(), directory, caller, withdraw, cancellation).ConfigureAwait(false)
                    : null;

            case "routes":
                JsonObject items = [];

                foreach ((string key, JsonNode? made) in (result["files"] as JsonObject ?? [])
                    .Where(f => RouteFile().Match(f.Key) is { Success: true } m && m.Groups[1].Value == name))
                {
                    JsonObject held = await KeepFileAsync(
                        job, RouteFile().Replace(key, "$1_$2"), (JsonObject)made!, null, directory, caller, withdraw, cancellation).ConfigureAwait(false);
                    items[held["itemId"]!.GetValue<string>()] = new JsonObject
                    {
                        ["url"] = held["url"]!.DeepClone(), ["routeName"] = made!["routeName"]?.DeepClone(), ["title"] = made["title"]?.DeepClone(),
                    };
                }

                return items.Count == 0 ? null : new JsonObject { ["items"] = items };

            default:
                return result["outputs"]?[name]?.DeepClone();
        }
    }

    [GeneratedRegex(@"^([A-Za-z]+)\[(\d{1,4})\]$")]
    private static partial Regex RouteFile();

    /// <summary>A result put in the folder its name asked for, when the folder is still its owner's.</summary>
    private async Task PlaceAsync(JobRecord job, JsonObject output, Guid? service, string? document, CancellationToken cancellation)
    {
        IContentFolderStore folders = _services.GetRequiredService<IContentFolderStore>();

        if (Guid.TryParse(output["folder"]?.GetValue<string>(), out Guid folder)
            && await folders.FindAsync(folder, cancellation).ConfigureAwait(false) is { } held && held.Owner == job.Owner)
        {
            _ = service is { } id
                ? await folders.MoveServiceAsync(id, folder, cancellation).ConfigureAwait(false)
                : await folders.MoveDocumentAsync(document!, folder, cancellation).ConfigureAwait(false);
        }
    }

    private async Task<JsonNode?> KeepLayerAsync(
        JobRecord job, HostedTask task, JsonObject output, string name, string? kept, JsonObject made, string directory, Caller caller,
        List<Func<Task>> withdraw, List<JsonObject> messages, CancellationToken cancellation)
    {
        int count = made["count"]?.GetValue<int>() ?? 0;

        if (count == 0)
        {
            Say(messages, "esriJobMessageTypeWarning", $"{name}: nothing was found, so it was not made.");
            return null;
        }

        ImportedDataset dataset;

        await using (FileStream geojson = RunOutputs.Open(directory, name, ".geojson")
            ?? throw new InvalidOperationException($"{name} was not written."))
        {
            if (geojson.Length > LayerBytesLimit)
            {
                throw new InvalidOperationException(
                    $"{name} is {geojson.Length / (1024 * 1024):N0} MB of features; at most {LayerBytesLimit / (1024 * 1024)} MB are kept. Ask for fewer or simpler ones.");
            }

            using JsonDocument document = await JsonDocument.ParseAsync(geojson, cancellationToken: cancellation).ConfigureAwait(false);
            int srid = made["srid"]?.GetValue<int>() ?? 4326;

            if (!GeoJsonFeatures.TryRead(document.RootElement, ImportLimits.Default, out ImportedDataset? read, out string? bad, table: true))
            {
                throw new InvalidOperationException($"{name} could not be kept: {bad}");
            }

            if (!await _importer.KnowsSridAsync(srid, cancellation).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"The database does not know the reference {srid} the results were asked in.");
            }

            dataset = read! with { Srid = srid };
        }

        if (kept is null)
        {
            // ADR-222 condition 4's rule: no name, so the features are the answer and nothing is kept.
            if (count > AnalysisCollections.Limit)
            {
                throw new InvalidOperationException(
                    $"{name} holds {count:N0} features, more than the {AnalysisCollections.Limit:N0} returned without being saved. Give an outputName to keep it.");
            }

            ImportResult passing = await _importer.ImportAsync(dataset, OutputName(name, job), cancellation).ConfigureAwait(false);

            try
            {
                return AnalysisCollections.Write(
                    await _importer.ReadAnalysisAsync(passing.TableName, AnalysisCollections.Limit, cancellation).ConfigureAwait(false), dataset.GeometryType);
            }
            finally
            {
                await _importer.DropAsync(passing.SchemaName, passing.TableName, CancellationToken.None).ConfigureAwait(false);
            }
        }

        string? drawing = HostedDrawings.Of(task.Name, dataset);
        JsonObject value;

        if (output["over"]?.GetValue<string>() is { } over)
        {
            value = await OverwriteAsync(job, name, kept, Guid.Parse(over), dataset, drawing, caller, cancellation).ConfigureAwait(false);
        }
        else
        {
            value = (JsonObject)(await PublishAsync(job, name, kept, dataset, drawing, caller, withdraw, cancellation).ConfigureAwait(false))["value"]!.DeepClone();
            await PlaceAsync(
                job, output, (await _layers.FindServiceAsync("hosted", kept, cancellation).ConfigureAwait(false))!.Id, null, cancellation).ConfigureAwait(false);
        }

        Say(messages, "esriJobMessageTypeInformative", $"{name}: {count:N0} {(dataset.GeometryType is null ? "row(s)" : "feature(s)")} written.");
        return value;
    }

    /// <summary>A result in place of a layer's rows: the layer, its address, its sharing and its item stay, as ArcGIS keeps them.</summary>
    private async Task<JsonObject> OverwriteAsync(
        JobRecord job, string parameter, string output, Guid serviceId, ImportedDataset dataset, string? drawing, Caller caller, CancellationToken cancellation)
    {
        PublishedService service = await _layers.FindServiceAsync("hosted", output, cancellation).ConfigureAwait(false) is { } found
            && found.Id == serviceId && found.Layers.Count == 1
                ? found
                : throw new InvalidOperationException($"'{output}' was removed or replaced after the analysis was submitted.");
        PublishedLayer layer = service.Layers[0];

        if (dataset.GeometryType is null || Family(layer.GeometryType) != Family(dataset.GeometryType))
        {
            throw new InvalidOperationException($"'{output}' holds another kind of shape than this result, so the result is not written over it.");
        }

        ImportResult made = await _importer.ImportAsync(dataset, OutputName(parameter, job), cancellation).ConfigureAwait(false);

        try
        {
            await _importer.ReplaceWithAnalysisAsync(made.TableName, layer.Definition.TableName, cancellation).ConfigureAwait(false);
        }
        catch
        {
            await _importer.DropAsync(made.SchemaName, made.TableName, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (drawing is not null)
        {
            await _catalog.SetSymbologyAsync(layer.Id, drawing, cancellation).ConfigureAwait(false);
        }

        _contexts.Forget(layer);
        _services.GetRequiredService<Graticula.Tiles.ITileCache>().Purge(layer.Id);
        await _catalog.TouchServiceAsync(service.Id, cancellation).ConfigureAwait(false);
        await _catalog.MarkLayersChangedAsync([layer.Id, .. layer.ViewLayers], data: true, schema: true, cancellation).ConfigureAwait(false);
        await AuditAsync(job, caller, "layer.tool-output", service.QualifiedName, new { job = job.Id, parameter, overwritten = true }, cancellation)
            .ConfigureAwait(false);

        return new JsonObject
        {
            ["url"] = $"/rest/services/{service.QualifiedName}/FeatureServer/0",
            ["itemId"] = PortalEndpoints.ItemIdOf(service, "FeatureServer"),
            ["name"] = output,
        };
    }

    private static int Family(GeometryKind? kind) => kind switch
    {
        GeometryKind.Point or GeometryKind.MultiPoint => 1,
        GeometryKind.LineString or GeometryKind.MultiLineString => 2,
        GeometryKind.Polygon or GeometryKind.MultiPolygon => 3,
        _ => 0,
    };

    // ---------------------------------------------------------- images

    private async Task<PublishedCoverage> KeepImageAsync(
        JobRecord job, string name, string kept, JsonObject raster, string directory, Caller caller, List<Func<Task>> withdraw, CancellationToken cancellation)
    {
        PublishedCoverage? published;
        string? refusal;

        if (raster["slices"] is JsonArray)
        {
            (published, refusal) = await CoverageAdminEndpoints.PublishPicturesAsync(
                _services, await PicturesAsync(name, kept, raster, directory, cancellation).ConfigureAwait(false), kept, job.Owner, job.Id, caller.Name,
                caller.Address, cancellation).ConfigureAwait(false);
        }
        else
        {
            await using FileStream file = RunOutputs.Open(directory, name, ".tif") ?? throw new InvalidOperationException($"{name} was not written.");
            (published, refusal) = await CoverageAdminEndpoints.PublishProducedAsync(
                _services, file, name, kept, job.Owner, job.Id, cancellation, caller.Name, caller.Address).ConfigureAwait(false);
        }

        if (published is null)
        {
            throw new InvalidOperationException($"{name} was not kept: {refusal}");
        }

        withdraw.Add(() => CoverageAdminEndpoints.WithdrawPicturesAsync(_services, published));
        return published;
    }

    /// <summary>A result written over the image service the task was given.</summary>
    private async Task<PublishedCoverage> ChangeImageAsync(
        JobRecord job, JsonObject changes, string name, JsonObject raster, string directory, Caller caller, List<Func<Task>> withdraw, List<Action> finish,
        CancellationToken cancellation)
    {
        PublishedCoverage coverage = await ChangedAsync(changes, cancellation).ConfigureAwait(false);
        (CoverageAdminEndpoints.PictureChange? change, string? refusal) = await CoverageAdminEndpoints.ReplacePicturesAsync(
            _services, coverage, await PicturesAsync(name, coverage.ServiceName, raster, directory, cancellation).ConfigureAwait(false), job.Owner, job.Id,
            caller.Name, caller.Address, cancellation).ConfigureAwait(false);

        if (change is null)
        {
            throw new InvalidOperationException($"'{coverage.QualifiedName}' was left as it was: {refusal}");
        }

        withdraw.Add(change.Undo);
        finish.Add(change.Finish);
        return change.Coverage;
    }

    /// <summary>The service a task changes, still the one it was submitted for.</summary>
    private async Task<PublishedCoverage> ChangedAsync(JsonObject changes, CancellationToken cancellation) =>
        await CoverageAsync("the image service", changes, cancellation).ConfigureAwait(false) is { } coverage
        && coverage.ServiceId.ToString("N") == changes["id"]!.GetValue<string>()
            ? coverage
            : throw new InvalidOperationException("The image service was replaced after the run was submitted.");

    /// <summary>A raster result's images as files of the server's, each with what the task said of it.</summary>
    private async Task<List<CoverageAdminEndpoints.Picture>> PicturesAsync(
        string name, string titled, JsonObject raster, string directory, CancellationToken cancellation)
    {
        string kept = CoverageAdminEndpoints.ToolOutputsDirectory(_host);
        Directory.CreateDirectory(kept);
        JsonArray? slices = raster["slices"] as JsonArray;
        List<CoverageAdminEndpoints.Picture> pictures = [];
        bool whole = false;

        try
        {
            for (int n = 0; n < (slices?.Count ?? 1); n++)
            {
                JsonObject about = slices?[n] as JsonObject ?? [];
                // One slice is written under the result's own name, several under it and their numbers.
                await using FileStream from = (slices is null or { Count: 1 } ? RunOutputs.Open(directory, name, ".tif") : null)
                    ?? RunOutputs.Open(directory, string.Create(CultureInfo.InvariantCulture, $"{name}.{n}"), ".tif")
                    ?? throw new InvalidOperationException($"{name} was not written.");
                string path = Path.Combine(kept, $"{Guid.NewGuid():N}.tif");
                string? variable = about["variable"]?.GetValue<string>();
                pictures.Add(new CoverageAdminEndpoints.Picture(
                    path,
                    about["name"]?.GetValue<string>() ?? (slices is null ? titled + ".tif" : string.Create(CultureInfo.InvariantCulture, $"{variable ?? titled} {n + 1}")),
                    about["time"] is JsonValue time ? DateTimeOffset.FromUnixTimeMilliseconds((long)time.GetValue<double>()) : null,
                    variable,
                    about["dimensions"] is JsonObject { Count: > 0 } dimensions
                        ? dimensions.Where(d => d.Value is JsonValue v && v.TryGetValue(out double _)).ToDictionary(d => d.Key, d => d.Value!.GetValue<double>())
                        : null));
                await using FileStream to = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                await from.CopyToAsync(to, cancellation).ConfigureAwait(false);
            }

            whole = true;
            return pictures;
        }
        finally
        {
            if (!whole)
            {
                foreach (CoverageAdminEndpoints.Picture picture in pictures)
                {
                    File.Delete(picture.Path);
                }
            }
        }
    }

    /// <summary>What a result's values mean, kept as the service's classes.</summary>
    private async Task SetClassesAsync(PublishedCoverage image, JsonArray? classes, CancellationToken cancellation)
    {
        if (classes is not { Count: > 0 })
        {
            return;
        }

        await _coverages!.SetClassesAsync(image.Folder, image.ServiceName, [.. classes.OfType<JsonObject>().Take(256).Select(c => new CoverageClassEntry(
            c["value"]!.GetValue<double>(),
            c["name"]?.GetValue<string>() ?? c["value"]!.ToJsonString(),
            c["color"] switch
            {
                JsonArray { Count: >= 3 } rgb => "#" + string.Concat(rgb.Take(3).Select(v => Math.Clamp((int)v!.GetValue<double>(), 0, 255).ToString("x2", CultureInfo.InvariantCulture))),
                JsonValue hex when hex.TryGetValue(out string? text) && Hexadecimal().IsMatch(text) => text.ToLowerInvariant(),
                _ => null,
            }))], cancellation).ConfigureAwait(false);
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Hexadecimal();

    // ---------------------------------------------------------- files

    /// <summary>What a file a task made may be, by its ending: what this server keeps as an item, and nothing it would run.</summary>
    private static readonly string[] Endings = [".zip", ".pdf", ".json", ".dlpk", ".csv"];

    private async Task<JsonObject> KeepFileAsync(
        JobRecord job, string name, JsonObject made, string? titled, string directory, Caller caller, List<Func<Task>> withdraw, CancellationToken cancellation)
    {
        IDocumentStore documents = _services.GetRequiredService<IDocumentStore>();
        string ending = Path.GetExtension(made["file"]?.GetValue<string>() ?? string.Empty).ToLowerInvariant();
        string title = titled ?? made["title"]?.GetValue<string>() ?? name, type = made["type"]?.GetValue<string>() ?? string.Empty;

        await using FileStream file = (Endings.Contains(ending) ? RunOutputs.Open(directory, name, ending) : null)
            ?? throw new InvalidOperationException($"{name} was not written as a file this server keeps.");
        byte[] head = new byte[(int)Math.Min(4096, file.Length)];
        await file.ReadExactlyAsync(head, cancellation).ConfigureAwait(false);
        file.Position = 0;
        title = title.Length > 250 ? title[..250] : title;

        // A feature collection is written here and never uploaded, so it is a kind an export's file is, not one Recognise takes.
        string? why = null;

        if ((Documents.Exports.FirstOrDefault(k => k.ArcGisType == type && k.Extension == ending && ending == ".json")
                ?? Documents.Recognise(title + ending, head, out why, type)) is not { } kind || kind.ArcGisType != type)
        {
            throw new InvalidOperationException($"{name} could not be kept as an item: {why ?? $"it is not a {type}."}");
        }

        string fileName = Documents.CleanFileName(title + ending, kind);
        string? snippet = made["snippet"]?.GetValue<string>();
        Document item;

        if (file.Length <= _host.DocumentMaximumBytes)
        {
            byte[] content = new byte[file.Length];
            await file.ReadExactlyAsync(content, cancellation).ConfigureAwait(false);
            item = await documents.CreateAsync(title, snippet, job.Owner, SharingScope.Private, fileName, kind, content, cancellation).ConfigureAwait(false);
        }
        else if (Documents.IsDeepLearningPackage(kind) && file.Length <= _host.ScenePackageMaximumBytes)
        {
            (string recorded, string sha, long size) = await _services.GetRequiredService<ScenePackageFiles>().KeepAsync(file, cancellation).ConfigureAwait(false);
            item = await documents.CreateFileAsync(title, snippet, job.Owner, SharingScope.Private, fileName, kind, size, recorded, sha, cancellation).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException(
                $"{name} is {file.Length / (1024 * 1024):N0} MB; an item holds at most {_host.DocumentMaximumBytes / (1024 * 1024)} MB. Ask for less at once.");
        }

        withdraw.Add(async () => await documents.DeleteAsync(item.Id, CancellationToken.None).ConfigureAwait(false));

        if (made["tags"] is JsonArray { Count: > 0 } tags)
        {
            await documents.SetTagsAsync(item.Id, [.. tags.Select(t => t!.GetValue<string>())], cancellation).ConfigureAwait(false);
        }

        if (made["keywords"] is JsonArray { Count: > 0 } keywords)
        {
            await documents.SetLinkAsync(item.Id, null, [.. keywords.Select(k => k!.GetValue<string>())], cancellation).ConfigureAwait(false);
        }

        await AuditAsync(job, caller, "document.create", item.Id, new { title, kind = kind.Name, bytes = file.Length, job = job.Id }, cancellation).ConfigureAwait(false);
        return new JsonObject { ["itemId"] = item.Id, ["url"] = $"/sharing/rest/content/items/{item.Id}", ["title"] = title };
    }
}
