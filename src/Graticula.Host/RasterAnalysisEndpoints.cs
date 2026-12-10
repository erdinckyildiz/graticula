using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The Raster Analysis service — ADR-325: a GPServer at the address ArcGIS Enterprise's portal names as its
/// <c>helperServices.rasterAnalytics</c>, whose one task, <c>GenerateRaster</c>, runs a raster function chain over image
/// services and writes its result as a new hosted image service.
/// </summary>
/// <remarks>
/// <para>
/// <b>The Spatial Analysis Service's job model, not a second one</b> (ADR-325 §5.5). A submission is a run of task
/// <c>GenerateRaster</c> in <see cref="IAnalysisStore"/>, a job of kind <c>analysis.run</c>; the job, its results, its
/// inputs and its cancel are <see cref="AnalysisEndpoints"/>' own answers, and <see cref="AnalysisRunner"/> hands the run
/// to <see cref="RasterAnalysisRunner"/>.
/// </para>
/// <para>
/// <b>Everything the caller can be told now is checked now</b>: the chain parsed and fitted to each input's bands, every
/// input readable, the name free, the size within the ceiling. The run reads only what this wrote.
/// </para>
/// </remarks>
internal static class RasterAnalysisEndpoints
{
    /// <summary>Where the service is, under <c>/rest/services</c>.</summary>
    public const string ServicePath = "/rest/services/System/RasterAnalysisTools/GPServer";

    /// <summary>The one task.</summary>
    public const string Task = "GenerateRaster";

    /// <summary>Its result parameter, as Esri's page names it.</summary>
    public const string Result = "outRaster";

    /// <summary>The most cells a result, or an input, may have — ADR-325 §5.8.</summary>
    public const long CellLimit = 250_000_000;

    /// <summary>The most unfinished runs one member may have — ADR-325 §5.8.</summary>
    public const int UnfinishedLimit = 2;

    /// <summary>The parameters the task takes, as Esri documents them.</summary>
    private static readonly AnalysisEndpoints.Parameter[] Parameters =
    [
        new("rasterFunction", "GPString", "Raster Function",
            "A raster function's name, such as Slope, or a raster function object, possibly a chain: "
            + "{\"rasterFunction\": \"Remap\", \"rasterFunctionArguments\": {\"Raster\": {\"rasterFunction\": \"Slope\", …}, …}}.",
            false, true),
        new("functionArguments", "GPString", "Function Arguments",
            "With a function's name, its arguments, Raster naming its input as {\"url\": \"…/ImageServer\"} or {\"itemId\": …}; "
            + "with a function object, the input \"$$\" stands for, as {\"Raster\": …}.", false, false),
        new("outputName", "GPString", "Output Name",
            "{\"serviceProperties\": {\"name\": \"<name>\"}, \"itemProperties\": {\"folderId\": \"<one of your folders>\"}}: the "
            + "result is written as a new hosted image service of yours.", false, true),
        new("outputRasterProperties", "GPString", "Output Raster Properties", "Not kept here; refused when not empty.", false, false),
        new("context", "GPString", "Context",
            "{\"extent\": {…}} in the first input's reference trims the result to the cells it covers.", false, false),
        new(Result, "GPString", "Output Raster", "The new image service: {\"itemId\": …, \"url\": \"…/ImageServer\"}.", true, false),
    ];

    /// <summary>The tasks ArcGIS's Raster Analysis service has that this one does not, answered 404 by name.</summary>
    private static readonly string[] Unbuilt = ["Classify", "CalculateDensity", "ConvertFeatureToRaster", "ConvertRasterToFeature"];

