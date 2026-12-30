using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The door of the analysis tasks the server offers itself — ADR-376: what each is described as at both GPServers, and a
/// submission checked, resolved and queued for <see cref="ToolRunner"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>What a caller names is resolved here, as them.</b> Every layer, image and item is found and its sharing asked while the
/// request is theirs; the run is given ids, reads nothing else, and is refused if one of them is gone by then.
/// </para>
/// <para>
/// <b>What a value means is the task's to say.</b> Numbers, words and conditions go to the task as they were sent, and its
/// refusals are the job's messages; only what decides access, names or size is checked at the door.
/// </para>
/// </remarks>
internal static partial class HostedTaskEndpoints
{
    /// <summary>The most of one member's runs of these tasks waiting or running: they share one runner (INFERRED).</summary>
    internal const int UnfinishedLimit = 5;

    /// <summary>The most features one input may hold.</summary>
    internal const int FeatureLimit = 200_000;

    /// <summary>The tasks that change the image service they name instead of making one, and the parameter that names it.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Changes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["MosaicImage"] = "targetRaster",
        ["DefineNodata"] = "inputRaster",
        ["ManageMultidimensionalRaster"] = "targetMultidimensionalRaster",
        ["ComputeColorCorrection"] = "imageCollection",
        ["AddImage"] = "imageCollection",
        ["DeleteImage"] = "imageCollection",
        ["DeleteImageCollection"] = "imageCollection",
        ["BuildOverview"] = "imageCollection",
        ["CalculateImageServiceField"] = "imageCollection",
        ["BuildMultidimensionalInfo"] = "imageCollection",
    };

    /// <summary>Whether these tasks can run here: the Python process they run in is there.</summary>
    internal static bool Runnable(IServiceProvider services) => services.GetRequiredService<ToolSettings>().Refusal is null;

    /// <summary>A service's tasks, as its document lists them: none where the process they run in is not installed.</summary>
    internal static IEnumerable<string> Listed(IServiceProvider services, string service) =>
        // Named here as the ArcGIS API for Python looks for it; a task is found whatever the case of its name.
        HostedTasks.Of(service).Where(t => t.Own || Runnable(services)).Select(t => t.Name.Replace("AccuracyForObject", "AccuracyforObject", StringComparison.Ordinal));

    /// <summary>A task's resource.</summary>
    internal static object Describe(HostedTask task) => new
    {
        name = task.Name,
        displayName = task.Label,
        description = task.Description,
        category = task.Category,
        helpUrl = string.Empty,
        executionType = "esriExecutionTypeAsynchronous",
        parameters = Parameters(task).Select(p => new
        {
            name = p.Name,
            dataType = p.DataType,
            displayName = p.DisplayName,
            description = p.Description,
            direction = p.Output ? "esriGPParameterDirectionOutput" : "esriGPParameterDirectionInput",
            defaultValue = p.DefaultValue,
            parameterType = p.Output ? "esriGPParameterTypeDerived" : p.Required ? "esriGPParameterTypeRequired" : "esriGPParameterTypeOptional",
            category = string.Empty,
            choiceList = p.ChoiceList,
        }).ToArray(),
    };

    /// <summary>
    /// A default in its parameter's own type. The ArcGIS API for Python writes a function for every task of a service from this document,
    /// the defaults as they stand: one <c>"true"</c> in a yes-or-no parameter, and none of the service's tools can be called.
    /// </summary>
    internal static object? DefaultOf(HostedParameter p) => (DataType(p.Type), p.Default) switch
    {
        (_, null) => null,
        ("GPBoolean", { } said) => said == "true",
        ("GPLong", { } said) => long.Parse(said, CultureInfo.InvariantCulture),
        ("GPDouble", { } said) => double.Parse(said, CultureInfo.InvariantCulture),
        (_, { } said) => said,
    };

    /// <summary>
    /// The words a parameter may be, as a client is told them: the API for Python compares some parameters with this list before it sends
    /// anything, and cannot go on without one.
    /// </summary>
    private static IReadOnlyList<string>? ChoicesOf(HostedParameter p) => p.Choices
        ?? (p.Type == "string" && p.As is null && p.Offers is { } offers
            ? [.. offers.Select(o => o.Value), .. p.Name == "percentileInterpolationType" ? ["AUTO_DETECT"] : Array.Empty<string>()] : null);

    /// <summary>What a task takes and answers, as a GP task lists it.</summary>
    private static IEnumerable<AnalysisEndpoints.Parameter> Parameters(HostedTask task)
    {
        foreach (HostedParameter p in task.Parameters)
        {
            yield return new AnalysisEndpoints.Parameter(p.Name, DataType(p.Type), p.Label ?? Words(p.Name), Meaning(p.Type), false, p.Required, DefaultOf(p), ChoicesOf(p));
        }

        foreach ((string also, string name) in HostedTasks.OthersOf(task))
        {
            yield return new AnalysisEndpoints.Parameter(
                also, "GPString", Words(also), name.Length > 0 ? $"Another name of {name}." : "Taken, and without effect here.", false, false);
        }

        foreach (string name in task.Results.Select(task.NamedBy).OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(n => task.Parameters.All(p => p.Name != n) && !task.Own))
        {
            yield return new AnalysisEndpoints.Parameter(
                name, "GPString", Words(name), "{\"serviceProperties\": {\"name\": \"<name>\"}}: what this result is kept as.", false, false);
        }

        if (!task.Own)
        {
            yield return new AnalysisEndpoints.Parameter(
                "context", "GPString", "Context",
                task.Service == "feature"
                    ? "{\"extent\": {…}, \"outSR\": {\"wkid\": …}}: only features overlapping the extent are used, and results are kept in outSR."
                    : "{\"extent\": {…}, \"outSR\": …, \"cellSize\": …, \"mask\": {…}, \"snapRaster\": {…}, \"resamplingMethod\": …}: where and how "
                        + "finely the result is computed.",
                false, false);
        }

        foreach (HostedResult r in task.Results)
        {
            yield return new AnalysisEndpoints.Parameter(r.Name, "GPString", Words(r.Name), Answer(r.Kind), true, false);
        }
    }

    private static string DataType(string type) => type switch
    {
        "number" => "GPDouble",
        "integer" => "GPLong",
        "boolean" => "GPBoolean",
        _ => "GPString",
    };

    private static string Meaning(string type) => type switch
    {
        "features" => "{\"url\": \"<a hosted layer of this server>\", \"filter\": …}, {\"itemId\": …} or a feature collection.",
        "featuresList" => "A list of layers: [{\"url\": …}, …].",
        "raster" => "{\"url\": \"…/ImageServer\"} or {\"itemId\": …}.",
        "rasters" => "Several images: {\"itemIds\": […]}, {\"urls\": […]} or [{\"url\": …}, …].",
        "rasterOrFeatures" => "An image service or a hosted layer: {\"url\": …} or {\"itemId\": …}.",
        "item" => "An item of this portal: {\"itemId\": …}.",
        "spectra" => "A Spectral Library item, {\"itemId\": …}, or the spectra themselves as JSON.",
        "field" => "A field's name.",
        "fields" => "Field names, as a list.",
        "distance" => "{\"distance\": …, \"units\": \"Meters\"}.",
        "json" => "JSON, as ArcGIS documents this parameter.",
        _ => string.Empty,
    };

    private static string Answer(string kind) => kind switch
    {
        "layer" => "The features: the new hosted layer's {\"itemId\", \"url\"}, or a feature collection where no name was given.",
        "table" => "The rows: the new hosted table's {\"itemId\", \"url\"}, or a feature collection where no name was given.",
        "raster" => "The image service: {\"itemId\", \"url\": \"…/ImageServer\"}.",
        "file" => "The new item: {\"itemId\", \"url\"}.",
        "routes" => "One route layer item for each route: {\"items\": {…}}.",
        _ => "The answer itself.",
    };

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|_")]
    private static partial Regex Joints();

    /// <summary>A parameter's name as words: <c>inputSurfaceRaster</c> as Input Surface Raster.</summary>
    private static string Words(string name)
    {
        string words = Joints().Replace(name, " ").Trim();
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>
    /// The tools Studio's forms ask the questions of — ADR-376 §5.11 — with why the ones that need Python cannot run here, when
    /// they cannot.
    /// </summary>
    internal static Task ListForStudioAsync(HttpContext context, CancellationToken cancellation) =>
        context.Response.WriteAsJsonAsync(
            new
            {
                Unavailable = context.RequestServices.GetRequiredService<ToolSettings>().Refusal,
                Changes = Changes.Keys,
                Tools = HostedTasks.All.Select(t => t with { Parameters = [.. t.Parameters.Where(p => !p.Hidden)] }),
            },
            Forms, cancellation);

    private static readonly JsonSerializerOptions Forms = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    // ------------------------------------------------------------------ submitting

    /// <summary>A run of a task, submitted: checked, queued and answered with its job.</summary>
    internal static async Task SubmitAsync(HttpContext context, HostedTask task, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        // Signed in, a refusal is HTTP 200 with the error in the body (D-523): a client given a 4xx asks again signed out.
        Task Refuse(int code, string message) => RasterAnalysisEndpoints.RefuseSignedInAsync(context, code, message);

        if (current.Principal.IsAnonymous)
        {
            await AnalysisEndpoints.RefuseAsync(context, 499, $"Sign in to run {task.Name}: its run and its results are yours.").ConfigureAwait(false);
            return;
        }

        if (!current.Authorization.Allows(Privilege.ContentPublishFeatures))
        {
            await Refuse(403, "Running an analysis makes hosted content, and your role may not publish it.").ConfigureAwait(false);
            return;
        }

        if (!task.Own && services.GetRequiredService<ToolSettings>().Refusal is { } cannot)
        {
            await Refuse(409, cannot).ConfigureAwait(false);
            return;
        }

        int unfinished = (await services.GetRequiredService<IJobStore>()
            .ListAsync(current.Principal.Id, all: false, unfinishedOnly: true, cancellation).ConfigureAwait(false))
            .Count(j => j.Kind == JobKind.Tool && j.Owner == current.Principal.Id && HostedTasks.All.Any(t => t.Name == j.Subject));

        if (unfinished >= UnfinishedLimit)
        {
            await Refuse(429, $"You have {unfinished} analyses waiting or running, and {UnfinishedLimit} is the most at once. Wait for one to "
                + "finish, or cancel one.").ConfigureAwait(false);
            return;
        }

        Func<string, string?> asked = await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false);
        (JsonObject? plan, string? why) = await new Planner(services, task, HostedTasks.ByEveryName(task, asked), current).PlanAsync(cancellation).ConfigureAwait(false);

        if (plan is null)
        {
            await Refuse(400, why!).ConfigureAwait(false);
            return;
        }

        // Who submitted it and from where, for what the run's results are audited as (D-325 (c)).
        plan["by"] = current.QualifiedName;
        plan["from"] = CallerAddress.Of(context)?.ToString();

        AnalysisRun run = await services.GetRequiredService<IAnalysisStore>()
            .CreateAsync(current.Principal.Id, task.Name, plan.ToJsonString(), cancellation, JobKind.Tool).ConfigureAwait(false);
        services.GetRequiredService<JobSignal>().Wake(JobKind.Tool);

        await AdminEndpoints.AuditAsync(
            context, services.GetRequiredService<IAuditLog>(), "analysis.submit", task.Name,
            AdminEndpoints.Detail(new { task = task.Name, service = task.Service, job = run.Job.Id }), succeeded: true, cancellation).ConfigureAwait(false);

        await AnalysisEndpoints.WriteAsync(context, new { jobId = AnalysisEndpoints.JobIdOf(run.Job.Id), jobStatus = "esriJobSubmitted" })
            .ConfigureAwait(false);
    }

    /// <summary>One submission as it is read: what it names, resolved as the caller; what it calls its results; the rest as sent.</summary>
    private sealed class Planner(IServiceProvider services, HostedTask task, Func<string, string?> asked, RequestPrincipal current)
    {
        private readonly PostgresLayerCatalog _layers = services.GetRequiredService<PostgresLayerCatalog>();
        private readonly ICoverageCatalog _coverages = services.GetRequiredService<ICoverageCatalog>();
        private readonly IDocumentStore _documents = services.GetRequiredService<IDocumentStore>();
        private readonly JsonObject _inputs = [];
        private IReadOnlyList<PublishedCoverage>? _all;
        private bool _bounded;

        /// <summary>What the caller asked could not be planned; the message is theirs to read.</summary>
        private sealed class Refusal(string message) : Exception(message);

        /// <summary>The plan, or why there is none.</summary>
        public async Task<(JsonObject? Plan, string? Why)> PlanAsync(CancellationToken cancellation)
        {
            try
            {
                return (await ReadAsync(cancellation).ConfigureAwait(false), null);
            }
            catch (Refusal refused)
            {
                return (null, refused.Message);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                // A value of another kind than its parameter's, somewhere in the JSON sent.
                return (null, $"A parameter could not be read: {e.Message}");
            }
        }

        private async Task<JsonObject> ReadAsync(CancellationToken cancellation)
        {
            JsonObject sent = [], values = [];
            JsonObject context = await ContextAsync(cancellation).ConfigureAwait(false);
            _bounded = context["extent"] is JsonObject;

            foreach (HostedParameter parameter in task.Parameters)
            {
                if (asked(parameter.Name) is not { } value || string.IsNullOrWhiteSpace(value))
                {
                    if (parameter.Required)
                    {
                        throw new Refusal($"{parameter.Name} is required.");
                    }

                    continue;
                }

                sent[parameter.Name] = value;
                await InputAsync(parameter, value.Trim(), cancellation).ConfigureAwait(false);

                // A feature collection is an input already and may be large; everything else the task may read as it was sent.
                if (!parameter.Type.StartsWith("features", StringComparison.Ordinal))
                {
                    values[parameter.Name] = value;
                }
            }

            string? changed = task.Service == "raster" ? Changes.GetValueOrDefault(task.Name) : null;

            // Written over whole, on its own grid: a part or another grid would lose the rest of it.
            if (changed is not null && Grid.FirstOrDefault(k => context[k] is not null) is { } gridded)
            {
                throw new Refusal($"{task.Name} changes an image service in place and keeps its extent, reference and cell size, so context's {gridded} is "
                    + "not used with it; leave it out.");
            }

            JsonObject? changes = changed is null ? null : await ChangedAsync(changed, cancellation).ConfigureAwait(false);
            (JsonArray outputs, JsonArray wanted) = await OutputsAsync(changes is not null, sent, values, cancellation).ConfigureAwait(false);

            JsonObject plan = new()
            {
                ["hosted"] = true,
                ["service"] = task.Service,
                ["task"] = task.Name,
                ["sent"] = sent,
                ["parameters"] = values,
                ["inputs"] = _inputs,
                ["context"] = context,
                ["outputs"] = outputs,
                ["wanted"] = wanted,
                ["changes"] = changes,
            };

            if (asked("context") is { } whole)
            {
                sent["context"] = whole;
            }

            // ADR-376 §5.6: who answers a question about travel is decided while the request is the caller's.
            if (task.Service == "feature")
            {
                (string? service, string? none) = await HostedTravel.ChosenAsync(services, current, cancellation).ConfigureAwait(false);
                plan["travel"] = new JsonObject { ["service"] = service, ["why"] = none };
            }

            // What only its own service may be asked: the models a list shows are those this caller may read, as they are now.
            if (task.Name == "ListDeepLearningModels")
            {
                JsonArray models = [];

                foreach (string id in await InstalledAsync(services, cancellation).ConfigureAwait(false))
                {
                    if (await _documents.FindAsync(id, cancellation).ConfigureAwait(false) is { } model
                        && LayerAccess.Evaluate(model.Sharing, model.Owner, current.Principal, current.Authorization, [.. model.SharedWith ?? []]).IsAllowed())
                    {
                        models.Add(new JsonObject { ["itemId"] = model.Id, ["title"] = model.Title, ["fileName"] = model.FileName });
                    }
                }

                plan["models"] = models;
            }

            foreach ((string of, string what) in (IEnumerable<(string, string)>)[("deleteRouteData", "routeData"), ("modelItemId", "modelItemId")])
            {
                // Removing the route data, or taking a model out of everybody's list, is its owner's or an administrator's.
                if (values[of] is not null && !string.Equals(values[of]!.GetValue<string>(), "false", StringComparison.OrdinalIgnoreCase)
                    && _inputs[what]?["document"]?.GetValue<string>() is { } held
                    && await _documents.FindAsync(held, cancellation).ConfigureAwait(false) is { } its
                    && !LayerAccess.MayManage(its.Owner, current.Principal, current.Authorization))
                {
                    throw new Refusal($"'{its.Title}' is not yours, so {of} is not done to it.");
                }
            }

            // ADR-376 §5.7: the elevation a terrain task of the feature service reads, when none is given.
            if (task.Parameters.Any(p => p.Name == "elevationLayer") && !_inputs.ContainsKey("elevationLayer"))
            {
                plan["elevation"] = new JsonArray([.. (await AllAsync(cancellation).ConfigureAwait(false))
                    .Where(c => c.Elevation && Readable(c))
                    .Select(c => (JsonNode)new JsonObject { ["coverage"] = c.ServiceName, ["folder"] = c.Folder })]);
            }

            return plan;
        }

        /// <summary>The context as the task reads it, its mask and snap raster made inputs of the run.</summary>
        private async Task<JsonObject> ContextAsync(CancellationToken cancellation)
        {
            JsonObject context = [];

            if (asked("context") is { } sent && !string.IsNullOrWhiteSpace(sent))
            {
                context = JsonNode.Parse(sent) switch
                {
                    null => [],
                    JsonObject o => (JsonObject)o.DeepClone(),
                    _ => throw new Refusal("context is a JSON object, such as {\"extent\": {…}}."),
                };
            }

            // The older way a reference is asked for.
            if (context["outSR"] is null && asked("env:outSR") is { } older && !string.IsNullOrWhiteSpace(older))
            {
                context["outSR"] = JsonNode.Parse(older);
            }

            foreach (string name in (string[])["mask", "snapRaster"])
            {
                if (context[name] is not { } node || node is JsonValue v && v.TryGetValue(out string? s) && string.IsNullOrWhiteSpace(s))
                {
                    continue;
                }

                HostedParameter parameter = new("context." + name, name == "mask" ? "rasterOrFeatures" : "raster");
                await InputAsync(parameter, node is JsonValue text && text.TryGetValue(out string? bare) ? bare : node.ToJsonString(), cancellation)
                    .ConfigureAwait(false);
            }

            (_, _, string? why) = AnalysisEndpoints.ContextOf(context.Count == 0 ? null : context.ToJsonString(), legacy: false);
            return why is null ? context : throw new Refusal(why);
        }

        // ---------------------------------------------------------- inputs

        private async Task InputAsync(HostedParameter parameter, string value, CancellationToken cancellation)
        {
            switch (parameter.Type)
            {
                case "features":
                    _inputs[parameter.Name] = await FeaturesAsync(parameter.Name, value, cancellation).ConfigureAwait(false);
                    break;

                case "featuresList":
                    int n = 0;

                    foreach (JsonNode? one in Items(value))
                    {
                        string name = $"{parameter.Name}[{n++}]";
                        _inputs[name] = await FeaturesAsync(name, Text(one), cancellation).ConfigureAwait(false);
                    }

                    break;

                case "raster":
                    _inputs[parameter.Name] = await RasterAsync(parameter.Name, value, cancellation).ConfigureAwait(false);
                    break;

                case "rasters":
                    int i = 0;

                    foreach (JsonObject one in await ManyAsync(parameter.Name, value, cancellation).ConfigureAwait(false))
                    {
                        string name = $"{parameter.Name}[{i++}]";
                        _inputs[name] = await RasterAsync(name, one.ToJsonString(), cancellation).ConfigureAwait(false);
                    }

                    if (i == 0)
                    {
                        throw new Refusal($"{parameter.Name} names no image.");
                    }

                    break;

                case "rasterOrFeatures":
                    JsonObject reference = ReferenceOf(value) ?? [];
                    PublishedCoverage? image = await CoverageAsync(reference, cancellation).ConfigureAwait(false);
                    _inputs[parameter.Name] = image is not null || Names(reference, "ImageServer")
                        ? await RasterAsync(parameter.Name, value, cancellation).ConfigureAwait(false)
                        : await FeaturesAsync(parameter.Name, value, cancellation).ConfigureAwait(false);
                    break;

                case "item" or "spectra" or "json":
                    await ItemAsync(parameter, value, cancellation).ConfigureAwait(false);
                    break;
            }
        }

        private static string Text(JsonNode? node) =>
            node is JsonValue v && v.TryGetValue(out string? s) ? s : node?.ToJsonString() ?? string.Empty;

        /// <summary>A list sent as JSON; one value alone is a list of one.</summary>
        private static JsonArray Items(string value)
        {
            JsonNode? node;

            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return [JsonValue.Create(value)];
            }

            return node is JsonArray many ? many : [node?.DeepClone()];
        }

        /// <summary>What a value names, as <c>{"url"}</c> or <c>{"itemId"}</c>: from an object, an address or an item id; null when it names nothing.</summary>
        private static JsonObject? ReferenceOf(string value)
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https" || value.StartsWith("/rest/", StringComparison.Ordinal))
            {
                return new JsonObject { ["url"] = value };
            }

            if (Guid.TryParseExact(value, "N", out _))
            {
                return new JsonObject { ["itemId"] = value };
            }

            JsonNode? node;

            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return null;
            }

            return node switch
            {
                JsonValue v when v.TryGetValue(out string? s) && s != value => ReferenceOf(s),

                // Generate Raster Collection's: {"DataSource": {…}, "WhereClause": …}.
                JsonObject o when o["DataSource"] is { } source => With(ReferenceOf(Text(source)), "where", o["WhereClause"]),
                JsonObject o when o["itemId"] is JsonArray { Count: 1 } one => new JsonObject { ["itemId"] = one[0]!.DeepClone() },
                JsonObject o when o["itemId"] is JsonValue id => With(With(new JsonObject { ["itemId"] = id.DeepClone() }, "layerId", o["layerId"]), "filter", o["filter"]),
                JsonObject o when o["url"] is JsonValue => (JsonObject)o.DeepClone(),
                JsonArray { Count: 1 } a => ReferenceOf(Text(a[0])),
                _ => null,
            };

            static JsonObject? With(JsonObject? o, string key, JsonNode? value)
            {
                if (o is not null && value is not null)
                {
                    o[key] = value.DeepClone();
                }

                return o;
            }
        }

        private static bool Names(JsonObject reference, string face) =>
            reference["url"]?.GetValue<string>().Split('?')[0].TrimEnd('/').EndsWith("/" + face, StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>The images a list names: item ids, addresses, or every image service in a folder of the caller's.</summary>
        private async Task<List<JsonObject>> ManyAsync(string name, string value, CancellationToken cancellation)
        {
            JsonNode? node = ReferenceOf(value);
            List<JsonObject> found = [];

            try
            {
                node ??= JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                throw new Refusal($"{name} lists image services: {{\"itemIds\": […]}} or {{\"urls\": […]}}.");
            }

            foreach (JsonNode? one in node is JsonArray many ? many : [node])
            {
                if (one is JsonObject o && o["folderId"] is JsonValue folder)
                {
                    if (!Guid.TryParse(folder.GetValue<string>(), out Guid id)
                        || await services.GetRequiredService<IContentFolderStore>().FindAsync(id, cancellation).ConfigureAwait(false) is not { } held
                        || held.Owner != current.Principal.Id)
                    {
                        throw new Refusal($"{name}: '{folder}' is not one of your folders.");
                    }

                    found.AddRange((await AllAsync(cancellation).ConfigureAwait(false)).Where(c => c.ContentFolder == id && Readable(c))
                        .Select(c => new JsonObject { ["itemId"] = PortalEndpoints.CoverageItemId(c) }));
                }
                else if (one is JsonObject lists && (lists["itemIds"] ?? lists["itemId"] ?? lists["urls"] ?? lists["url"]) is JsonArray listed)
                {
                    string key = lists.ContainsKey("itemIds") || lists.ContainsKey("itemId") ? "itemId" : "url";
                    found.AddRange(listed.Select(v => new JsonObject { [key] = v!.DeepClone() }));
                }
                else if (one is JsonObject uri && (uri["uri"] ?? uri["uris"]) is not null)
                {
                    throw new Refusal($"{name} names a file by its path. This server reads images it publishes: give an image service's url or itemId.");
                }
                else
                {
                    found.Add(ReferenceOf(Text(one)) ?? throw new Refusal($"{name} lists image services: {{\"itemIds\": […]}} or {{\"urls\": […]}}."));
                }
            }

            return found;
        }

        private async Task<IReadOnlyList<PublishedCoverage>> AllAsync(CancellationToken cancellation) =>
            _all ??= await _coverages.ListAsync(cancellation).ConfigureAwait(false);

        private bool Readable(PublishedCoverage coverage) =>
            LayerAccess.Evaluate(coverage.Sharing, coverage.Owner, current.Principal, current.Authorization, coverage.SharedWith).IsAllowed();

        private async Task<PublishedCoverage?> CoverageAsync(JsonObject reference, CancellationToken cancellation)
        {
            if (reference["url"] is null && reference["itemId"] is null)
            {
                return null;
            }

            (PublishedCoverage? found, _, _all) = await RasterAnalysisEndpoints.ReadableAsync(
                _coverages, reference, string.Empty, current, _all, cancellation).ConfigureAwait(false);
            return found;
        }

        private async Task<JsonObject> RasterAsync(string name, string value, CancellationToken cancellation)
        {
            JsonObject reference = ReferenceOf(value) ?? throw new Refusal(
                $"{name} is an image service of this server: {{\"url\": \"…/ImageServer\"}} or {{\"itemId\": …}}.");

            if (await CoverageAsync(reference, cancellation).ConfigureAwait(false) is not { } coverage)
            {
                throw new Refusal($"{name}: there is no image service '{reference["url"] ?? reference["itemId"]}' here that you may read.");
            }

            if (reference["renderingRule"] is JsonObject { Count: > 0 })
            {
                throw new Refusal($"{name}: a renderingRule is not applied to an input. Save what it draws with GenerateRaster and give that image service.");
            }

            bool several = Graticula.Raster.Tiff.VrtMosaicReader.IsMosaic(coverage.Path);

            // Image by image where the task works on each of them; else as the service draws them together.
            bool slices = (ImageServerEndpoints.IsMultidimensional(coverage) && reference["mosaicRule"] is null)
                || (several && (task.Name is "GenerateRasterCollection" or "ComputeColorCorrection" || task.Own
                    || (name == "inputRaster" && string.Equals(asked("processAllRasterItems"), "true", StringComparison.OrdinalIgnoreCase))));
            long cells = (long)coverage.Info.Width * coverage.Info.Height;
            bool over = !task.Own && !slices
                && (cells > ToolRunner.RasterCellLimit || cells * coverage.Info.Bands.Count > ToolRunner.RasterValueLimit);

            if (over && !_bounded)
            {
                throw new Refusal($"{name}: '{coverage.QualifiedName}' has {cells:N0} cells in {coverage.Info.Bands.Count} band(s); a run is given at most "
                    + $"{ToolRunner.RasterCellLimit:N0} cells and {ToolRunner.RasterValueLimit:N0} values. Give context an extent: "
                    + "{\"extent\": {\"xmin\": …}}.");
            }

            return new JsonObject
            {
                ["coverage"] = coverage.ServiceName,
                ["folder"] = coverage.Folder,
                ["slices"] = slices,
                ["part"] = over,
                ["where"] = reference["where"]?.DeepClone(),
                ["rule"] = reference["mosaicRule"] is { } rule ? Text(rule) : null,
            };
        }

        private async Task<JsonObject> FeaturesAsync(string name, string value, CancellationToken cancellation)
        {
            // An item id is a hosted feature layer's: its first layer, unless the reference says which.
            if (ReferenceOf(value) is { } reference && reference["url"] is null && reference["itemId"]?.GetValue<string>() is { } id)
            {
                PublishedService? service = (await _layers.ListServicesAsync(cancellation).ConfigureAwait(false)).FirstOrDefault(
                    s => string.Equals(PortalEndpoints.ItemIdOf(s, "FeatureServer"), id, StringComparison.OrdinalIgnoreCase));
                int index = reference["layerId"]?.GetValue<int>() ?? (service is { Layers.Count: > 0 } ? service.Layers[0].LayerIndex : 0);
                value = new JsonObject
                {
                    ["url"] = service is null ? $"/rest/services/{id}/FeatureServer/0" : $"/rest/services/{service.QualifiedName}/FeatureServer/{index}",
                    ["filter"] = reference["filter"]?.DeepClone(),
                }.ToJsonString();
            }

            (PublishedLayer? layer, string? filter, string? why, JsonObject? collection, _) =
                await AnalysisEndpoints.InputLayerAsync(name, value, current, _layers, cancellation).ConfigureAwait(false);

            // ADR-106, ADR-376 §5.12 f: a file of the rows is an export, whichever door makes it.
            if (layer is not null && collection is null && task.Name == "ExtractData" && (layer.IsPerReader || !FeatureExportEndpoints.MayExport(layer, current)))
            {
                throw new Refusal(layer.IsPerReader
                    ? $"{name}: '{layer.Definition.Name}' shows each reader their own rows, so it is not exported. Give the layer it is a view of."
                    : $"{name}: '{layer.Definition.Name}' may not be exported by you; its owner can allow it in the item's settings.");
            }

            return layer is null ? throw new Refusal(why!.StartsWith(name, StringComparison.Ordinal) ? why : $"{name}: {why}")
                : new JsonObject
                {
                    ["layer"] = collection is null ? layer.Id.ToString() : null,
                    ["collection"] = collection?.DeepClone(),
                    ["filter"] = filter,
                };
        }

        /// <summary>
        /// An item a parameter names — a model, spectra, training data, a definition kept as a file, a factor's table — handed
        /// to the run as a file; a value that names none is the thing itself, and the task reads it.
        /// </summary>
        private async Task ItemAsync(HostedParameter parameter, string value, CancellationToken cancellation)
        {
            bool factor = value.StartsWith("TABLE", StringComparison.OrdinalIgnoreCase) && parameter.Type == "json";
            string named = factor ? value[5..].Trim() : value;

            // A parameter of JSON may well hold a "url" of its own meaning; only an object that is a reference and nothing else is one.
            if (parameter.Type == "json" && !factor && !(named.StartsWith('{') && JsonNode.Parse(named) is JsonObject { Count: 1 } only
                && (only.ContainsKey("itemId") || only.ContainsKey("url"))))
            {
                return;
            }

            if (ReferenceOf(named) is not { } reference)
            {
                if (factor)
                {
                    throw new Refusal($"{parameter.Name}: TABLE is followed by a CSV item, {{\"itemId\": …}}.");
                }

                return;
            }

            string? id = reference["itemId"]?.GetValue<string>();

            if (id is null && reference["url"]?.GetValue<string>() is { } url)
            {
                if (parameter.Type == "spectra" && Names(reference, "ImageServer"))
                {
                    _inputs[parameter.Name] = await RasterAsync(parameter.Name, named, cancellation).ConfigureAwait(false);
                    return;
                }

                id = ItemAddress().Match(url) is { Success: true } match ? match.Groups[1].Value
                    : throw new Refusal($"{parameter.Name}: '{url}' is not an item of this portal; give {{\"itemId\": …}}.");
            }

            if (await _documents.FindAsync(id!, cancellation).ConfigureAwait(false) is { } document
                && LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, [.. document.SharedWith ?? []]).IsAllowed())
            {
                _inputs[parameter.Name] = new JsonObject { ["document"] = document.Id };
                return;
            }

            if (parameter.Type == "spectra" && await CoverageAsync(reference, cancellation).ConfigureAwait(false) is not null)
            {
                _inputs[parameter.Name] = await RasterAsync(parameter.Name, named, cancellation).ConfigureAwait(false);
                return;
            }

            throw new Refusal($"{parameter.Name}: there is no item '{id}' here that you may read.");
        }

        // ---------------------------------------------------------- results

        /// <summary>The image service a task changes, when the caller may change it.</summary>
        private async Task<JsonObject?> ChangedAsync(string parameter, CancellationToken cancellation)
        {
            if (_inputs[parameter] is not JsonObject named)
            {
                throw new Refusal($"{parameter} is required.");
            }

            PublishedCoverage coverage = (await _coverages.FindAsync(named["folder"]?.GetValue<string>(), named["coverage"]!.GetValue<string>(), cancellation)
                .ConfigureAwait(false))!;

            if (!LayerAccess.MayManage(coverage.Owner, current.Principal, current.Authorization))
            {
                throw new Refusal($"{task.Name} changes the image service it is given, and '{coverage.QualifiedName}' is not yours.");
            }

            if (!CoverageAdminEndpoints.Uploaded(services.GetRequiredService<HostSettings>(), coverage.Path))
            {
                throw new Refusal($"'{coverage.QualifiedName}' was registered from files on this server, which are its administrator's; {task.Name} changes "
                    + "only an image service whose images this server keeps.");
            }

            // These two write one image: laid over a service of several, it would take the place of them all.
            if (task.Name is "DefineNodata" or "MosaicImage" && Graticula.Raster.Tiff.VrtMosaicReader.IsMosaic(coverage.Path))
            {
                throw new Refusal($"'{coverage.QualifiedName}' keeps several images of its own, and {task.Name} would leave one in their place."
                    + (task.Name == "MosaicImage" ? " AddImage adds images to it." : " Run it on each image, or on a copy made with GenerateRaster."));
            }

            return new JsonObject { ["coverage"] = coverage.ServiceName, ["folder"] = coverage.Folder, ["id"] = coverage.ServiceId.ToString("N") };
        }

        /// <summary>
        /// What each result is kept as, and the names the caller gave — an optional result is computed only where its own
        /// name parameter was sent.
        /// </summary>
        private async Task<(JsonArray Outputs, JsonArray Wanted)> OutputsAsync(
            bool changes, JsonObject sent, JsonObject values, CancellationToken cancellation)
        {
            JsonArray outputs = [], wanted = [];
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
            string? lead = null;

            foreach (HostedResult result in task.Results)
            {
                string? parameter = task.NamedBy(result);
                string? given = parameter is null ? null : asked(parameter);
                JsonObject output = new() { ["name"] = result.Name, ["kind"] = result.Kind };

                if (!string.IsNullOrWhiteSpace(given))
                {
                    sent[parameter!] = given;
                    values[parameter!] = given;
                    wanted.Add(parameter);
                }

                if (!(changes && result.Kind == "raster") && result.Kind is "layer" or "table" or "raster" && !string.IsNullOrWhiteSpace(given))
                {
                    await NamedAsync(result, given, output, cancellation).ConfigureAwait(false);
                }
                else if (result.Kind is "layer" or "table" or "raster" && result != task.Results[0] && lead is not null && result.From is null)
                {
                    // A second result with no name of its own takes the first's, and its own word after it.
                    output["as"] = await FreeAsync(lead, result.Name, cancellation).ConfigureAwait(false);
                }
                else if (result.Kind is "file" or "routes" && Title(given ?? asked("outputName")) is { } title)
                {
                    output["title"] = title;
                }

                if (output["as"]?.GetValue<string>() is { } name)
                {
                    lead ??= name;

                    if (!taken.Add(name))
                    {
                        throw new Refusal($"Two of the results are both named '{name}'; give each its own name.");
                    }
                }

                outputs.Add(output);
            }

            return (outputs, wanted);
        }

        private async Task NamedAsync(HostedResult result, string given, JsonObject output, CancellationToken cancellation)
        {
            (string? name, Guid? folder, string? reservation, string? why) =
                await RasterAnalysisEndpoints.OutputAsync(services, given, current, cancellation, task.Name, result.Kind != "raster").ConfigureAwait(false);

            if (result.Kind != "raster")
            {
                // An existing layer of the caller's, written over (ADR-222 condition 6's rule); else a name nothing has.
                if (AnalysisEndpoints.Overwrites(given) is { } over)
                {
                    (PublishedService? service, string? cannot) = await AnalysisEndpoints.OverwrittenAsync(over, current, _layers, cancellation)
                        .ConfigureAwait(false);
                    output["as"] = service?.Name ?? throw new Refusal(cannot!);
                    output["over"] = service.Id.ToString("N");
                    return;
                }

                if (why is null)
                {
                    (name, why) = await AnalysisEndpoints.OutputNameAsync(given, services.GetRequiredService<IAdminCatalog>(), _layers, cancellation, current)
                        .ConfigureAwait(false);
                }
            }
            else if (why is null && await _layers.FindServiceAsync("hosted", name!, cancellation).ConfigureAwait(false) is not null)
            {
                why = $"A layer named '{name}' already exists. Choose another output name.";
            }

            output["as"] = why is null ? name : throw new Refusal(result.From is null ? why : $"{result.From}: {why}");
            output["folder"] = folder?.ToString("N");
            output["reservation"] = reservation;
        }

        private async Task<string> FreeAsync(string lead, string result, CancellationToken cancellation)
        {
            string tail = "_" + result;
            string name = (lead.Length + tail.Length > 40 ? lead[..Math.Max(1, 40 - tail.Length)] : lead) + tail;
            name = name.Length > 40 ? name[..40] : name;

            return await _layers.FindServiceAsync("hosted", name, cancellation).ConfigureAwait(false) is null
                    && !await HostedDataEndpoints.NameTakenAsync(services.GetRequiredService<IAdminCatalog>(), name, cancellation).ConfigureAwait(false)
                ? name
                : throw new Refusal($"'{name}', which {result} would be kept as, already exists. Choose another output name.");
        }

        /// <summary>A file result's title, out of the name sent for it: bare, or an object's title or name.</summary>
        private static string? Title(string? sent)
        {
            if (string.IsNullOrWhiteSpace(sent))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(sent) switch
                {
                    JsonObject o => (o["title"] ?? o["name"] ?? o["itemProperties"]?["title"] ?? o["serviceProperties"]?["name"])?.GetValue<string>(),
                    JsonValue v => v.ToString(),
                    _ => null,
                };
            }
            catch (JsonException)
            {
                return sent.Trim();
            }
        }
    }

    /// <summary>The server setting that lists the installed models: their item ids.</summary>
    internal const string Models = "analysis.deepLearningModels";

    /// <summary>The installed models' item ids.</summary>
    internal static async Task<List<string>> InstalledAsync(IServiceProvider services, CancellationToken cancellation) =>
        (await services.GetRequiredService<IServerSettingStore>().ReadAsync(Models, cancellation).ConfigureAwait(false))?.Value is { Length: > 0 } kept
            ? JsonSerializer.Deserialize<List<string>>(kept)! : [];

    /// <summary>What of a context sets a result's grid.</summary>
    private static readonly string[] Grid = ["extent", "outSR", "outputSpatialReference", "cellSize"];

    [GeneratedRegex("/content/(?:users/.+/)?items/([0-9a-f]{32})", RegexOptions.IgnoreCase)]
    private static partial Regex ItemAddress();
}
