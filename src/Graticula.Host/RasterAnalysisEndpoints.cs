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

    /// <summary>The task that runs a chain of raster functions; the others are <see cref="HostedTasks"/>'.</summary>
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
    private static readonly Dictionary<string, string> Unbuilt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ConvertRasterFunctionTemplate"] = "The XML form of a raster function template is not published, so it is neither read nor written here; "
            + "GenerateRaster takes the JSON form.",
        ["PublishDeepLearningModel"] = "It reads a model from a file share this server has none of: add the .dlpk as an item, which every task here takes.",
        ["ComputeSeamlines"] = "A mosaic here meets halfway between its images, with no seamlines of its own to compute.",
        ["BuildFootprints"] = "An image's footprint here is its extent, known from the image itself.",
    };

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

    private static string[] Tasks(HttpContext context) => [Task, .. HostedTaskEndpoints.Listed(context.RequestServices, "raster")];

    private static Task ServiceAsync(HttpContext context) =>
        AnalysisEndpoints.WriteAsync(context, new
        {
            currentVersion = 11.3,
            serviceDescription = "Raster analysis of this server's image services: a raster function chain written as a new "
                + "hosted image service (ADR-325), and tasks of terrain, distance, zones, imagery, time and learning (ADR-376).",
            tasks = Tasks(context),
            taskNames = Tasks(context),
            executionType = "esriExecutionTypeAsynchronous",
            resultMapServerName = string.Empty,
            maximumRecords = 1000,
            capabilities = string.Empty,
        });

    private static async Task TaskAsync(HttpContext context, string task)
    {
        if (HostedTasks.Find("raster", task) is { } hosted)
        {
            await AnalysisEndpoints.WriteAsync(context, HostedTaskEndpoints.Describe(hosted)).ConfigureAwait(false);
            return;
        }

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

        await AnalysisEndpoints.RefuseAsync(context, 404, Unbuilt.TryGetValue(task, out string? why)
            ? $"ArcGIS's Raster Analysis service has '{task}'; this one does not. {why}"
            : $"There is no task '{task}' here. The tasks are {string.Join(", ", Tasks(context))}.").ConfigureAwait(false);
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
    internal static Task RefuseSignedInAsync(HttpContext context, int code, string message) =>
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
        if (HostedTasks.Find("raster", task) is { } hosted)
        {
            await HostedTaskEndpoints.SubmitAsync(context, hosted, cancellation).ConfigureAwait(false);
            return;
        }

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

            if (reference["url"]?.GetValue<string>() is { } url && !url.Split('?')[0].TrimEnd('/').EndsWith("/ImageServer", StringComparison.Ordinal))
            {
                return (null, $"The input '{url}' is not an image service of this server: its URL ends in /ImageServer.");
            }

            (PublishedCoverage? found, string said, all) = await ReadableAsync(coverages, reference, named, current, all, cancellation)
                .ConfigureAwait(false);

            if (found is null)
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

        (OutputGrid? planned, string? contextWhy) = await GridAsync(services, asked("context"), inputs, current, cancellation).ConfigureAwait(false);

        if (contextWhy is not null)
        {
            return (null, contextWhy);
        }

        (int x0, int y0, int x1, int y1) = planned!.Window ?? (0, 0, 0, 0);
        long cells = (long)planned.Width * planned.Height;

        if (cells > CellLimit)
        {
            return (null, $"The result would have {cells:N0} cells ({planned.Width} × {planned.Height}); GenerateRaster writes at most "
                + $"{CellLimit:N0}. Trim it with context's extent, or give a larger cellSize.");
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

        // D-521: a grid of its own when context asks for another reference, cell size or snap; the method either way.
        if (planned.Grid is { } g)
        {
            plan["grid"] = new JsonObject
            {
                ["left"] = g.Left, ["top"] = g.Top, ["pixelWidth"] = g.PixelWidth, ["pixelHeight"] = g.PixelHeight,
                ["width"] = g.Width, ["height"] = g.Height, ["srid"] = g.Srid,
                ["domain"] = new JsonArray(planned.Domain.Left, planned.Domain.Top, planned.Domain.Right, planned.Domain.Bottom),
            };
        }

        if (planned.Method != RasterResampling.Nearest)
        {
            plan["resampling"] = planned.Method.ToString();
        }

        return (plan, null);
    }

    /// <summary>
    /// Where a run's result lies — ADR-325 §5.4 and D-521. With no reference, cell size or snap raster asked, and the largest
    /// input cell the first input's own, the first input's own grid trimmed to the whole cells <c>context.extent</c> covers (<see cref="OutputGrid.Window"/>); otherwise
    /// a grid of its own (<see cref="OutputGrid.Grid"/>) in <c>outSR</c>, of <c>cellSize</c>, over <c>extent</c>, aligned to
    /// <c>snapRaster</c>, as Esri's raster analysis environment pages define them.
    /// </summary>
    /// <param name="Grid">The result's own grid, or null for the first input's.</param>
    /// <param name="Window">The first input's cells, when the grid is its own.</param>
    /// <param name="Domain">The first input's extent on the grid, in cells, for how far a step may read.</param>
    /// <param name="Method">How inputs are sampled where their cells are not the grid's.</param>
    internal sealed record OutputGrid(
        RasterGrid? Grid, (int X0, int Y0, int X1, int Y1)? Window, (int Left, int Top, int Right, int Bottom) Domain, RasterResampling Method)
    {
        /// <summary>Cells across.</summary>
        public int Width => Grid?.Width ?? (Window!.Value.X1 - Window.Value.X0);

        /// <summary>Cells down.</summary>
        public int Height => Grid?.Height ?? (Window!.Value.Y1 - Window.Value.Y0);
    }

    /// <summary>The context keys GenerateRaster applies (D-521); a hint is accepted and does nothing (ADR-325 §5.11 d).</summary>
    private static readonly string[] Applied = ["extent", "outSR", "cellSize", "snapRaster", "resamplingMethod"];

    private static readonly string[] Hints = ["parallelProcessingFactor", "processorType"];

    /// <summary>The result's grid from <c>context</c>, or why the context is refused — D-521.</summary>
    internal static async Task<(OutputGrid? Grid, string? Why)> GridAsync(
        IServiceProvider services, string? context, IReadOnlyList<PublishedCoverage> inputs, RequestPrincipal current, CancellationToken cancellation)
    {
        CoverageInfo first = inputs[0].Info;
        (int, int, int, int) whole = (0, 0, first.Width, first.Height);

        bool empty = string.IsNullOrWhiteSpace(context) || IsEmpty(context);

        // No context and every input on the first one's cell: the first input's grid, whole. Inputs of different cells go
        // on, because no cellSize is MAXOF (owner decision 2026-12-11) and the largest cell may not be the first's.
        if (empty && inputs.All(i => i.Info.Srid == first.Srid && i.Info.PixelWidth == first.PixelWidth && i.Info.PixelHeight == first.PixelHeight))
        {
            return (new OutputGrid(null, whole, whole, RasterResampling.Nearest), null);
        }

        JsonObject read;

        try
        {
            read = empty ? new JsonObject() : JsonNode.Parse(context!) as JsonObject ?? throw new JsonException();
        }
        catch (JsonException)
        {
            return (null, "context is a JSON object, such as {\"extent\": {…}}.");
        }

        if (read.Select(p => p.Key).FirstOrDefault(k => !Applied.Contains(k, StringComparer.Ordinal) && !Hints.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            return (null, $"context's '{unknown}' is not applied here; GenerateRaster reads {string.Join(", ", Applied)}.");
        }

        // resamplingMethod: NEAREST (the default), BILINEAR or CUBIC.
        RasterResampling method = RasterResampling.Nearest;

        if (read["resamplingMethod"] is { } sampling)
        {
            string? named = sampling is JsonValue sv && sv.TryGetValue(out string? text) ? text : null;
            RasterResampling? known = named?.ToUpperInvariant() switch
            {
                "NEAREST" => RasterResampling.Nearest,
                "BILINEAR" => RasterResampling.Bilinear,
                "CUBIC" => RasterResampling.Cubic,
                _ => null,
            };

            if (known is null)
            {
                return (null, $"context's resamplingMethod is '{sampling.ToJsonString()}'; it is NEAREST, BILINEAR or CUBIC.");
            }

            method = known.Value;
        }

        int outSrid = first.Srid;

        if (read["outSR"] is { } outSr)
        {
            if (Srid(outSr) is not { } wanted || wanted <= 0)
            {
                return (null, "context's outSR is {\"wkid\": <wkid>}.");
            }

            if (wanted != first.Srid && first.Srid <= 0)
            {
                return (null, $"context's outSR asks for EPSG:{wanted}, and '{inputs[0].QualifiedName}', whose values the result takes, has "
                    + "no spatial reference to be carried from.");
            }

            outSrid = wanted;
        }

        IProjector projector = services.GetRequiredService<IProjector>();

        if (outSrid != first.Srid && !await projector.KnowsAsync(outSrid, cancellation).ConfigureAwait(false))
        {
            return (null, $"context's outSR asks for EPSG:{outSrid}, which this server's projection engine does not know.");
        }

        ICoverageCatalog coverages = services.GetRequiredService<ICoverageCatalog>();
        IReadOnlyList<PublishedCoverage>? all = null;

        async Task<Envelope?> CarryAsync(Envelope box, int from, int to)
        {
            try
            {
                return await ImageServerEndpoints.ProjectEnvelopeAsync(box, from, to, projector, cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return null;
            }
        }

        // extent: an envelope in any reference, carried into the result's.
        Envelope? asked = null;

        if (read["extent"] is { } extentNode)
        {
            if (extentNode is not JsonObject box)
            {
                return (null, "context's extent is {\"xmin\", \"ymin\", \"xmax\", \"ymax\", \"spatialReference\"}.");
            }

            double[] edges = new double[4];
            string[] keys = ["xmin", "ymin", "xmax", "ymax"];

            for (int i = 0; i < 4; i++)
            {
                if (box[keys[i]] is not JsonValue v || !v.TryGetValue(out double d) || !double.IsFinite(d))
                {
                    return (null, "context's extent is {\"xmin\", \"ymin\", \"xmax\", \"ymax\", \"spatialReference\"}.");
                }

                edges[i] = d;
            }

            if (edges[2] <= edges[0] || edges[3] <= edges[1])
            {
                return (null, "context's extent has no area: xmax must be past xmin and ymax past ymin.");
            }

            int extentSrid = box["spatialReference"] is { } sr && Srid(sr) is { } given ? given : outSrid;
            Envelope e = new(edges[0], edges[1], edges[2], edges[3]);

            if (extentSrid != outSrid && (extentSrid <= 0 || outSrid <= 0))
            {
                return (null, $"context's extent is in EPSG:{extentSrid} and the result in EPSG:{outSrid}; an image with no spatial "
                    + "reference takes an extent in its own coordinates.");
            }

            asked = extentSrid == outSrid ? e : await CarryAsync(e, extentSrid, outSrid).ConfigureAwait(false);

            if (asked is null)
            {
                return (null, $"context's extent, in EPSG:{extentSrid}, cannot be carried into EPSG:{outSrid}.");
            }
        }

        // The first input's own grid: kept whenever nothing asks for another and the default cell (the largest of the
        // inputs', below) is the first input's own, as every run with one input or inputs of one cell size was written.
        if (outSrid == first.Srid && read["cellSize"] is null && read["snapRaster"] is null
            && await LargestCellAsync().ConfigureAwait(false) is ({ } largest, null)
            && largest.X == first.PixelWidth && largest.Y == first.PixelHeight)
        {
            if (asked is not { } trim)
            {
                return (new OutputGrid(null, whole, whole, method), null);
            }

            Envelope f = first.Extent;
            int x0 = Math.Clamp((int)Math.Floor((trim.MinX - f.MinX) / first.PixelWidth), 0, first.Width);
            int x1 = Math.Clamp((int)Math.Ceiling((trim.MaxX - f.MinX) / first.PixelWidth), 0, first.Width);
            int y0 = Math.Clamp((int)Math.Floor((f.MaxY - trim.MaxY) / first.PixelHeight), 0, first.Height);
            int y1 = Math.Clamp((int)Math.Ceiling((f.MaxY - trim.MinY) / first.PixelHeight), 0, first.Height);

            return x1 <= x0 || y1 <= y0
                ? (null, "context's extent does not overlap the first input.")
                : (new OutputGrid(null, (x0, y0, x1, y1), (-x0, -y0, first.Width - x0, first.Height - y0), method), null);
        }

        // An image's cell in the result's reference: its own, or the square that keeps its count of cells over its
        // ground carried across (INFERRED, the size GDAL's warp suggests by the same reasoning).
        async Task<(double X, double Y)?> CellOfAsync(CoverageInfo info)
        {
            if (info.Srid == outSrid)
            {
                return (info.PixelWidth, info.PixelHeight);
            }

            if (await CarryAsync(info.Extent, info.Srid, outSrid).ConfigureAwait(false) is not { } carried)
            {
                return null;
            }

            double side = Math.Sqrt(carried.Width * carried.Height / ((double)info.Width * info.Height));
            return (side, side);
        }

        async Task<(PublishedCoverage? Found, string Why)> NamedAsync(JsonNode? node, string key)
        {
            if (node is not JsonObject reference || (reference["url"] is null && reference["itemId"] is null))
            {
                return (null, $"context's {key} names an image service: {{\"url\": \".../ImageServer\"}}.");
            }

            (PublishedCoverage? found, string said, all) = await ReadableAsync(coverages, reference, reference.ToJsonString(), current, all, cancellation)
                .ConfigureAwait(false);
            return found is null ? (null, $"context's {key} names '{said}', which is no image service here that you may read.") : (found, string.Empty);
        }

        // The largest of the inputs' cells in the result's reference, each carried as CellOfAsync carries it: MAXOF.
        async Task<((double X, double Y)? Cell, string? Why)> LargestCellAsync()
        {
            (double X, double Y)? largest = null;

            foreach (PublishedCoverage input in inputs)
            {
                if (await CellOfAsync(input.Info).ConfigureAwait(false) is not { } each)
                {
                    return (null, $"'{input.QualifiedName}' cannot be carried into EPSG:{outSrid}.");
                }

                largest = largest is { } had ? (Math.Max(had.X, each.X), Math.Max(had.Y, each.Y)) : each;
            }

            return (largest, null);
        }

        // cellSize: a number, MAXOF, or an image service whose cell is taken.
        (double X, double Y)? cell;

        switch (read["cellSize"])
        {
            // No cellSize is MAXOF, the largest of the inputs' cells, as Esri's cell-size page documents the default
            // (owner decision 2026-12-11; until then the first input's, INFERRED).
            case null:
            case JsonValue v when v.TryGetValue(out string? word) && string.Equals(word, "MAXOF", StringComparison.OrdinalIgnoreCase):
                (cell, string? largestWhy) = await LargestCellAsync().ConfigureAwait(false);

                if (largestWhy is not null)
                {
                    return (null, largestWhy);
                }

                break;

            case JsonValue v when v.TryGetValue(out double size):
                if (!double.IsFinite(size) || size <= 0)
                {
                    return (null, "context's cellSize is a positive number of the result's units, MAXOF, or {\"url\": \".../ImageServer\"}.");
                }

                cell = (size, size);
                break;

            case JsonObject:
                (PublishedCoverage? sized, string sizedWhy) = await NamedAsync(read["cellSize"], "cellSize").ConfigureAwait(false);

                if (sized is null)
                {
                    return (null, sizedWhy);
                }

                cell = await CellOfAsync(sized.Info).ConfigureAwait(false);
                break;

            default:
                return (null, "context's cellSize is a positive number of the result's units, MAXOF, or {\"url\": \".../ImageServer\"}.");
        }

        if (cell is not { } c || !(c.X > 0) || !(c.Y > 0))
        {
            return (null, $"'{inputs[0].QualifiedName}' cannot be carried into EPSG:{outSrid}.");
        }

        if (await CarryAsync(first.Extent, first.Srid, outSrid).ConfigureAwait(false) is not { } firstThere)
        {
            return (null, $"'{inputs[0].QualifiedName}' cannot be carried into EPSG:{outSrid}.");
        }

        Envelope over = asked ?? firstThere;
        double left = over.MinX, top;
        int width, height;

        if (read["snapRaster"] is { } snapNode)
        {
            (PublishedCoverage? snap, string snapWhy) = await NamedAsync(snapNode, "snapRaster").ConfigureAwait(false);

            if (snap is null)
            {
                return (null, snapWhy);
            }

            if (snap.Info.Srid != outSrid)
            {
                return (null, $"context's snapRaster '{snap.QualifiedName}' is in EPSG:{snap.Info.Srid} and the result in EPSG:{outSrid}; "
                    + "cells line up only with a snap raster in the result's own reference.");
            }

            // The extent's edges moved outward onto the snap raster's cell corners, as its page says: "adjust the extent of
            // output rasters so that they match the cell alignment of the specified snap raster".
            CoverageInfo s = snap.Info;
            left = s.Extent.MinX + (Math.Floor(((over.MinX - s.Extent.MinX) / s.PixelWidth) + 1e-9) * s.PixelWidth);
            top = s.Extent.MaxY - (Math.Floor(((s.Extent.MaxY - over.MaxY) / s.PixelHeight) + 1e-9) * s.PixelHeight);
            width = Math.Max(1, (int)Math.Ceiling(((over.MaxX - left) / c.X) - 1e-9));
            height = Math.Max(1, (int)Math.Ceiling(((top - over.MinY) / c.Y) - 1e-9));
        }
        else
        {
            // No snap raster: the lower-left corner is the extent's (INFERRED from Esri's analysis environment help).
            width = Math.Max(1, (int)Math.Ceiling((over.Width / c.X) - 1e-9));
            height = Math.Max(1, (int)Math.Ceiling((over.Height / c.Y) - 1e-9));
            top = over.MinY + (height * c.Y);
        }

        if ((long)width * height > CellLimit)
        {
            return (new OutputGrid(new RasterGrid(left, top, c.X, c.Y, width, height, outSrid, AxisOrder.IsGeographic(outSrid)), null, (0, 0, 0, 0), method), null);
        }

        RasterGrid grid = new(left, top, c.X, c.Y, width, height, outSrid, AxisOrder.IsGeographic(outSrid));
        (int, int, int, int) domain = (
            (int)Math.Floor((firstThere.MinX - left) / c.X),
            (int)Math.Floor((top - firstThere.MaxY) / c.Y),
            (int)Math.Ceiling((firstThere.MaxX - left) / c.X),
            (int)Math.Ceiling((top - firstThere.MinY) / c.Y));

        if (domain.Item3 <= 0 || domain.Item1 >= width || domain.Item4 <= 0 || domain.Item2 >= height)
        {
            return (null, "context's extent does not overlap the first input.");
        }

        return (new OutputGrid(grid, null, domain, method), null);
    }

    /// <summary>One of this server's image services the caller may read, named by <c>url</c> or <c>itemId</c>.</summary>
    internal static async Task<(PublishedCoverage? Found, string Said, IReadOnlyList<PublishedCoverage>? All)> ReadableAsync(
        ICoverageCatalog coverages, JsonObject reference, string named, RequestPrincipal current, IReadOnlyList<PublishedCoverage>? all,
        CancellationToken cancellation)
    {
        PublishedCoverage? found = null;

        if (reference["url"]?.GetValue<string>() is { } url)
        {
            url = ArcGisAddresses.Hosted(url);
            int at = url.IndexOf("/rest/services/", StringComparison.OrdinalIgnoreCase);
            string[] path = at < 0 ? [] : url[(at + "/rest/services/".Length)..].Split('?')[0].Trim('/').Split('/');

            if (path.Length is >= 2 and <= 3 && string.Equals(path[^1], "ImageServer", StringComparison.Ordinal))
            {
                found = await coverages.FindAsync(path.Length == 3 ? path[0] : null, path[^2], cancellation).ConfigureAwait(false);
            }
        }
        else if (reference["itemId"]?.GetValue<string>() is { } item)
        {
            all ??= await coverages.ListAsync(cancellation).ConfigureAwait(false);
            found = all.FirstOrDefault(c => string.Equals(PortalEndpoints.CoverageItemId(c), item, StringComparison.OrdinalIgnoreCase));
        }

        string said = reference["url"]?.GetValue<string>() ?? reference["itemId"]?.GetValue<string>() ?? named;

        if (found is not null
            && !LayerAccess.Evaluate(found.Sharing, found.Owner, current.Principal, current.Authorization, found.SharedWith).IsAllowed())
        {
            found = null;
        }

        return (found, said, all);
    }

    /// <summary>The output's name and folder from <c>outputName</c>, or why it is refused — ADR-325 §5.2.</summary>
    /// <param name="services">The server's services.</param>
    /// <param name="sent">What was sent.</param>
    /// <param name="current">The caller.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="task">The task that writes it, for the words of a refusal.</param>
    /// <param name="layer">Whether the result is features or a table (ADR-376): its name is checked against layers by its own rule.</param>
    internal static async Task<(string? Name, Guid? Folder, string? Reservation, string? Why)> OutputAsync(
        IServiceProvider services, string? sent, RequestPrincipal current, CancellationToken cancellation, string task = Task, bool layer = false)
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
                case JsonObject o when !layer && (o.ContainsKey("itemId") || o.ContainsKey("url")) && !o.ContainsKey("serviceProperties"):
                    return (null, null, null, $"outputName names an existing item or service to write into; {task} here writes a new "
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

        if (!layer && await services.GetRequiredService<ICoverageCatalog>().FindAsync("hosted", name, cancellation).ConfigureAwait(false) is not null)
        {
            return (null, null, null, $"An image service named '{name}' already exists. Choose another output name.");
        }

        Guid? folder = null;

        // ADR-325 §5.12: the item the portal's createService promised this member for this name, and its folder.
        if (!layer && !string.IsNullOrWhiteSpace(promised))
        {
            if (services.GetRequiredService<RasterOutputReservations>().Find(promised, current.Principal.Id) is not { Made: null } held
                || !string.Equals(held.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return (null, null, null, $"itemProperties.itemId '{promised}' is not an image service the portal's createService promised you "
                    + $"for '{name}', or the promise has lapsed. {task} here writes a new image service: give its name alone, "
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

        return (name, folder, layer || string.IsNullOrWhiteSpace(promised) ? null : promised, null);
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
    private static string? TaskOf(string task) =>
        string.Equals(task, Task, StringComparison.Ordinal) ? Task : HostedTasks.Find("raster", task)?.Name;
}
