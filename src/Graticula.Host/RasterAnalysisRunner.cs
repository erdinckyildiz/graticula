using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Runs one <c>GenerateRaster</c> — ADR-325 §5.5: the chain computed block by block over the first input's grid, written
/// as a tiled GeoTIFF as the blocks come, and published as a new hosted image service of the member who asked.
/// </summary>
/// <remarks>
/// <para>
/// <b>Not a poller of its own.</b> <see cref="AnalysisRunner"/> claims the job, holds its lease, watches for the caller's
/// cancel and writes what the run answered; this is what it calls for a run of task
/// <see cref="RasterAnalysisEndpoints.Task"/>. A restart is therefore the analysis job's: the lease lapses and the store's
/// reclaim fails the run (<see cref="JobRerun.RefusedByTheStore"/>), and the half-written file it leaves is under the
/// tool-outputs directory in no catalogue entry.
/// </para>
/// <para>
/// <b>Memory is the block's, not the raster's.</b> Each block of <see cref="Block"/> × <see cref="Block"/> cells is read
/// with the margin the chain needs, computed, written and dropped.
/// </para>
/// </remarks>
internal sealed class RasterAnalysisRunner
{
    /// <summary>A block's side, and the file's tile's: one tile per block.</summary>
    public const int Block = 512;

    /// <summary>The suffix of an output still being written (ADR-325 §5.7).</summary>
    internal const string Writing = ".writing";

