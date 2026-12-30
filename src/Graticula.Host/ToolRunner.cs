using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Runs a user tool's jobs — ADR-223 §5.3, §5.5 and §5.8: the toolbox's source and each layer input written to the run's
/// directory, grapy's runner started fenced over it, each feature class it answers published as a hosted layer of the
/// caller's, and each raster as an image service of theirs (D-324).
/// </summary>
/// <remarks>
/// <para>
/// <b>The job and its lease are an analysis's</b> (<see cref="AnalysisRunner"/>): claimed by kind, kept while the run
/// lasts, its parameters, messages and results in the same table; what differs is that the work is a process this side
/// waits on and can kill, rather than SQL.
/// </para>
/// <para>
/// <b>The directory is the run's own and is removed when the run ends</b>, however it ends; nothing in it is read by
/// anything but this run.
/// </para>
/// </remarks>
internal sealed partial class ToolRunner : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CancelCheck = TimeSpan.FromSeconds(2);
    private static readonly string Who = "graticula/tools " + Environment.MachineName + "#" + Environment.ProcessId;

    /// <summary>One run at a time per server: a tool takes its memory and CPU limits whole.</summary>
    private const int Speaks = 1;

    private readonly IJobStore _jobs;
    private readonly ICoverageCatalog? _coverages;
    private readonly Graticula.Coverages.ICoverageReaderFactory? _readers;
    private readonly IAnalysisStore _runs;
    private readonly JobSignal _signal;
    private readonly IToolboxStore _toolboxes;
    private readonly PostgresLayerCatalog _layers;
    private readonly IAdminCatalog _catalog;
    private readonly ServiceContexts _contexts;
    private readonly PostGisImporter _importer;
    private readonly ToolSettings _settings;
    private readonly HostSettings _host;
    private readonly TimeProvider _clock;
    private readonly ILogger<ToolRunner> _log;
    private readonly IServiceProvider _services;
    private readonly IAuditLog _audit;
    private readonly LeaseSweep _leases = new();

    public ToolRunner(
        IJobStore jobs,
        IAnalysisStore runs,
        JobSignal signal,
        IToolboxStore toolboxes,
        PostgresLayerCatalog layers,
        IAdminCatalog catalog,
        ServiceContexts contexts,
        PostGisImporter importer,
        ToolSettings settings,
        HostSettings host,
        TimeProvider clock,
        ILogger<ToolRunner> log,
        IServiceProvider services,
        IAuditLog audit,
        ICoverageCatalog? coverages = null,
        Graticula.Coverages.ICoverageReaderFactory? readers = null)
    {
        _coverages = coverages;
        _readers = readers;
        _jobs = jobs;
        _runs = runs;
        _signal = signal;
        _toolboxes = toolboxes;
        _layers = layers;
        _catalog = catalog;
        _contexts = contexts;
        _importer = importer;
        _settings = settings;
        _host = host;
        _clock = clock;
        _log = log;
        _services = services;
        _audit = audit;
    }

    [LoggerMessage(EventId = 2368, Level = LogLevel.Warning, Message = "A tool job could not be claimed: {Reason}")]
    private partial void ClaimFailed(string reason);

    [LoggerMessage(EventId = 2369, Level = LogLevel.Information, Message = "Tool {Task} ran in {Seconds:0.0} s, fenced: {Fence}.")]
    private partial void Ran(string task, double seconds, string fence);

    [LoggerMessage(EventId = 2370, Level = LogLevel.Warning, Message = "Tool {Task} failed: {Reason}")]
    private partial void RunFailed(string task, string reason);

    [LoggerMessage(EventId = 2371, Level = LogLevel.Warning, Message = "An analysis task broke: {Trace}")]
    private partial void RunBroke(string trace);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        TimeSpan waiting = Idle;

        while (!stopping.IsCancellationRequested)
        {
            JobRecord? job;

            try
            {
                job = await _jobs.ClaimAsync(JobKind.Tool, Who, Speaks, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception unreachable)
            {
                ClaimFailed(unreachable.Message);
                await _signal.WaitAsync(JobKind.Tool, Patience, stopping).ConfigureAwait(false);
                continue;
            }

            if (job is null)
            {
                await _leases.SweepAsync(_jobs, _log, stopping).ConfigureAwait(false);
                await _signal.WaitAsync(JobKind.Tool, waiting, stopping).ConfigureAwait(false);
                waiting = waiting < Patience ? waiting * 2 : Patience;
                continue;
            }

            waiting = Idle;

            using (Graticula.Platform.Tenancy.TenantScope.EnterJob(job.Tenant))
            {
                await RunAsync(job, stopping).ConfigureAwait(false);
            }
        }
    }

    private async Task RunAsync(JobRecord job, CancellationToken stopping)
    {
        await using JobLeaseKeeper lease = JobLeaseKeeper.Hold(_jobs, job.Id, Who, _log, stopping);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(lease.Working);
        List<JsonObject> messages = [];
        DateTimeOffset started = _clock.GetUtcNow();
        Say(messages, "esriJobMessageTypeInformative", $"Start Time: {started.ToString("R", CultureInfo.InvariantCulture)}");
        string task = job.Subject ?? "tool";
        string directory = Path.Combine(_host.StatePath, "tool-runs", job.Id.ToString("N"));

        using CancellationTokenSource watching = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        Task watcher = WatchForCancelAsync(job.Id, stop, watching.Token);

        try
        {
            AnalysisRun run = await _runs.FindAsync(job.Id, stop.Token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The run's parameters are gone.");
            JsonObject plan = (JsonObject)JsonNode.Parse(run.Parameters)!;

            // ADR-376: one of the server's own analysis tasks, or a tool of a toolbox — the same queue, process and fence.
            (JsonObject results, string fence) = plan["hosted"] is null
                ? await RunToolAsync(job, plan, directory, messages, stop.Token).ConfigureAwait(false)
                : await RunHostedAsync(job, plan, directory, messages, stop.Token).ConfigureAwait(false);

            double seconds = (_clock.GetUtcNow() - started).TotalSeconds;
            Say(messages, "esriJobMessageTypeInformative",
                $"Succeeded at {_clock.GetUtcNow().ToString("R", CultureInfo.InvariantCulture)} (Elapsed Time: {seconds:0.00} seconds)");

            await _runs.RecordAsync(job.Id, results.ToJsonString(), new JsonArray([.. messages]).ToJsonString(), stopping).ConfigureAwait(false);
            await _jobs.FinishAsync(job.Id, JobStatus.Done, null, null, stopping, Who).ConfigureAwait(false);
            Ran(task, seconds, fence);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested && !lease.Lost)
        {
            Say(messages, "esriJobMessageTypeWarning", "Cancelled by the person who submitted it.");
            await _runs.RecordAsync(job.Id, null, new JsonArray([.. messages]).ToJsonString(), stopping).ConfigureAwait(false);
            await _jobs.FinishAsync(job.Id, JobStatus.Cancelled, null, null, stopping, Who).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping or the lease lost: the job stays the store's, for the sweep or the next claim.
        }
        catch (Exception failed)
        {
            string why = failed switch
            {
                // Its name was free when the run was taken, and another run of the same name ended first.
                Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "layer_name_unique_in_service" or "service_name_in_folder_ci" } =>
                    "Another layer took the result's name while this ran. Run it again with another name.",
                Npgsql.PostgresException postgres => $"The database refused the run: {postgres.MessageText}",
                _ => failed.Message,
            };
            RunFailed(task, why);
            Say(messages, "esriJobMessageTypeError", why);
            Say(messages, "esriJobMessageTypeError", $"Failed at {_clock.GetUtcNow().ToString("R", CultureInfo.InvariantCulture)}");
            await _runs.RecordAsync(job.Id, null, new JsonArray([.. messages]).ToJsonString(), stopping).ConfigureAwait(false);
            await _jobs.FinishAsync(job.Id, JobStatus.Failed, null, why, stopping, Who).ConfigureAwait(false);
        }
        finally
        {
            await watching.CancelAsync().ConfigureAwait(false);

            try
            {
                await watcher.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Its own end.
            }

            ToolboxEndpoints.TryDelete(directory);
        }
    }

    /// <summary>A toolbox's tool: its inputs written, its run, and each output published or answered.</summary>
    private async Task<(JsonObject Results, string Fence)> RunToolAsync(
        JobRecord job, JsonObject plan, string directory, List<JsonObject> messages, CancellationToken cancellation)
    {
        string source = await _toolboxes.SourceAsync(plan["toolbox"]!.GetValue<string>(), cancellation).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The toolbox was removed after the run was submitted.");

        Directory.CreateDirectory(Path.Combine(directory, "inputs"));
        await File.WriteAllTextAsync(Path.Combine(directory, "toolbox.pyt"), source, cancellation).ConfigureAwait(false);

        // Each layer input, as GeoJSON in WGS 84 — the only way data reaches the tool (ADR-223 §5.5).
        JsonObject inputs = [];

        foreach ((string name, JsonNode? sent) in plan["inputs"]!.AsObject())
        {
            if (sent!["coverage"] is JsonValue coverageName)
            {
                inputs[name] = await WriteRasterAsync(
                    name, sent["folder"]?.GetValue<string>(), coverageName.GetValue<string>(), directory, cancellation).ConfigureAwait(false);
                continue;
            }

            PublishedLayer layer = await _layers.FindByIdAsync(Guid.Parse(sent!["layer"]!.GetValue<string>()), cancellation).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The layer given as {name} was removed after the run was submitted.");
            (_, LayerDescription described) = await _contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            if (!WhereClause.TryParse(sent["filter"]?.GetValue<string>(), [.. described.Fields.Select(f => f.Name)], LayerDefinition.Quote,
                    out ParsedWhere where, out string? bad, described.Fields.ToDictionary(f => f.Name, f => f.Type)))
            {
                throw new InvalidOperationException($"The filter on {name} no longer reads against its fields: {bad}");
            }

            string written = Path.Combine("inputs", name + ".geojson");
            int count = await _importer.WriteGeoJsonAsync(
                new AnalysisInput(layer.Definition, [.. described.Fields.Select(f => f.Name)], where), Path.Combine(directory, written), AnalysisCollections.Limit, cancellation)
                .ConfigureAwait(false);

            if (count > AnalysisCollections.Limit)
            {
                throw new InvalidOperationException(
                    $"{name} holds more than the {AnalysisCollections.Limit:N0} features a tool is given; filter it.");
            }

            inputs[name] = written.Replace('\\', '/');
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "run.json"), new JsonObject
        {
            ["mode"] = "run",
            ["toolbox"] = "toolbox.pyt",
            ["tool"] = plan["tool"]!.GetValue<string>(),
            ["parameters"] = plan["values"]!.DeepClone(),
            ["inputs"] = inputs,
            ["limits"] = ToolSandbox.Limits(_settings),
        }.ToJsonString(), cancellation).ConfigureAwait(false);

        (JsonObject result, string fence) = await RunFencedAsync(directory, messages, cancellation).ConfigureAwait(false);

        // Each output: a layer published as the caller's, or the value the tool set. Publishing has its own deadline,
        // the tool's wall clock again: what it reads was written by the tool (security review, 2026-10-30).
        using CancellationTokenSource publishing = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        publishing.CancelAfter(_settings.WallClock);
        JsonObject results = [];
        JsonObject layers = result["layers"] as JsonObject ?? [];
        JsonObject rasters = result["rasters"] as JsonObject ?? [];
        Caller caller = new(plan["by"]?.GetValue<string>(), plan["from"]?.GetValue<string>());

        await AllOrNoneAsync(job, publishing, async withdraw =>
        {
            foreach (JsonObject output in plan["outputs"]!.AsArray().OfType<JsonObject>())
            {
                string name = output["name"]!.GetValue<string>();
                string dataType = output["dataType"]!.GetValue<string>();

                if (layers[name] is JsonObject)
                {
                    // The runner's own name for the file is not read: the result is written in the tool's process, so
                    // a path in it is the tool's to choose (D-324).
                    results[name] = await PublishAsync(job, name, output["layerName"]?.GetValue<string>(), directory, caller, withdraw, publishing.Token)
                        .ConfigureAwait(false);
                }
                else if (dataType == "GPRasterDataLayer" && rasters[name] is JsonObject)
                {
                    results[name] = await PublishRasterAsync(job, name, output["layerName"]?.GetValue<string>(), directory, caller, withdraw, publishing.Token)
                        .ConfigureAwait(false);
                }
                else
                {
                    results[name] = new JsonObject
                    {
                        ["paramName"] = name,
                        ["dataType"] = dataType,
                        ["value"] = ToolboxEndpoints.ValueOf(result["outputs"]?[name]?.GetValue<string>(), dataType),
                    };
                }
            }
        }, cancellation).ConfigureAwait(false);

        return (results, fence);
    }

    /// <summary>Runs what <c>run.json</c> says, fenced, and reads its answer; a run that failed throws its own sentence.</summary>
    private async Task<(JsonObject Result, string Fence)> RunFencedAsync(string directory, List<JsonObject> messages, CancellationToken cancellation)
    {
        ToolSandbox.Outcome outcome = await ToolSandbox.RunAsync(directory, _settings, cancellation).ConfigureAwait(false);

        JsonObject? result = outcome.Result;
        string fence = result?["fence"] is JsonObject fenced
            ? $"Landlock ABI {fenced["landlock"]}, network {fenced["network"]}"
            : _settings.Unfenced ? "not fenced (Graticula:Tools:UnsafeUnfenced)" : "no fence";

        // ADR-376: a run that ended with a question is started again, and says its messages then.
        if (result?["ask"] is JsonObject && result["ok"]?.GetValue<bool>() == true)
        {
            return (result, fence);
        }

        Say(messages, "esriJobMessageTypeInformative", $"Fence: {fence}.");

        foreach (JsonObject said in (result?["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            messages.Add((JsonObject)said.DeepClone());
        }

        if (outcome.TimedOut)
        {
            throw new InvalidOperationException($"The tool ran past its {_settings.WallClock.TotalMinutes:0} minutes and was stopped.");
        }

        if (result is null || result["ok"]?.GetValue<bool>() != true)
        {
            // Where a task of the server's own broke is for its operator to read; a user's tool says its own.
            if (result?["trace"]?.GetValue<string>() is { Length: > 0 } trace)
            {
                RunBroke(trace);
            }

            string why = result?["error"]?.GetValue<string>()
                ?? (outcome.ErrorTail.Length > 0 ? outcome.ErrorTail[^Math.Min(400, outcome.ErrorTail.Length)..] : $"the run ended with code {outcome.ExitCode}");
            throw new InvalidOperationException(why);
        }

        return (result, fence);
    }

    /// <summary>
    /// Publishes a run's outputs, and withdraws every one already published when a later one fails: a run answers every
    /// output or leaves none of them behind (D-325 (d)).
    /// </summary>
    private async Task AllOrNoneAsync(
        JobRecord job, CancellationTokenSource publishing, Func<List<Func<Task>>, Task> publish, CancellationToken cancellation)
    {
        List<Func<Task>> withdraw = [];

        try
        {
            await publish(withdraw).ConfigureAwait(false);
        }
        catch (Exception failed)
        {
            foreach (Func<Task> undo in Enumerable.Reverse(withdraw))
            {
                try
                {
                    await undo().ConfigureAwait(false);
                }
                catch (Exception left) when (left is not OutOfMemoryException)
                {
                    RunFailed(job.Subject ?? "tool", $"an output published before the failure could not be withdrawn: {left.Message}");
                }
            }

            if (failed is OperationCanceledException && publishing.IsCancellationRequested && !cancellation.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"Publishing the tool's outputs ran past {_settings.WallClock.TotalMinutes:0} minutes and was stopped.");
            }

            throw;
        }
    }

    /// <summary>The most cells a raster input may have — 25 million, 200 MB as doubles (ADR-224 condition 2).</summary>
    internal const long RasterCellLimit = 25_000_000;

    /// <summary>
    /// The most values an image given to a run may have — its cells times its bands: 800 MB as doubles.
    /// </summary>
    internal const long RasterValueLimit = 100_000_000;

    /// <summary>
    /// An image service's bands, read at full resolution and written as <c>inputs/&lt;name&gt;.f64</c> — little-endian
    /// doubles, one band after another, row by row from the north — beside a header the runner turns into a GeoTIFF
    /// (ADR-224 condition 2, the raster twin of a layer's GeoJSON).
    /// </summary>
    /// <param name="name">The input's name, a plain file name.</param>
    /// <param name="folder">The image service's folder.</param>
    /// <param name="service">Its name.</param>
    /// <param name="directory">The run's directory.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="part">
    /// For the server's own tasks (ADR-376), the part to read in the image's reference, and the cells it may have: a coarser
    /// resolution of the image is read when the part has more. Null reads it whole.
    /// </param>
    /// <param name="rule">For the same, the mosaicRule its images are drawn by, or null.</param>
    private async Task<string> WriteRasterAsync(
        string name, string? folder, string service, string directory, CancellationToken cancellation, (Envelope Box, long Cells)? part = null,
        string? rule = null)
    {
        if (_coverages is null || _readers is null
            || await _coverages.FindAsync(folder, service, cancellation).ConfigureAwait(false) is not { } coverage)
        {
            throw new InvalidOperationException($"The image service given as {name} was removed after the run was submitted.");
        }

        // D-557: a mosaic is read as its service draws it with no mosaicRule and no time — its images in their own order,
        // ZOrder first (ADR-230 condition 5) — through the reader its exports use, as GenerateRaster reads one (D-520).
        (Graticula.Coverages.ICoverageReaderFactory drawn, string? refused) = await ImageServerEndpoints.MosaicReadersAsync(
            new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = _services },
            asked => asked == "mosaicRule" ? rule : null, coverage, _readers, coverage.Info.Extent, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            throw new InvalidOperationException(refused);
        }

        using Graticula.Coverages.ICoverageReader reader = await drawn.OpenAsync(coverage.Path, cancellation).ConfigureAwait(false);
        Graticula.Coverages.CoverageInfo info = reader.Info;
        int bands = info.Bands.Count;

        // The resolution read: the image's own, or the finest overview whose part is within the cells allowed.
        (int Level, int Width, int Height) read = (0, info.Width, info.Height);
        (int Left, int Top, int Width, int Height) window = (0, 0, info.Width, info.Height);

        if (part is { } wanted)
        {
            foreach ((int, int, int) level in (IEnumerable<(int, int, int)>)
                [read, .. info.Overviews.Select((o, i) => (i + 1, o.Width, o.Height))])
            {
                read = level;
                double across = info.Extent.Width / read.Width, down = info.Extent.Height / read.Height;
                int left = Math.Clamp((int)Math.Floor((wanted.Box.MinX - info.Extent.MinX) / across), 0, read.Width - 1);
                int right = Math.Clamp((int)Math.Ceiling((wanted.Box.MaxX - info.Extent.MinX) / across), left + 1, read.Width);
                int top = Math.Clamp((int)Math.Floor((info.Extent.MaxY - wanted.Box.MaxY) / down), 0, read.Height - 1);
                int bottom = Math.Clamp((int)Math.Ceiling((info.Extent.MaxY - wanted.Box.MinY) / down), top + 1, read.Height);
                window = (left, top, right - left, bottom - top);

                if ((long)window.Width * window.Height <= wanted.Cells)
                {
                    break;
                }
            }
        }

        long cells = (long)window.Width * window.Height;

        if (cells > RasterCellLimit || cells * bands > RasterValueLimit)
        {
            throw new InvalidOperationException(
                $"{name} is {window.Width:N0} by {window.Height:N0} cells with {bands} band{(bands == 1 ? string.Empty : "s")}, more than the {RasterCellLimit:N0} cells and "
                + $"{RasterValueLimit:N0} values a run is given.");
        }

        double cellWidth = info.Extent.Width / read.Width, cellHeight = info.Extent.Height / read.Height;
        string raw = Path.Combine("inputs", name + ".f64");

        await using (FileStream file = File.Create(Path.Combine(directory, raw)))
        {
            // A strip of rows at a time, so a large image is never held whole twice.
            int strip = Math.Max(1, 4_000_000 / Math.Max(1, window.Width * bands));
            byte[] buffer = [];

            for (int top = 0; top < window.Height; top += strip)
            {
                int rows = Math.Min(strip, window.Height - top);
                Graticula.Coverages.CoverageWindow held = await reader.ReadAsync(
                    read.Level, window.Left, window.Top + top, window.Width, rows, cancellation).ConfigureAwait(false);
                int count = window.Width * rows;

                if (buffer.Length != count * 8)
                {
                    buffer = new byte[count * 8];
                }

                for (int b = 0; b < bands; b++)
                {
                    for (int i = 0; i < count; i++)
                    {
                        BitConverter.TryWriteBytes(buffer.AsSpan(i * 8, 8), held.Samples[(i * held.Bands) + b]);
                    }

                    // Each band whole, one after another: this strip's place in its own band.
                    file.Position = ((b * cells) + ((long)top * window.Width)) * 8;
                    await file.WriteAsync(buffer.AsMemory(0, count * 8), cancellation).ConfigureAwait(false);
                }
            }
        }

        string header = Path.Combine("inputs", name + ".raster.json");
        Graticula.Coverages.BandInfo band = info.Bands[0];
        await File.WriteAllTextAsync(Path.Combine(directory, header), new JsonObject
        {
            ["data"] = raw.Replace('\\', '/'),
            ["width"] = window.Width,
            ["height"] = window.Height,
            ["left"] = info.Extent.MinX + (window.Left * cellWidth),
            ["top"] = info.Extent.MaxY - (window.Top * cellHeight),
            ["cellWidth"] = cellWidth,
            ["cellHeight"] = cellHeight,
            ["srid"] = info.Srid,
            // D-522: a NaN no-data as the string "NaN", which grapy's reader turns back into a float — a bare NaN is not
            // JSON, and JsonObject refuses to write one, so the run failed before the tool began.
            ["nodata"] = band.NoData is { } nd && !double.IsFinite(nd)
                ? JsonValue.Create(nd.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : JsonValue.Create(band.NoData),
            ["kind"] = band.Kind.ToString(),
            ["bands"] = bands,
        }.ToJsonString(), cancellation).ConfigureAwait(false);

        return header.Replace('\\', '/');
    }

    /// <summary>
    /// The largest GeoJSON a feature output is read from: it is parsed whole in this process, before the import's own
    /// limits apply (security review, 2026-10-30).
    /// </summary>
    internal const long LayerBytesLimit = 256L * 1024 * 1024;

    /// <summary>
    /// The name an output is published under when the caller gave none: the parameter's, shortened so the run's first
    /// digits always survive the 40-character limit — a long parameter name otherwise lost them, and every run after the
    /// first collided with it (security review, 2026-10-30).
    /// </summary>
    internal static string OutputName(string parameter, JobRecord job)
    {
        string named = ToolboxEndpoints.NameFor(parameter);
        return $"{(named.Length > 31 ? named[..31] : named)}_{job.Id.ToString("N")[..8]}".ToLowerInvariant();
    }

    /// <summary>A feature class the tool answered, as a hosted layer of the caller's, and its result parameter.</summary>
    /// <summary>Who submitted the run and from where, as the audit log names them (D-325 (c)); null for a run queued before.</summary>
    private readonly record struct Caller(string? Name, string? Address);

    private async Task<JsonObject> PublishAsync(
        JobRecord job, string parameter, string? named, string directory, Caller caller, List<Func<Task>> withdraw, CancellationToken cancellation)
    {
        JsonDocument document;

        await using (FileStream geojson = RunOutputs.Open(directory, parameter, ".geojson")
            ?? throw new InvalidOperationException($"The tool's {parameter} is not a plain file in its outputs, so it was not published."))
        {
            if (geojson.Length > LayerBytesLimit)
            {
                throw new InvalidOperationException(
                    $"The tool's {parameter} is {geojson.Length / (1024 * 1024)} MB of GeoJSON; a layer a tool answers is at most {LayerBytesLimit / (1024 * 1024)} MB.");
            }

            document = await JsonDocument.ParseAsync(geojson, cancellationToken: cancellation).ConfigureAwait(false);
        }

        using (document)
        {
            return await PublishAsync(job, parameter, named, document, caller, withdraw, cancellation).ConfigureAwait(false);
        }
    }

    private async Task<JsonObject> PublishAsync(
        JobRecord job, string parameter, string? named, JsonDocument document, Caller caller, List<Func<Task>> withdraw, CancellationToken cancellation)
    {
        if (!GeoJsonFeatures.TryRead(document.RootElement, ImportLimits.Default, out ImportedDataset? dataset, out string? bad))
        {
            throw new InvalidOperationException($"The tool's {parameter} could not be read back: {bad}");
        }

        return await PublishAsync(job, parameter, named, dataset!, null, caller, withdraw, cancellation).ConfigureAwait(false);
    }

    /// <summary>A layer or a table, published as the caller's, drawn as <paramref name="symbology"/> says when it says.</summary>
    private async Task<JsonObject> PublishAsync(
        JobRecord job, string parameter, string? named, ImportedDataset dataset, string? symbology, Caller caller, List<Func<Task>> withdraw,
        CancellationToken cancellation)
    {
        // The name the caller gave the output, or the parameter's with the job's first digits.
        string name = named ?? OutputName(parameter, job);
        // A service its owner made empty for this result (ADR-376 §5.13) was there before the run, so failing leaves it.
        bool before = await _layers.FindServiceAsync("hosted", name, cancellation).ConfigureAwait(false) is not null;
        ImportResult imported = await _importer.ImportAsync(dataset, name, cancellation).ConfigureAwait(false);
        PublishedLayerAddress? address = null;

        // Imported, then published: whatever of the two happened is undone if this output or a later one fails.
        withdraw.Add(async () =>
        {
            if (address is { } made)
            {
                await _catalog.UnpublishLayerAsync(made.Id, CancellationToken.None).ConfigureAwait(false);
            }

            await _importer.DropAsync(imported.SchemaName, imported.TableName, CancellationToken.None).ConfigureAwait(false);

            if (address is not null)
            {
                if (!before)
                {
                    await _catalog.DeleteServiceAsync(name, "hosted", CancellationToken.None).ConfigureAwait(false);
                }

                await AuditAsync(job, caller, "layer.tool-output-withdrawn", $"hosted/{name}", new { job = job.Id }, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        });

        Guid datastore = await HostedDataEndpoints.DatastoreIdAsync(_catalog, cancellation).ConfigureAwait(false);

        address = await _catalog.PublishLayerAsync(
            new LayerPublication(
                name,
                datastore,
                imported.SchemaName,
                imported.TableName,
                dataset.GeometryType is null ? null : "geom",
                "objectid",
                "objectid",
                imported.StoredSrid,
                dataset.GeometryType,
                SharingScope.Private,
                ServiceName: name,
                Folder: "hosted",
                Symbology: symbology),
            job.Owner,
            cancellation).ConfigureAwait(false);

        PublishedService service = await _layers.FindServiceAsync("hosted", name, cancellation).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"'{name}' was published and could not be found again.");

        // A feature output is audited as the import door's layer is, under the person's name (D-325 (c)).
        await AuditAsync(
            job, caller, "layer.tool-output", service.QualifiedName,
            new { job = job.Id, parameter, srid = imported.StoredSrid },
            cancellation).ConfigureAwait(false);

        return new JsonObject
        {
            ["paramName"] = parameter,
            ["dataType"] = "GPString",
            ["value"] = new JsonObject
            {
                ["url"] = $"/rest/services/{service.QualifiedName}/FeatureServer/0",
                ["itemId"] = PortalEndpoints.ItemIdOf(service, "FeatureServer"),
                ["name"] = name,
            },
        };
    }

    /// <summary>
    /// A raster the tool answered, as an image service of the caller's, and its result parameter — D-324.
    /// </summary>
    /// <remarks>
    /// <b>The file is where the server says, not where the tool does</b>: <c>outputs/&lt;parameter&gt;.tif</c> in the
    /// run's directory, which the tool could write to and so could have made anything; it is opened through no link
    /// (<see cref="RunOutputs"/>). What follows is the upload door's: <see cref="CoverageAdminEndpoints.PublishProducedAsync"/>.
    /// </remarks>
    private async Task<JsonObject> PublishRasterAsync(
        JobRecord job, string parameter, string? named, string directory, Caller caller, List<Func<Task>> withdraw, CancellationToken cancellation)
    {
        await using FileStream file = RunOutputs.Open(directory, parameter, ".tif")
            ?? throw new InvalidOperationException($"The tool's {parameter} is not a plain file in its outputs, so it was not published.");

        string name = named ?? OutputName(parameter, job);
        (PublishedCoverage? published, string? refusal) = await CoverageAdminEndpoints.PublishProducedAsync(
            _services, file, parameter, name, job.Owner, job.Id, cancellation, caller.Name, caller.Address).ConfigureAwait(false);

        if (published is null)
        {
            throw new InvalidOperationException($"The tool's {parameter} was not published: {refusal}");
        }

        withdraw.Add(async () =>
        {
            await CoverageAdminEndpoints.WithdrawProducedAsync(_services, published).ConfigureAwait(false);
            await AuditAsync(job, caller, "coverage.tool-output-withdrawn", published.QualifiedName, new { job = job.Id }, CancellationToken.None)
                .ConfigureAwait(false);
        });

        return new JsonObject
        {
            ["paramName"] = parameter,
            ["dataType"] = "GPRasterDataLayer",
            ["value"] = new JsonObject
            {
                ["url"] = $"/rest/services/{published.QualifiedName}/ImageServer",
                ["itemId"] = PortalEndpoints.CoverageItemId(published),
                ["name"] = name,
                ["format"] = "tif",
            },
        };
    }

    private Task AuditAsync(JobRecord job, Caller caller, string action, string resource, object detail, CancellationToken cancellation) =>
        _audit.RecordAsync(
            new AuditEvent(job.Owner, caller.Name ?? $"tool job {job.Id:N}", caller.Address, action, resource, JsonSerializer.Serialize(detail), true),
            cancellation);

    private async Task WatchForCancelAsync(Guid job, CancellationTokenSource stop, CancellationToken watching)
    {
        while (!watching.IsCancellationRequested)
        {
            await Task.Delay(CancelCheck, _clock, watching).ConfigureAwait(false);

            if (await _runs.FindAsync(job, watching).ConfigureAwait(false) is { CancelAsked: true })
            {
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    private static void Say(List<JsonObject> messages, string type, string description) =>
        messages.Add(new JsonObject { ["type"] = type, ["description"] = description });
}
