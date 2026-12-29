using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The analysis tasks the server does itself, with no process of its own — ADR-376 §5.9: they keep, order and describe the
/// images of an image service, or list the models others may run.
/// </summary>
internal sealed partial class ToolRunner
{
    private async Task<JsonObject> RunOwnAsync(
        JobRecord job, HostedTask task, JsonObject plan, string directory, Caller caller, List<JsonObject> messages, CancellationToken cancellation)
    {
        void Tell(string words) => Say(messages, "esriJobMessageTypeInformative", words);
        string? Sent(string name) => plan["parameters"]![name]?.GetValue<string>();
        string result = task.Results[0].Name;

        JsonObject Answer(JsonNode value) => new()
        {
            [result] = new JsonObject { ["paramName"] = result, ["dataType"] = "GPString", ["value"] = value },
        };
        JsonObject Image(PublishedCoverage coverage) => Answer(new JsonObject
        {
            ["itemId"] = PortalEndpoints.CoverageItemId(coverage), ["url"] = $"/rest/services/{coverage.QualifiedName}/ImageServer",
        });

        if (Sent("rasterType") is not null)
        {
            Tell("rasterType: every image is read as the image it is, so it has no effect here.");
        }

        PublishedCoverage? changed = plan["changes"] is JsonObject changes ? await ChangedAsync(changes, cancellation).ConfigureAwait(false) : null;

        switch (task.Name)
        {
            case "CreateImageCollection":
            {
                JsonObject output = plan["outputs"]![0]!.AsObject();
                string name = output["as"]?.GetValue<string>() ?? OutputName("collection", job);
                List<CoverageAdminEndpoints.Picture> pictures = await GatherAsync(
                    plan, CoverageAdminEndpoints.ToolOutputsDirectory(_host), cancellation).ConfigureAwait(false);
                (PublishedCoverage? made, string? why) = await CoverageAdminEndpoints.PublishPicturesAsync(
                    _services, pictures, name, job.Owner, job.Id, caller.Name, caller.Address, cancellation).ConfigureAwait(false);
                made = made ?? throw new InvalidOperationException(why);
                await PlaceAsync(job, output, made.ServiceId, null, cancellation).ConfigureAwait(false);
                Tell($"{pictures.Count:N0} images were kept in {made.QualifiedName}.");
                return Image(made);
            }

            case "AddImage":
            {
                List<CoverageAdminEndpoints.Picture> pictures = await GatherAsync(plan, CoverageAdminEndpoints.DirectoryOf(changed!), cancellation).ConfigureAwait(false);
                (CoverageAdminEndpoints.PictureChange? change, string? why) = await CoverageAdminEndpoints.AddPicturesAsync(
                    _services, changed!, pictures, job.Owner, job.Id, caller.Name, caller.Address, cancellation).ConfigureAwait(false);
                change = change ?? throw new InvalidOperationException(why);
                change.Finish();
                Tell($"{pictures.Count:N0} images were added to {changed!.QualifiedName}.");
                return Image(change.Coverage);
            }

            case "DeleteImage":
            {
                List<CatalogImage> images = await ImageServerEndpoints.CatalogAsync(changed!, _readers!, cancellation).ConfigureAwait(false);
                (HashSet<int>? kept, string? bad) = await ImageServerEndpoints.WhereAsync(ServerContext(), images, Sent("where"), cancellation).ConfigureAwait(false);

                if (bad is not null)
                {
                    throw new InvalidOperationException(bad);
                }

                Microsoft.AspNetCore.Http.DefaultHttpContext context = ServerContext();
                context.Features.Set(new RequestPrincipal(
                    new Graticula.Platform.Identity.Principal(job.Owner, Graticula.Platform.Identity.PrincipalKind.User, caller.Name ?? $"job {job.Id:N}", null, false),
                    null, Graticula.Platform.Identity.Authorization.Nothing));
                (IReadOnlyList<int> gone, string? why) = await CoverageAdminEndpoints.RemoveImagesAsync(
                    context, changed!, changed!.Folder, changed.ServiceName, kept ?? [.. images.Select(i => i.Id)], _coverages!, _readers!, _audit, cancellation)
                    .ConfigureAwait(false);

                if (why is not null)
                {
                    throw new InvalidOperationException(why);
                }

                Tell(gone.Count == 0 ? "No image fits the condition, so none was removed." : $"{gone.Count:N0} images were removed.");
                return Image(changed);
            }

            case "DeleteImageCollection":
            {
                (Guid? entry, string? why) = await _services.GetRequiredService<RecycleBinService>().RecycleCoverageAsync(
                    changed!.ServiceId, changed.QualifiedName, changed.Owner, job.Owner, CoverageAdminEndpoints.UploadedFilesOf(changed.Path), cancellation)
                    .ConfigureAwait(false);

                if (entry is null)
                {
                    throw new InvalidOperationException(why);
                }

                await AuditAsync(job, caller, "coverage.remove", changed.QualifiedName, new { recycled = entry, job = job.Id }, cancellation).ConfigureAwait(false);
                Tell($"{changed.QualifiedName} is in the recycle bin.");
                return Answer(true);
            }

            case "BuildOverview":
            {
                int built = await CoverageAdminEndpoints.BuildOverviewsAsync(_services, changed!, cancellation).ConfigureAwait(false);
                Tell(built == 0 ? "Every image already has its overviews." : $"Overviews were built for {built:N0} images.");
                return Image(changed!);
            }

            case "CalculateStatistics":
            {
                PublishedCoverage coverage = await CoverageAsync("imageCollection", plan["inputs"]!["imageCollection"]!.AsObject(), cancellation).ConfigureAwait(false);
                int band = 0;

                foreach ((double low, double high, double mean, double spread) in await ImageServerEndpoints.StatisticsAsync(coverage, _readers!, cancellation).ConfigureAwait(false))
                {
                    Tell(string.Create(CultureInfo.InvariantCulture,
                        $"Band {++band}: smallest {low:G7}, largest {high:G7}, mean {mean:G7}, standard deviation {spread:G7}."));
                }

                return Image(coverage);
            }

            case "CalculateImageServiceField":
                return Image(await CalculateFieldAsync(job, changed!, plan, directory, caller, messages, cancellation).ConfigureAwait(false));

            case "BuildMultidimensionalInfo":
                return Image(await DescribeSlicesAsync(job, changed!, Sent, caller, Tell, cancellation).ConfigureAwait(false));

            case "BuildMultidimensionalTranspose":
            {
                PublishedCoverage coverage = await CoverageAsync(
                    "inputMultidimensionalRaster", plan["inputs"]!["inputMultidimensionalRaster"]!.AsObject(), cancellation).ConfigureAwait(false);

                if (!ImageServerEndpoints.IsMultidimensional(coverage))
                {
                    throw new InvalidOperationException($"'{coverage.QualifiedName}' is not multidimensional.");
                }

                Tell("Slices are kept as images of their own here and a series is read from each, so there is no transpose to build or remove.");
                return Image(coverage);
            }

            case "ListDeepLearningModels":
                return Answer(plan["models"]!.DeepClone());

            case "InstallDeepLearningModel" or "UninstallDeepLearningModel":
            {
                bool install = task.Name == "InstallDeepLearningModel";
                string id = plan["inputs"]![install ? "modelPackage" : "modelItemId"]!["document"]!.GetValue<string>();
                Document item = await _services.GetRequiredService<IDocumentStore>().FindAsync(id, cancellation).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The model was removed after the run was submitted.");

                if (!Documents.IsDeepLearningPackage(item.Kind))
                {
                    throw new InvalidOperationException($"'{item.Title}' is not a deep learning package (.dlpk).");
                }

                List<string> models = await HostedTaskEndpoints.InstalledAsync(_services, cancellation).ConfigureAwait(false);
                models.RemoveAll(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));

                if (install)
                {
                    models.Add(id);
                }

                await _services.GetRequiredService<IServerSettingStore>()
                    .WriteAsync(HostedTaskEndpoints.Models, JsonSerializer.Serialize(models), job.Owner, cancellation).ConfigureAwait(false);
                await AuditAsync(job, caller, install ? "analysis.model-install" : "analysis.model-uninstall", id, new { title = item.Title, job = job.Id }, cancellation)
                    .ConfigureAwait(false);
                Tell(install ? $"'{item.Title}' is in the list of models, for everyone who may read it." : $"'{item.Title}' is out of the list; its item stays.");
                return Answer(true);
            }

            default:
                throw new InvalidOperationException($"'{task.Name}' is not a task this server runs.");
        }
    }

    /// <summary>Every image of the services listed as <c>inputRasters</c>, copied into <paramref name="directory"/>.</summary>
    private async Task<List<CoverageAdminEndpoints.Picture>> GatherAsync(JsonObject plan, string directory, CancellationToken cancellation)
    {
        List<CoverageAdminEndpoints.Picture> pictures = [];

        foreach ((string name, JsonNode? input) in plan["inputs"]!.AsObject().Where(i => i.Key.StartsWith("inputRasters[", StringComparison.Ordinal)))
        {
            (List<CoverageAdminEndpoints.Picture> copied, string? why) = await CoverageAdminEndpoints.CopyPicturesAsync(
                _services, await CoverageAsync(name, input!.AsObject(), cancellation).ConfigureAwait(false), directory, null, cancellation).ConfigureAwait(false);

            if (why is not null)
            {
                foreach (CoverageAdminEndpoints.Picture picture in pictures)
                {
                    File.Delete(picture.Path);
                }

                throw new InvalidOperationException(why);
            }

            pictures.AddRange(copied);
        }

        return pictures;
    }

    /// <summary>The fields an image's record has that a person writes; the others are measured from the image.</summary>
    private static readonly string[] Writable = ["Name", "AcquisitionDate", "ZOrder", "Variable"];

    /// <summary>A field of the images' records calculated: in SQL by the database, or in Arcade by the task's process.</summary>
    private async Task<PublishedCoverage> CalculateFieldAsync(
        JobRecord job, PublishedCoverage coverage, JsonObject plan, string directory, Caller caller, List<JsonObject> messages, CancellationToken cancellation)
    {
        JsonObject parameters = plan["parameters"]!.AsObject();
        string asked = parameters["field"]!.GetValue<string>().Trim().Trim('"');
        string field = Writable.FirstOrDefault(w => string.Equals(w, asked, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"An image's record has no field '{asked}' to write; it has {string.Join(", ", Writable)}.");
        string expression = parameters["expression"]!.GetValue<string>();

        try
        {
            // ArcGIS sends {"value": …} or {"sqlExpression": …}; the expression itself is taken too.
            if (JsonNode.Parse(expression) is { } sent)
            {
                expression = sent is JsonObject o
                    ? o["sqlExpression"]?.GetValue<string>() ?? o["expression"]?.GetValue<string>()
                        ?? (o["value"] is JsonValue v ? v.TryGetValue(out string? words) ? $"'{words.Replace("'", "''", StringComparison.Ordinal)}'" : v.ToJsonString()
                            : throw new InvalidOperationException("expression is {\"sqlExpression\": …}, {\"value\": …} or the expression itself."))
                    : sent is JsonValue one && one.TryGetValue(out string? bare) ? bare : expression;
            }
        }
        catch (JsonException)
        {
            // The expression itself.
        }

        List<CatalogImage> images = await ImageServerEndpoints.CatalogAsync(coverage, _readers!, cancellation).ConfigureAwait(false);
        Dictionary<int, object?>? values;

        if (string.Equals(parameters["expressionType"]?.GetValue<string>(), "ARCADE", StringComparison.OrdinalIgnoreCase))
        {
            if (_settings.Refusal is { } cannot)
            {
                throw new InvalidOperationException(cannot);
            }

            await File.WriteAllTextAsync(Path.Combine(directory, "inputs", "rows.json"), ImageServerEndpoints.RowsOf(images).ToJsonString(), cancellation).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(directory, "run.json"), new JsonObject
            {
                ["mode"] = "hosted",
                ["service"] = "raster",
                ["task"] = "CalculateImageServiceField",
                ["parameters"] = new JsonObject { ["expression"] = expression },
                ["inputs"] = new JsonObject { ["rows"] = "inputs/rows.json" },
                ["wanted"] = new JsonArray(),
                ["context"] = new JsonObject(),
                ["limits"] = ToolSandbox.Limits(_settings),
            }.ToJsonString(), cancellation).ConfigureAwait(false);
            (JsonObject answered, _) = await RunFencedAsync(directory, messages, cancellation).ConfigureAwait(false);
            values = (answered["outputs"]?["values"] as JsonArray ?? []).Select((v, i) => (images[i].Id, Value: v is JsonValue one
                    ? one.TryGetValue(out double number) ? number : one.TryGetValue(out string? words) ? words : (object?)one.ToString()
                    : null))
                .ToDictionary(v => v.Id, v => v.Value);
        }
        else
        {
            (values, string? why) = await ImageServerEndpoints.CalculateAsync(_services, images, expression, cancellation).ConfigureAwait(false);
            values = values ?? throw new InvalidOperationException(why);
        }

        List<CatalogImage> written = [.. images.Select(i => Written(i, field, values.GetValueOrDefault(i.Id)))];
        RefuseTwins(written);
        await CoverageAdminEndpoints.SetPicturesAsync(_services, coverage, written, job.Owner, job.Id, caller.Name, caller.Address, cancellation).ConfigureAwait(false);
        Say(messages, "esriJobMessageTypeInformative", $"{field} was written for {written.Count:N0} images.");
        return coverage;
    }

    private static CatalogImage Written(CatalogImage image, string field, object? value)
    {
        string? text = value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();
        InvalidOperationException Bad(string what) => new($"'{text}' for the image '{image.Name}' is not {what}, so nothing was written.");

        return field switch
        {
            "Name" => text is { Length: > 0 and <= 200 } ? image with { Name = text } : throw Bad("a name of 1 to 200 characters"),
            "Variable" => text is null or { Length: <= 100 } ? image with { Variable = string.IsNullOrEmpty(text) ? null : text } : throw Bad("a variable's name of up to 100 characters"),
            "ZOrder" => image with
            {
                ZOrder = text is null ? null : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double z) && z == Math.Truncate(z) && Math.Abs(z) <= int.MaxValue
                    ? (int)z : throw Bad("a whole number"),
            },
            _ => image with
            {
                Acquired = value switch
                {
                    null => null,
                    DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
                    DateTimeOffset at => at,
                    // Milliseconds, as every date of this server is a number.
                    double or long or int or decimal => DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(value, CultureInfo.InvariantCulture)),
                    _ => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset read)
                        ? read : throw Bad("a date"),
                },
            },
        };
    }

    /// <summary>Two slices of one variable at one place could not be told apart.</summary>
    private static void RefuseTwins(IEnumerable<CatalogImage> images)
    {
        if (images.Where(i => i.Variable is not null)
            .GroupBy(i => (i.Variable, i.Acquired, string.Join(";", (i.Dimensions ?? new Dictionary<string, double>()).OrderBy(d => d.Key, StringComparer.Ordinal)
                .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Key}={d.Value:R}")))))
            .FirstOrDefault(g => g.Count() > 1) is { } twins)
        {
            throw new InvalidOperationException(
                $"{twins.Count()} images would be the same slice of '{twins.Key.Variable}' ({string.Join(", ", twins.Take(3).Select(t => t.Name))}), so nothing was written.");
        }
    }

    /// <summary>The fields an image's place in time or depth may be read from.</summary>
    private static readonly string[] Placing = ["AcquisitionDate", "ZOrder"];

    /// <summary>Build Multidimensional Info: each image a variable's slice at its date or its order, or none of that any more.</summary>
    private async Task<PublishedCoverage> DescribeSlicesAsync(
        JobRecord job, PublishedCoverage coverage, Func<string, string?> sent, Caller caller, Action<string> tell, CancellationToken cancellation)
    {
        List<CatalogImage> images = await ImageServerEndpoints.CatalogAsync(coverage, _readers!, cancellation).ConfigureAwait(false);

        if (string.Equals(sent("deleteMultidimensionalInfo"), "true", StringComparison.OrdinalIgnoreCase))
        {
            await CoverageAdminEndpoints.SetPicturesAsync(
                _services, coverage, [.. images.Select(i => i with { Variable = null, Dimensions = null })], job.Owner, job.Id, caller.Name, caller.Address, cancellation)
                .ConfigureAwait(false);
            tell($"{coverage.QualifiedName} is no longer multidimensional; its images are as they were.");
            return coverage;
        }

        // Each as {"name": …} or as its name, with a description and a unit this server's records have no place for.
        static List<string> Named(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            JsonNode? node;

            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                node = new JsonArray([.. text.Split(';', ',').Select(t => (JsonNode)t.Trim())]);
            }

            return [.. (node is JsonArray many ? many : [node?.DeepClone()]).Select(n => n switch
            {
                JsonObject o => (o["name"] ?? o["Name"])?.GetValue<string>(),
                JsonArray { Count: > 0 } row => row[0]?.ToString(),
                JsonValue v => v.ToString(),
                _ => null,
            }).OfType<string>().Where(n => n.Length > 0)];
        }

        string? variable = sent("variableField")?.Trim().Trim('"');

        if (variable is { Length: > 0 } && variable.ToUpperInvariant() is not ("NAME" or "VARIABLE"))
        {
            throw new InvalidOperationException($"variableField is Name or Variable, the fields of an image's record that hold words; '{variable}' was sent.");
        }

        List<string> dimensions = Named(sent("dimensionFields"));

        if (dimensions.FirstOrDefault(d => !Placing.Contains(d, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new InvalidOperationException($"dimensionFields are {string.Join(" and ", Placing)}, the fields that place an image; '{unknown}' was sent.");
        }

        bool dated = dimensions.Count == 0 || dimensions.Contains("AcquisitionDate", StringComparer.OrdinalIgnoreCase);
        bool ordered = dimensions.Contains("ZOrder", StringComparer.OrdinalIgnoreCase);

        if (dated && images.FirstOrDefault(i => i.Acquired is null) is { } undated)
        {
            throw new InvalidOperationException($"'{undated.Name}' has no AcquisitionDate; say when each image was taken first, or give ZOrder as the dimension.");
        }

        if (ordered && images.FirstOrDefault(i => i.ZOrder is null) is { } unordered)
        {
            throw new InvalidOperationException($"'{unordered.Name}' has no ZOrder; CalculateImageServiceField writes it.");
        }

        string named = Named(sent("variableInfo")).FirstOrDefault() ?? coverage.ServiceName;
        List<CatalogImage> slices = [.. images.Select(i => i with
        {
            Variable = variable is not { Length: > 0 } ? named
                : variable.Equals("Name", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(i.Name) : i.Variable ?? named,
            Acquired = dated ? i.Acquired : null,
            Dimensions = ordered ? new Dictionary<string, double> { ["ZOrder"] = i.ZOrder!.Value } : null,
        })];
        RefuseTwins(slices);
        await CoverageAdminEndpoints.SetPicturesAsync(_services, coverage, slices, job.Owner, job.Id, caller.Name, caller.Address, cancellation).ConfigureAwait(false);
        tell($"{coverage.QualifiedName} has {slices.Select(s => s.Variable).Distinct().Count():N0} variable(s) in {slices.Count:N0} slices.");
        return coverage;
    }
}