    /// <summary>Maps the routes.</summary>
    public static void Map(WebApplication app)
    {
        // ADR-018 condition 5: the service and its task describe a tool and hold no data; a submission reads its inputs
        // only where they are shared with the caller; a job, its results and its inputs are its owner's and an
        // administrator's (AnalysisEndpoints.OwnRunAsync).
        app.MapMethods(ServicePath, ["GET", "POST"], ServiceAsync).Governed(SharingGovernedExtensions.Public);
        app.MapMethods(ServicePath + "/{task}", ["GET", "POST"], TaskAsync).Governed(SharingGovernedExtensions.Public);
        app.MapMethods(ServicePath + "/{task}/submitJob", ["GET", "POST"], SubmitAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(ServicePath + "/{task}/execute", ["GET", "POST"], (HttpContext context, string task) =>
                AnalysisEndpoints.RefuseAsync(context, 400, $"'{task}' is an asynchronous task. Submit it with submitJob and read the job's results."))
            .Governed(SharingGovernedExtensions.Public).DisableAntiforgery();
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}", ["GET", "POST"], JobAsync)
            .Governed(SharingGovernedExtensions.ByOwnership);
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}/results/{param}", ["GET", "POST"], ResultAsync)
            .Governed(SharingGovernedExtensions.ByOwnership);
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}/inputs/{param}", ["GET", "POST"], InputAsync)
            .Governed(SharingGovernedExtensions.ByOwnership);
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}/cancel", ["GET", "POST"], CancelAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
    }

    /// <summary>The address <c>portals/self</c> names in <c>helperServices.rasterAnalytics.url</c>.</summary>
    internal static string Url(string origin) => origin + ServicePath;

    private static Task ServiceAsync(HttpContext context) =>
        AnalysisEndpoints.WriteAsync(context, new
        {
            currentVersion = 11.3,
            serviceDescription = "Raster analysis of this server's image services: a raster function chain written as a new "
                + "hosted image service (ADR-325).",
            tasks = new[] { Task },
            taskNames = new[] { Task },
            executionType = "esriExecutionTypeAsynchronous",
            resultMapServerName = string.Empty,
            maximumRecords = 1000,
            capabilities = string.Empty,
        });

    private static async Task TaskAsync(HttpContext context, string task)
    {
        if (await Refused404Async(context, task).ConfigureAwait(false))
        {
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new
        {
            name = Task,
            displayName = "Generate Raster",
            description = "Applies a raster function, or a chain of them, to one or more image services and writes the result as a "
                + "new hosted image service. The functions: " + string.Join(", ", RasterFunction.Names) + ", RasterCalculator.",
            category = string.Empty,
            helpUrl = string.Empty,
            executionType = "esriExecutionTypeAsynchronous",
            parameters = Parameters.Select(p => new
            {
                name = p.Name,
                dataType = p.DataType,
                displayName = p.DisplayName,
                description = p.Description,
                direction = p.Output ? "esriGPParameterDirectionOutput" : "esriGPParameterDirectionInput",
                defaultValue = p.DefaultValue,
                parameterType = p.Output ? "esriGPParameterTypeDerived"
                    : p.Required ? "esriGPParameterTypeRequired" : "esriGPParameterTypeOptional",
                category = string.Empty,
            }).ToArray(),
        }).ConfigureAwait(false);
    }

    private static async Task<bool> Refused404Async(HttpContext context, string task)
    {
        if (string.Equals(task, Task, StringComparison.Ordinal))
        {
            return false;
        }

        string unbuilt = Unbuilt.Contains(task, StringComparer.Ordinal)
            ? $" ArcGIS's Raster Analysis service has '{task}'; this one has not built it."
            : string.Empty;
        await AnalysisEndpoints.RefuseAsync(context, 404, $"There is no task '{task}' here; the task is {Task}.{unbuilt}").ConfigureAwait(false);
        return true;
    }

    // ------------------------------------------------------------------ submitting

    /// <summary>
    /// A refusal of a signed-in member's submission: the GP error shape, with the code in the body and HTTP 200 — D-523.
    /// </summary>
    /// <remarks>
    /// <b>Because the ArcGIS API for Python resends any 4xx without its token.</b> Its <c>EsriBuiltInAuth.handle_401</c>
    /// (<c>arcgis/auth/_auth/_token.py</c>, 2.4.3) answers every HTTP status from 400 to 499 by sending the same request
    /// again with no <c>X-Esri-Authorization</c>, and remembers the address as one that takes no token. A submission refused
    /// 400 for its function was sent again signed out, answered 401 <i>sign in</i>, and the client raised <c>KeyError
    /// 'jobId'</c>: the member never saw why. HTTP 200 with the error in the body, as ArcGIS's GP services answer a refused
    /// parameter, keeps the reason in front of them (INFERRED: a client written so is written against servers that answer
    /// so). A submission with no identity keeps its 401, which nothing resends.
    /// </remarks>
    private static Task RefuseSignedInAsync(HttpContext context, int code, string message) =>
        Results.Json(new { error = new { code, message, details = new[] { message } } }).ExecuteAsync(context);

    private static async Task SubmitAsync(
        HttpContext context,
        string task,
        IAnalysisStore runs,
        IJobStore jobs,
        JobSignal signal,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await Refused404Async(context, task).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await AnalysisEndpoints.RefuseAsync(context, 499, "Sign in to generate a raster: its result is an image service of your own.").ConfigureAwait(false);
            return;
        }

        // ADR-325 §5.9 (INFERRED): its result is a hosted image service, so it takes what uploading one takes.
        if (!current.Authorization.Allows(Privilege.ContentPublishFeatures))
        {
            await RefuseSignedInAsync(context, 403, "Generating a raster makes a hosted image service, and your role may not publish one.").ConfigureAwait(false);
            return;
        }

        // ADR-325 §5.8: at most two of one member's runs waiting or running.
        int unfinished = (await jobs.ListAsync(current.Principal.Id, all: false, unfinishedOnly: true, cancellation).ConfigureAwait(false))
            .Count(j => j.Kind == JobKind.Analysis && j.Owner == current.Principal.Id && string.Equals(j.Subject, Task, StringComparison.Ordinal));

        if (unfinished >= UnfinishedLimit)
        {
            await RefuseSignedInAsync(context, 429,
                $"You have {unfinished} GenerateRaster jobs waiting or running, and {UnfinishedLimit} is the most at once. Wait for one "
                + "to finish, or cancel one.").ConfigureAwait(false);
            return;
        }

        Func<string, string?> asked = await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false);
        (JsonObject? plan, string? refusal) = await PlanAsync(context.RequestServices, asked, current, cancellation).ConfigureAwait(false);

        if (plan is null)
        {
            await RefuseSignedInAsync(context, 400, refusal!).ConfigureAwait(false);
            return;
        }

        // Who submitted it and from where, for the publish's audit record (D-325 (c)).
        plan["caller"] = new JsonObject { ["name"] = current.QualifiedName, ["address"] = CallerAddress.Of(context)?.ToString() };

        AnalysisRun run = await runs.CreateAsync(current.Principal.Id, Task, plan.ToJsonString(), cancellation).ConfigureAwait(false);
        signal.Wake(JobKind.Analysis);

        await AdminEndpoints.AuditAsync(
            context, audit, "raster-analysis.submit", plan["output"]!.GetValue<string>(),
            AdminEndpoints.Detail(new { task = Task, job = run.Job.Id, functions = plan["functions"]?.ToJsonString() }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await AnalysisEndpoints.WriteAsync(context, new { jobId = AnalysisEndpoints.JobIdOf(run.Job.Id), jobStatus = "esriJobSubmitted" })
            .ConfigureAwait(false);
    }

    /// <summary>
    /// What a submission asks, checked and resolved: the chain, each input by service, the grid, the output name and
    /// folder — or the sentence that refuses it.
    /// </summary>
    internal static async Task<(JsonObject? Plan, string? Refusal)> PlanAsync(
        IServiceProvider services, Func<string, string?> asked, RequestPrincipal current, CancellationToken cancellation)
    {
        ICoverageCatalog coverages = services.GetRequiredService<ICoverageCatalog>();

        if (asked("outputRasterProperties") is { } properties && !IsEmpty(properties))
        {
            return (null, "outputRasterProperties is not kept here: an image service of this server carries no key properties. "
                + "Leave it out.");
        }

        if (!RasterChain.TryParse(asked("rasterFunction"), asked("functionArguments"), out RasterChain? chain, out string? why))
        {
            return (null, why);
        }

        // Each input, one of this server's image services the caller may read.
        List<PublishedCoverage> inputs = [];
        IReadOnlyList<PublishedCoverage>? all = null;

        foreach (string named in chain!.Inputs)
        {
            JsonObject reference = (JsonObject)JsonNode.Parse(named)!;
            PublishedCoverage? found = null;

            if (reference["url"]?.GetValue<string>() is { } url)
            {
                int at = url.IndexOf("/rest/services/", StringComparison.OrdinalIgnoreCase);
                string[] path = at < 0 ? [] : url[(at + "/rest/services/".Length)..].Split('?')[0].Trim('/').Split('/');

                if (path.Length is < 2 or > 3 || !string.Equals(path[^1], "ImageServer", StringComparison.Ordinal))
                {
                    return (null, $"The input '{url}' is not an image service of this server: its URL ends in /ImageServer.");
                }

                found = await coverages.FindAsync(path.Length == 3 ? path[0] : null, path[^2], cancellation).ConfigureAwait(false);
            }
            else if (reference["itemId"]?.GetValue<string>() is { } item)
            {
                all ??= await coverages.ListAsync(cancellation).ConfigureAwait(false);
                found = all.FirstOrDefault(c => string.Equals(PortalEndpoints.CoverageItemId(c), item, StringComparison.OrdinalIgnoreCase));
            }

            string said = reference["url"]?.GetValue<string>() ?? reference["itemId"]?.GetValue<string>() ?? named;

            if (found is null
                || !LayerAccess.Evaluate(found.Sharing, found.Owner, current.Principal, current.Authorization, found.SharedWith).IsAllowed())
            {
                return (null, $"There is no image service '{said}' here that you may read.");
            }

            if ((long)found.Info.Width * found.Info.Height > CellLimit)
            {
                return (null, $"'{said}' has {(long)found.Info.Width * found.Info.Height:N0} cells; GenerateRaster reads images of at most {CellLimit:N0}.");
            }

            inputs.Add(found);
        }

        if (!chain.TryFit([.. inputs.Select(c => c.Info.Bands)], out IReadOnlyList<BandInfo>? bands, out why))
        {
            return (null, why);
        }

        CoverageInfo first = inputs[0].Info;

        // ADR-325 §5.4, D-521: an input in another reference than the first's is carried onto the first one's grid as it is
        // read (WarpedGridSource); one with no reference cannot be.
        if (inputs.FirstOrDefault(c => c.Info.Srid != first.Srid && (c.Info.Srid <= 0 || first.Srid <= 0)) is { } other)
        {
            return (null, $"'{other.QualifiedName}' is in EPSG:{other.Info.Srid} and '{inputs[0].QualifiedName}', whose grid the result "
                + $"takes, in EPSG:{first.Srid}; an image with no spatial reference can be combined only with images on its own grid.");
        }

        (int x0, int y0, int x1, int y1, string? contextWhy) = Window(asked("context"), first);

        if (contextWhy is not null)
        {
            return (null, contextWhy);
        }

        long cells = (long)(x1 - x0) * (y1 - y0);

        if (cells > CellLimit)
        {
            return (null, $"The result would have {cells:N0} cells ({x1 - x0} × {y1 - y0}); GenerateRaster writes at most {CellLimit:N0}. "
                + "Trim it with context's extent.");
        }

        (string? output, Guid? folder, string? reservation, string? outputWhy) = await OutputAsync(services, asked("outputName"), current, cancellation).ConfigureAwait(false);

        if (outputWhy is not null)
        {
            return (null, outputWhy);
        }

        JsonObject sent = [];

        foreach (string name in (string[])["rasterFunction", "functionArguments", "outputName", "context"])
        {
            if (asked(name) is { } value)
            {
                sent[name] = value;
            }
        }

        JsonObject plan = new()
        {
            ["sent"] = sent,
            ["output"] = output,
            ["folder"] = folder?.ToString("N"),
            ["reservation"] = reservation,
            ["functions"] = new JsonArray([.. chain.Names.Select(n => (JsonNode)n)]),
            ["inputs"] = new JsonArray([.. inputs.Select(c => (JsonNode)new JsonObject
            {
                ["folder"] = c.Folder,
                ["service"] = c.ServiceName,
                ["id"] = c.ServiceId.ToString("N"),
            })]),
            ["window"] = new JsonArray(x0, y0, x1, y1),
            ["cells"] = cells,
            ["bands"] = bands!.Count,
        };

        return (plan, null);
    }

    /// <summary>
    /// The cells of the first image that <c>context.extent</c> covers, whole — or all of it — and why a context is refused.
    /// </summary>
    internal static (int X0, int Y0, int X1, int Y1, string? Why) Window(string? context, CoverageInfo first)
    {
        if (string.IsNullOrWhiteSpace(context) || IsEmpty(context))
        {
            return (0, 0, first.Width, first.Height, null);
        }

        JsonObject read;

        try
        {
            read = JsonNode.Parse(context) as JsonObject ?? throw new JsonException();
        }
        catch (JsonException)
        {
            return (0, 0, 0, 0, "context is a JSON object, such as {\"extent\": {…}}.");
        }

        // How fast, not what: accepted and not applied (ADR-325 §5.11 d).
        string[] hints = ["parallelProcessingFactor", "processorType"];

        if (read.Select(p => p.Key).FirstOrDefault(k => k is not ("extent" or "outSR") && !hints.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            return (0, 0, 0, 0, $"context's '{unknown}' is not applied here; GenerateRaster reads its extent, and outSR when it is the "
                + "first input's own reference.");
        }

        if (read["outSR"] is { } outSr && Srid(outSr) is var wanted && wanted != first.Srid)
        {
            return (0, 0, 0, 0, $"context's outSR asks for EPSG:{wanted?.ToString(CultureInfo.InvariantCulture) ?? "?"}; the result is "
                + $"written in its first input's reference, EPSG:{first.Srid}, and is not reprojected here.");
        }

        if (read["extent"] is not JsonObject box)
        {
            return (0, 0, first.Width, first.Height, null);
        }

        double[] edges = new double[4];
        string[] keys = ["xmin", "ymin", "xmax", "ymax"];

        for (int i = 0; i < 4; i++)
        {
            if (box[keys[i]] is not JsonValue v || !v.TryGetValue(out double d) || !double.IsFinite(d))
            {
                return (0, 0, 0, 0, "context's extent is {\"xmin\", \"ymin\", \"xmax\", \"ymax\", \"spatialReference\"}.");
            }

            edges[i] = d;
        }

        if (box["spatialReference"] is { } sr && Srid(sr) is { } srid && srid != first.Srid)
        {
            return (0, 0, 0, 0, $"context's extent is in EPSG:{srid}; give it in the first input's own reference, EPSG:{first.Srid}.");
        }

        Envelope e = first.Extent;
        int x0 = Math.Clamp((int)Math.Floor((edges[0] - e.MinX) / first.PixelWidth), 0, first.Width);
        int x1 = Math.Clamp((int)Math.Ceiling((edges[2] - e.MinX) / first.PixelWidth), 0, first.Width);
        int y0 = Math.Clamp((int)Math.Floor((e.MaxY - edges[3]) / first.PixelHeight), 0, first.Height);
        int y1 = Math.Clamp((int)Math.Ceiling((e.MaxY - edges[1]) / first.PixelHeight), 0, first.Height);

        return x1 <= x0 || y1 <= y0
            ? (0, 0, 0, 0, "context's extent does not overlap the first input.")
            : (x0, y0, x1, y1, null);
    }

    /// <summary>The output's name and folder from <c>outputName</c>, or why it is refused — ADR-325 §5.2.</summary>
    private static async Task<(string? Name, Guid? Folder, string? Reservation, string? Why)> OutputAsync(
        IServiceProvider services, string? sent, RequestPrincipal current, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(sent))
        {
            return (null, null, null, "outputName is required: {\"serviceProperties\": {\"name\": \"<name>\"}}. The result is written as a new "
                + "hosted image service.");
        }

        string? name;
        string? folderText = null;
        string? promised = null;

        try
        {
            switch (JsonNode.Parse(sent))
            {
                case JsonObject o when (o.ContainsKey("itemId") || o.ContainsKey("url")) && !o.ContainsKey("serviceProperties"):
                    return (null, null, null, "outputName names an existing item or service to write into; GenerateRaster here writes a new "
                        + "image service only. Give {\"serviceProperties\": {\"name\": \"<name>\"}}.");

                case JsonObject o:
                    name = o["serviceProperties"]?["name"]?.GetValue<string>();
                    folderText = o["itemProperties"]?["folderId"]?.GetValue<string>();
                    promised = o["itemProperties"]?["itemId"]?.GetValue<string>();
                    break;

                case JsonValue v:
                    name = v.GetValue<string>();
                    break;

                default:
                    name = null;
                    break;
            }
        }
        catch (JsonException)
        {
            name = sent;
        }
        catch (InvalidOperationException)
        {
            return (null, null, null, "outputName's serviceProperties.name and itemProperties.folderId are strings.");
        }

        // As ADR-222 §5.8: a name with spaces has them as underscores.
        name = Regex.Replace((name ?? string.Empty).Trim(), @"\s+", "_");

        if (!Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$"))
        {
            return (null, null, null, $"'{name}' cannot name an image service: letters, digits, _ and -, up to 40, starting with a letter or digit.");
        }

        if (await services.GetRequiredService<ICoverageCatalog>().FindAsync("hosted", name, cancellation).ConfigureAwait(false) is not null)
        {
            return (null, null, null, $"An image service named '{name}' already exists. Choose another output name.");
        }

        Guid? folder = null;

        // ADR-325 §5.12: the item the portal's createService promised this member for this name, and its folder.
        if (!string.IsNullOrWhiteSpace(promised))
        {
            if (services.GetRequiredService<RasterOutputReservations>().Find(promised, current.Principal.Id) is not { Made: null } held
                || !string.Equals(held.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return (null, null, null, $"itemProperties.itemId '{promised}' is not an image service the portal's createService promised you "
                    + $"for '{name}', or the promise has lapsed. GenerateRaster here writes a new image service: give its name alone, "
                    + "or ask createService again.");
            }

            folder = held.Folder;
        }

        if (!string.IsNullOrWhiteSpace(folderText))
        {
            if (!Guid.TryParse(folderText, out Guid id)
                || await services.GetRequiredService<IContentFolderStore>().FindAsync(id, cancellation).ConfigureAwait(false) is not { } held
                || held.Owner != current.Principal.Id)
            {
                return (null, null, null, $"itemProperties.folderId '{folderText}' is not one of your folders.");
            }

            folder = id;
        }

        return (name, folder, string.IsNullOrWhiteSpace(promised) ? null : promised, null);
    }

    private static bool IsEmpty(string text)
    {
        try
        {
            return JsonNode.Parse(text) switch
            {
                null => true,
                JsonObject o => o.Count == 0,
                JsonValue v => v.TryGetValue(out string? s) && string.IsNullOrWhiteSpace(s),
                _ => false,
            };
        }
        catch (JsonException)
        {
            return string.IsNullOrWhiteSpace(text);
        }
    }

    private static int? Srid(JsonNode? sr)
    {
        int? wkid = sr switch
        {
            JsonValue v when v.TryGetValue(out int i) => i,
            JsonObject o => (o["latestWkid"] ?? o["wkid"]) is JsonValue w && w.TryGetValue(out int k) ? k : null,
            _ => null,
        };

        return wkid is 102100 or 102113 or 900913 ? 3857 : wkid;
    }

    // ------------------------------------------------------------------ the portal's empty image service (ADR-325 §5.12)

    /// <summary>
    /// The portal's <c>createService</c> with <c>outputType=imageService</c>: a name promised to one GenerateRaster of the
    /// caller's, answered in the shape the portal answers a created service with (ADR-325 §5.12).
    /// </summary>
    internal static async Task<IResult> ReserveAsync(
        HttpContext context, string? createParameters, RequestPrincipal current, Guid? folder, CancellationToken cancellation)
    {
        static IResult Error(int code, string message) =>
            Results.Json(new { error = new { code, message, details = Array.Empty<string>() } });

        string name;

        try
        {
            name = (JsonNode.Parse(string.IsNullOrWhiteSpace(createParameters) ? "{}" : createParameters)?["name"]?.GetValue<string>() ?? string.Empty).Trim();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return Error(400, "'createParameters' is a JSON object naming the image service: {\"name\": \"<name>\"}.");
        }

        if (!Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$"))
        {
            return Error(400, $"'{name}' is not an image service name here: letters, digits, '_' and '-', starting with a letter or digit, at most 40.");
        }

        if (await context.RequestServices.GetRequiredService<ICoverageCatalog>().FindAsync("hosted", name, cancellation).ConfigureAwait(false) is not null)
        {
            return Error(409, $"An image service named '{name}' already exists in hosted.");
        }

        if (context.RequestServices.GetRequiredService<RasterOutputReservations>().Reserve(current.Principal.Id, name, folder) is not { } id)
        {
            return Error(429, $"You hold {RasterOutputReservations.PerMember} image services promised to GenerateRaster and not yet written; "
                + "run them, or wait an hour for them to lapse.");
        }

        string url = $"{TileFaces.Origin(context)}/rest/services/hosted/{Uri.EscapeDataString(name)}/ImageServer";

        return Results.Ok(new
        {
            encodedServiceURL = url,
            itemId = id,
            name,
            serviceItemId = id,
            serviceurl = url,
            size = -1,
            success = true,
            type = "Image Service",
            isView = false,
        });
    }

    // ------------------------------------------------------------------ the job, as the Spatial Analysis Service answers it

    private static async Task JobAsync(HttpContext context, string task, string jobId, IAnalysisStore runs, CancellationToken cancellation)
    {
        if (await AnalysisEndpoints.OwnRunAsync(context, jobId, TaskOf(task), runs, cancellation).ConfigureAwait(false) is { } run)
        {
            await AnalysisEndpoints.JobAnswerAsync(context, run).ConfigureAwait(false);
        }
    }

    private static async Task ResultAsync(HttpContext context, string task, string jobId, string param, IAnalysisStore runs, CancellationToken cancellation)
    {
        if (await AnalysisEndpoints.OwnRunAsync(context, jobId, TaskOf(task), runs, cancellation).ConfigureAwait(false) is { } run)
        {
            await AnalysisEndpoints.ResultAnswerAsync(context, run, param).ConfigureAwait(false);
        }
    }

    private static async Task InputAsync(HttpContext context, string task, string jobId, string param, IAnalysisStore runs, CancellationToken cancellation)
    {
        if (await AnalysisEndpoints.OwnRunAsync(context, jobId, TaskOf(task), runs, cancellation).ConfigureAwait(false) is not { } run)
        {
            return;
        }

        if (JsonNode.Parse(run.Parameters)?["sent"]?[param] is not JsonValue value)
        {
            await AnalysisEndpoints.RefuseAsync(context, 400, $"The job was not given '{param}'.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new JsonObject { ["paramName"] = param, ["dataType"] = "GPString", ["value"] = value.DeepClone() })
            .ConfigureAwait(false);
    }

    private static async Task CancelAsync(
        HttpContext context, string task, string jobId, IAnalysisStore runs, IJobStore jobs, CancellationToken cancellation)
    {
        if (await AnalysisEndpoints.OwnRunAsync(context, jobId, TaskOf(task), runs, cancellation).ConfigureAwait(false) is { } run)
        {
            await AnalysisEndpoints.CancelRunAsync(context, run, runs, jobs, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>The task a job route names, when it is this service's: another name finds no job.</summary>
    private static string? TaskOf(string task) => string.Equals(task, Task, StringComparison.Ordinal) ? Task : null;
}