    /// <summary>Removes outputs a stopped server left half-written, a day or more ago — no run takes that long.</summary>
    internal static void SweepAbandoned(string directory)
    {
        foreach (string left in Directory.EnumerateFiles(directory, "*.tif" + Writing))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(left) < DateTime.UtcNow.AddDays(-1))
                {
                    File.Delete(left);
                }
            }
            catch (IOException)
            {
                // Another server's, still open: its own run removes it.
            }
            catch (UnauthorizedAccessException)
            {
                // Not this server's to remove.
            }
        }
    }

    private readonly IServiceProvider _services;
    private readonly IJobStore _jobs;

    /// <summary>Creates the runner.</summary>
    /// <param name="services">The server's services.</param>
    /// <param name="jobs">The job store, for progress.</param>
    public RasterAnalysisRunner(IServiceProvider services, IJobStore jobs)
    {
        _services = services;
        _jobs = jobs;
    }

    /// <summary>Runs the chain and publishes its result; answers the run's result parameters.</summary>
    /// <param name="job">The job.</param>
    /// <param name="plan">What the submission wrote (<see cref="RasterAnalysisEndpoints.PlanAsync"/>).</param>
    /// <param name="say">Adds a message to the job: its type and its words.</param>
    /// <param name="cancellation">The job's own stop: the caller's cancel, the server stopping, the lease lost.</param>
    /// <returns>The result parameters.</returns>
    public async Task<JsonObject> RunAsync(JobRecord job, JsonObject plan, Action<string, string> say, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(say);

        // ADR-395: a job has no request around it that would say which raster functions there are.
        using IDisposable functions = CustomRasterFunctions.Use(_services.GetRequiredService<RasterFunctions.CustomRasterRegistry>());

        ICoverageCatalog coverages = _services.GetRequiredService<ICoverageCatalog>();
        ICoverageReaderFactory readers = _services.GetRequiredService<ICoverageReaderFactory>();
        HostSettings settings = _services.GetRequiredService<HostSettings>();
        JsonObject sent = plan["sent"] as JsonObject ?? [];
        string output = plan["output"]!.GetValue<string>();

        // Read again from what was sent, by the one parser: the plan holds no second description of the chain.
        if (!RasterChain.TryParse(sent["rasterFunction"]?.GetValue<string>(), sent["functionArguments"]?.GetValue<string>(), out RasterChain? chain, out string? why))
        {
            throw new InvalidOperationException("The chain no longer reads: " + why);
        }

        List<PublishedCoverage> inputs = [];

        foreach (JsonNode? input in plan["inputs"]!.AsArray())
        {
            string? folder = input!["folder"]?.GetValue<string>();
            string service = input["service"]!.GetValue<string>();

            PublishedCoverage found = await coverages.FindAsync(folder, service, cancellation).ConfigureAwait(false) is { } c
                && c.ServiceId.ToString("N") == input["id"]!.GetValue<string>()
                    ? c
                    : throw new InvalidOperationException(
                        $"The image service '{(folder is null ? service : folder + "/" + service)}' was removed or replaced after the job was submitted.");
            inputs.Add(found);
        }

        List<ICoverageReader> opened = [];
        string directory = CoverageAdminEndpoints.ToolOutputsDirectory(settings);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{Guid.NewGuid():N}.tif");

        // ADR-325 §5.7: written under a name of its own and renamed when whole, so a server stopped mid-write leaves a
        // file the next run can tell from a finished one; such a file a day old is no run's any more.
        string writing = path + Writing;
        SweepAbandoned(directory);
        bool handed = false;

        try
        {
            foreach (PublishedCoverage input in inputs)
            {
                // D-520: a mosaic is read as its service draws it with no mosaicRule and no time — the composite of its
                // images in their own order, ZOrder first (ADR-230 condition 5) — through the same reader its exports use.
                (ICoverageReaderFactory drawn, string? refused) = await ImageServerEndpoints.MosaicReadersAsync(
                    new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = _services },
                    _ => null, input, readers, input.Info.Extent, cancellation).ConfigureAwait(false);

                if (refused is not null)
                {
                    throw new InvalidOperationException(refused);
                }

                opened.Add(await drawn.OpenAsync(input.Path, cancellation).ConfigureAwait(false));
            }

            if (!chain!.TryFit([.. opened.Select(r => r.Info.Bands)], out IReadOnlyList<BandInfo>? bands, out why))
            {
                throw new InvalidOperationException(why);
            }

            CoverageInfo first = opened[0].Info;
            RasterResampling method = Enum.TryParse(plan["resampling"]?.GetValue<string>(), out RasterResampling asked) ? asked : RasterResampling.Nearest;
            RasterGrid grid;
            (int, int, int, int) domain;

            if (plan["grid"] is JsonObject own)
            {
                // D-521: the grid context asked for — another reference, cell size or snap.
                int srid = own["srid"]!.GetValue<int>();
                grid = new RasterGrid(
                    own["left"]!.GetValue<double>(), own["top"]!.GetValue<double>(), own["pixelWidth"]!.GetValue<double>(),
                    own["pixelHeight"]!.GetValue<double>(), own["width"]!.GetValue<int>(), own["height"]!.GetValue<int>(), srid,
                    AxisOrder.IsGeographic(srid));
                JsonArray d = own["domain"]!.AsArray();
                domain = (d[0]!.GetValue<int>(), d[1]!.GetValue<int>(), d[2]!.GetValue<int>(), d[3]!.GetValue<int>());
            }
            else
            {
                JsonArray window = plan["window"]!.AsArray();
                int x0 = window[0]!.GetValue<int>(), y0 = window[1]!.GetValue<int>(), x1 = window[2]!.GetValue<int>(), y1 = window[3]!.GetValue<int>();
                grid = new(
                    first.Extent.MinX + (x0 * first.PixelWidth),
                    first.Extent.MaxY - (y0 * first.PixelHeight),
                    first.PixelWidth,
                    first.PixelHeight,
                    x1 - x0,
                    y1 - y0,
                    first.Srid,
                    AxisOrder.IsGeographic(first.Srid));
                domain = (-x0, -y0, first.Width - x0, first.Height - y0);
            }

            // D-521: an input in another reference is carried onto the grid as it is read, block by block; every input is
            // sampled by the run's resampling method where its cells are not the grid's.
            IProjector projector = _services.GetRequiredService<IProjector>();
            IRasterSource[] sources = [.. opened.Select(r => r.Info.Srid == grid.Srid
                ? (IRasterSource)new RasterGridSource(r, grid, method)
                : new WarpedGridSource(r, grid, projector, method))];

            (SampleKind kind, double? noData) = OutputType(bands!);
            say("esriJobMessageTypeInformative",
                $"{string.Join(" over ", chain.Names)} over {string.Join(", ", inputs.Select(i => i.QualifiedName))}: "
                + $"{grid.Width.ToString(CultureInfo.InvariantCulture)} × {grid.Height.ToString(CultureInfo.InvariantCulture)} cells, "
                + $"{bands!.Count.ToString(CultureInfo.InvariantCulture)} band{(bands.Count == 1 ? string.Empty : "s")}, {kind}.");

            await using (FileStream file = new(writing, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            {
                TiledGeoTiffWriter writer = new(
                    file, grid.Width, grid.Height, bands.Count, kind, Block, grid.Left, grid.Top, grid.PixelWidth, grid.PixelHeight,
                    grid.Srid, grid.Geographic, noData);
                int total = writer.TilesAcross * writer.TilesDown, done = 0, reported = 0;

                for (int row = 0; row < writer.TilesDown; row++)
                {
                    for (int column = 0; column < writer.TilesAcross; column++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int x = column * Block, y = row * Block;
                        int width = Math.Min(Block, grid.Width - x), height = Math.Min(Block, grid.Height - y);

                        CoverageWindow block = await chain.ComputeAsync(sources, grid, domain, x, y, width, height, cancellation)
                            .ConfigureAwait(false);
                        writer.WriteTile(column, row, block);

                        int percent = (int)(++done * 95L / total);

                        if (percent >= reported + 5)
                        {
                            reported = percent;
                            await _jobs.ProgressAsync(job.Id, percent, cancellation).ConfigureAwait(false);
                        }
                    }
                }

                writer.Finish();
            }

            foreach (ICoverageReader reader in opened)
            {
                reader.Dispose();
            }

            opened.Clear();

            File.Move(writing, path);
            JsonObject? caller = plan["caller"] as JsonObject;
            handed = true;

            // Past here a cancel is too late: the file is whole and named, and a cancel landing inside the publish would
            // finish the job as Cancelled beside an image service it had made (D-524). So the publish is not cancellable.
            (PublishedCoverage? published, string? refusal) = await CoverageAdminEndpoints.PublishWrittenAsync(
                _services, path, output, output, job.Owner, job.Id, RasterAnalysisEndpoints.CellLimit, "coverage.raster-analysis",
                CancellationToken.None, caller?["name"]?.GetValue<string>(), caller?["address"]?.GetValue<string>()).ConfigureAwait(false);

            if (published is null)
            {
                throw new InvalidOperationException($"The result was not published: {refusal}");
            }

            // ADR-325 §5.7: into the caller's folder when they named one; checked as theirs when submitted.
            if (plan["folder"]?.GetValue<string>() is { } folderText && Guid.TryParse(folderText, out Guid folderId)
                && await _services.GetRequiredService<IContentFolderStore>().FindAsync(folderId, CancellationToken.None).ConfigureAwait(false) is { } held
                && held.Owner == job.Owner)
            {
                await _services.GetRequiredService<IContentFolderStore>()
                    .MoveServiceAsync(published.ServiceId, folderId, CancellationToken.None).ConfigureAwait(false);
            }

            // ADR-325 §5.12: the item the portal promised for this output now stands for what was made.
            if (plan["reservation"]?.GetValue<string>() is { } promised)
            {
                RasterOutputReservations reservations = _services.GetRequiredService<RasterOutputReservations>();

                // What its owner wrote on the promised item, given to the item that now exists.
                if (reservations.Find(promised, job.Owner)?.Details is { } details)
                {
                    await PortalEndpoints.ApplyDetailsAsync(
                        details, published.ServiceName, _services.GetRequiredService<Graticula.Platform.Admin.IAdminCatalog>(), CancellationToken.None)
                        .ConfigureAwait(false);
                }

                reservations.Fulfil(promised, published.QualifiedName);
            }

            say("esriJobMessageTypeInformative", $"Written as the image service {published.QualifiedName}.");

            return new JsonObject
            {
                [RasterAnalysisEndpoints.Result] = new JsonObject
                {
                    ["paramName"] = RasterAnalysisEndpoints.Result,
                    ["dataType"] = "GPString",
                    ["value"] = new JsonObject
                    {
                        // ADR-325 §5.12: the item the portal promised, when there was one, as ArcGIS answers it: the
                        // placeholder a client made is the result, and a client told another id deletes its placeholder.
                        ["itemId"] = plan["reservation"]?.GetValue<string>() ?? PortalEndpoints.CoverageItemId(published),

                        // A path, given its origin when it is read (AnalysisEndpoints.ResultAnswerAsync).
                        ["url"] = $"/rest/services/{published.QualifiedName}/ImageServer",
                    },
                },
            };
        }
        finally
        {
            foreach (ICoverageReader reader in opened)
            {
                reader.Dispose();
            }

            if (!handed)
            {
                // Stopped, cancelled or failed while writing: the half-written file goes, in no catalogue entry.
                try
                {
                    File.Delete(writing);
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // Under the server's own name, in a directory it sweeps with every withdrawn output.
                }
            }
        }
    }

    /// <summary>
    /// The no-data value a float result is written with where the chain says NaN: the lowest 32-bit float, which is what
    /// ArcGIS's own float rasters carry, and a number — an image service's document says its no-data value in JSON, which
    /// has no NaN (D-522).
    /// </summary>
    internal const double FloatNoData = float.MinValue;

    /// <summary>
    /// What the file's values are written as — ADR-325 §5.6: the result bands' own type and no-data value, except that a
    /// no-data value of NaN becomes <see cref="FloatNoData"/>, and an integer band with one (a clip of an image that had
    /// none) is written as 32-bit floats, which hold every 8- and 16-bit value exactly.
    /// </summary>
    internal static (SampleKind Kind, double? NoData) OutputType(IReadOnlyList<BandInfo> bands)
    {
        BandInfo band = bands[0];
        bool integer = band.Kind is SampleKind.Unsigned8 or SampleKind.Signed16 or SampleKind.Unsigned16 or SampleKind.Signed32;

        if (band.NoData is { } nd && double.IsNaN(nd))
        {
            return (integer ? SampleKind.Real32 : band.Kind, FloatNoData);
        }

        return (band.Kind, band.NoData);
    }
}
