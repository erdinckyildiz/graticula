using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Linq;
using Graticula.Coverages;
using Graticula.Raster.Tiff;
using OSGeo.OGR;
using OSGeo.OSR;
using Dataset = OSGeo.GDAL.Dataset;
using Gdal = OSGeo.GDAL.Gdal;
using GdalConst = OSGeo.GDAL.GdalConst;
using GdalVectorTranslateOptions = OSGeo.GDAL.GDALVectorTranslateOptions;

namespace Graticula.Import.Reader;

/// <summary>
/// Reads a File Geodatabase, in a process that is not the one serving requests.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-037] §5a.</b> That ADR first chose a Python worker to avoid writing a `.gdb` parser, while
/// accepting GDAL — which is the only thing that made writing one necessary. Reversed the same day:
/// .NET needs a binding rather than a parser, and a second language runtime buys nothing. Measured on
/// the owner's own geodatabases at 0.06 s against the Python worker's 0.29 s for the same layer.
/// </para>
/// <para>
/// <b>A separate process for the same reason `Graticula.Overlay.Worker` is one, and it is not the same
/// reason as before.</b> The overlay worker exists because an adversarial input cost 153 seconds and
/// 16.7 GB and could not be interrupted. This one exists because it parses a file somebody else chose:
/// [ADR-009] §2.2's words for keeping GDAL out of the serving process are that it *"removes an
/// untrusted-file parser from the process that serves public requests"*, and with the package in the
/// server image a child process is what keeps that true.
/// </para>
/// <para>
/// <b>The contract is one JSON request per line on stdin, one response per line on stdout</b> — the
/// same as the overlay worker's, so the host's pattern for spawning, bounding and killing needs no
/// second shape. Diagnostics go to stderr, which the host leaves attached so a GDAL message reaches
/// its log instead of vanishing. There is no cooperative deadline: the host owns the kill, because a
/// process that could be trusted to stop on request would not need to be separate.
/// </para>
/// <para>
/// <b>Nothing is unpacked.</b> `/vsizip/` reads inside the archive member by member, measured against
/// three real geodatabases — so a `.gdb.zip` needs one scratch file at its transferred size and no
/// expansion on our disk.
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>What every answer carries, so a reader never has to infer success.</summary>
    private static readonly JsonSerializerOptions Wire = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static int Main()
    {
        // <b>Once, before anything else.</b> `Configure` is what points the binding at the native
        // payload beside this program (ADR-254); without it every driver is absent and the failure reads
        // as *this archive is not a geodatabase* rather than *GDAL is not loaded*.
        GdalNative.Configure();

        // GDAL writes to stderr through its own handler; routing it through ours keeps the two streams
        // honest — stdout stays the contract, stderr stays the diagnosis.
        Gdal.PushErrorHandler(new Gdal.GDALErrorHandlerDelegate(OnGdalMessage));

        string? line;

        while ((line = Console.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using JsonDocument request = JsonDocument.Parse(line);

                object? answered = Run(request.RootElement);

                // <b>`null` means the operation wrote its own lines.</b> `features` streams and ends with
                // its own trailer; answering again would put a second object after it and the host reads
                // until the trailer.
                if (answered is not null)
                {
                    Answer(answered);
                }
            }
            catch (Exception failed)
            {
                // <b>A failure is an answer, not an exit.</b> The host has a job row to write a reason
                // into, and a process that died silently would leave it saying only *failed* — which
                // `IJobStore` refuses precisely because nobody can act on it.
                Console.Error.WriteLine(failed);

                Answer(new { ok = false, error = $"{failed.GetType().Name}: {failed.Message}" });
            }
        }

        return 0;
    }

    /// <summary>Runs one request.</summary>
    private static object? Run(JsonElement request)
    {
        string operation = request.TryGetProperty("op", out JsonElement op)
            ? op.GetString() ?? string.Empty
            : string.Empty;

        return operation switch
        {
            // <b>What this build actually carries — [D-88](../../docs/architecture-debt.md).</b>
            // That row's second part asks for the driver set enumerated with its licences,
            // because GDAL's own `LICENSE.TXT` is a bill of materials — an MIT-style core
            // beside BSD, public-domain, **Apache-2.0 Esri** components, ISC, Info-ZIP and
            // Qhull — so *"GDAL is MIT"* must not be written as a finding. The licences are
            // read from that file; **which of them apply depends on which drivers were built
            // in**, and only the build can say. So it says.
            //
            // <b>Asked rather than assumed, because the payload is a package version.</b> The
            // native set arrives with deploy/gdal/gdal-natives.lock.json and changes when it does; a
            // list written into a document beside it would be right until the next upgrade.
            "drivers" => new
            {
                gdal = Gdal.VersionInfo("RELEASE_NAME"),
                vector = Enumerable.Range(0, Ogr.GetDriverCount())
                    .Select(i => Ogr.GetDriver(i).GetName())
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray(),
                raster = Enumerable.Range(0, Gdal.GetDriverCount())
                    .Select(i => Gdal.GetDriver(i).ShortName)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray(),
            },

            // <b>A liveness answer, because the host needs one before it trusts a new process.</b>
            // `GeometryWorkerPool` gives a worker a window to become responsive, and an import is a bad
            // first request to discover a missing native payload with.
            "ping" => new
            {
                ok = true,
                gdal = Gdal.VersionInfo("RELEASE_NAME"),
                drivers = new
                {
                    openFileGdb = Ogr.GetDriverByName("OpenFileGDB") is not null,
                },

                // <b>Its own place in the scheduler's order, reported so the parent's setting is
                // observable.</b> [D-94](../../docs/architecture-debt.md): the host puts this process
                // below normal so an import loses to the requests the server is answering. A setting
                // nothing can see is a setting that quietly stops being applied, and this is the only
                // vantage point from which it is a fact rather than a line of code.
                priority = System.Diagnostics.Process.GetCurrentProcess().PriorityClass.ToString(),
            },

            "layers" => Layers(Text(request, "archive"), Encoding(request)),

            // <b>`convert`, the GeoParquet copy of a layer Q-74 chose, was retired on 2026-11-01 (ADR-254).</b> Nothing
            // had sent it since ADR-038 moved features onto this pipe as NDJSON, and the Parquet driver is a GDAL plugin
            // that brings Arrow with Azure and Google Cloud storage clients and a tracing library into the image. One fewer operation an
            // archive can reach is ADR-037 condition 3's direction.

            // <b>`features` writes many lines and returns nothing, which is why it is handled here
            // rather than through `Answer`.</b> ADR-038 §5: the features cross as newline-delimited
            // JSON on the pipe these two processes already have, because both ends are .NET now and
            // GeoParquet was chosen for a Python endpoint that no longer exists.
            "features" => Features(
                Text(request, "archive"), Text(request, "layer"), Encoding(request)),

            // <b>ADR-213 condition 2: a feature class's attachments, as attachments.</b> A geodatabase keeps them in a
            // class beside it — `<class>__ATTACH` — whose rows name their feature by its GlobalID or its object id, and
            // whose `DATA` is the file. Streamed like `features`, a line per file, because a layer of photographs is
            // the one table in an archive that is mostly bytes.
            "attachments" => Attachments(
                Text(request, "archive"), Text(request, "layer"), Text(request, "parent"), Encoding(request)),

            // <b>ADR-213 condition 3: the archive's relationship classes</b>, through GDAL's relationship API (3.6+), which
            // reads them from the geodatabase's own catalogue so this process need not — ADR-013 §3 keeps Esri's system
            // tables out of this repository's reading.
            "relationships" => Relationships(Text(request, "archive"), Encoding(request)),

            // <b>A geodatabase this repository can commit to a test rather than to git —
            // [D-95](../../docs/architecture-debt.md), [Q-138](../../docs/open-questions.md),
            // owner decision 2026-09-03.</b> Nothing automated read a *valid* archive: the only
            // test walked the pipeline with four empty files and asserted the refusal. The
            // corpus that would have tested the read path is the owner's client data, and a
            // public-domain File Geodatabase would put somebody else's bytes and a data licence
            // into a repository that is given away. So the fixture is built here, from geometry
            // this project already generates, by the same GDAL the reader uses.
            //
            // <b>The cost is stated rather than hidden, and it is the one Q-138 named.</b> This
            // tests that the reader reads what **GDAL's own writer** produces, not what Esri's
            // does — and most of the format risk lives in that difference. It is still a long
            // way from *no test reads a valid archive at all*: field types, geometry, encoding
            // and the multi-layer case are all exercised end to end, and a regression in the
            // reader is found by the suite rather than by a person.
            //
            // <b>In the reader because GDAL is in the reader.</b> The alternative was a test
            // project carrying its own hundred megabytes of native payload, or a second tool
            // with the same dependency — one more place for the version to drift from the one
            // that does the reading.
            "fixture" => Fixture(request),

            // <b>ADR-107: a layer taken away as a GeoPackage, a zipped shapefile's folder or a workbook.</b> The host
            // writes the rows as GeoJSON in the layer's own reference and names it; this translates, so GDAL stays
            // out of the serving process as ADR-009 §2.2 keeps it.
            //
            // <b>`append` (ADR-106's job, 2026-09-30) adds the layer to an output that already exists</b> instead of
            // making it, so several layers of one service can leave as one GeoPackage, File Geodatabase, KML or
            // workbook. Absent, the request is what ADR-107's route has always sent.
            // <b>ADR-112: a CSV or an Excel sheet with X and Y (or WKT) turned into GeoJSON</b>, which `layers` and
            // `features` then read as they read a shapefile. The coordinates are left as they are; the host says which
            // reference they are in.
            "tabular" => Tabular(
                Text(request, "in"), Text(request, "out"),
                request.TryGetProperty("x", out JsonElement xs) ? xs.GetString() : null,
                request.TryGetProperty("y", out JsonElement ys) ? ys.GetString() : null,
                request.TryGetProperty("geometryOptional", out JsonElement optional) && optional.ValueKind == JsonValueKind.True),

            // ADR-106 conditions 1 and 2: `domains`, when sent, are written into a GeoPackage or File Geodatabase as
            // domains and each listed field is pointed at its own.
            "export" => Export(
                Text(request, "in"), Text(request, "out"), Text(request, "format"), Text(request, "layer"),
                request.TryGetProperty("append", out JsonElement append) && append.ValueKind == JsonValueKind.True,
                request.TryGetProperty("domains", out JsonElement domains) && domains.ValueKind == JsonValueKind.Array
                    ? domains
                    : null,
                request.TryGetProperty("table", out JsonElement table) && table.ValueKind == JsonValueKind.True),


            // ADR-378: tables and measured lines, written into a File Geodatabase field by field.
            "tables" => TableWriter.Write(Text(request, "in"), Text(request, "out")),

            // ADR-157: imagery in a format the server does not read itself, written as the GeoTIFFs it does.
            "raster" => Raster(Text(request, "in"), Text(request, "out"),
                request.TryGetProperty("variable", out JsonElement variable) ? variable.GetString() : null,
                request.TryGetProperty("name", out JsonElement named) ? named.GetString() : null),

            // <b>ADR-009 condition 1: a GeoTIFF opened here first, by the parser the server reads it with.</b> Not
            // GDAL: a file GDAL reads cleanly can still be one the server's own parser dies on, and that parser is
            // the one whose failure would be the serving process's.
            "tiff" => Tiff(Text(request, "path"),
                request.TryGetProperty("maximumSide", out JsonElement side) ? side.GetInt32() : int.MaxValue,
                request.TryGetProperty("maximumPixels", out JsonElement pixels) ? pixels.GetInt64() : long.MaxValue),

            // <b>D-295: an image's overviews built here, by the builder the server used to run itself.</b> The build
            // decodes every block of a file a stranger chose — ADR-148's pass over a registered image — so a defect in a
            // block the door did not decode is met in this process, which the host kills and counts, and not in the one
            // serving every other layer.
            "pyramid" => Pyramid(Text(request, "path")),

            // <b>ADR-268: a PDF's first page, drawn by PDFium, as the picture of a document its owner gave none.</b> Here
            // for the same reason as `tiff`: the PDF is a stranger's, and its parser's failure is this process's.
            "pdfpage" => PdfFirstPage.Draw(Text(request, "path"),
                request.TryGetProperty("width", out JsonElement across) ? across.GetInt32() : 600,
                request.TryGetProperty("maximumBytes", out JsonElement most) ? most.GetInt64() : 64L << 20),

            _ => throw new ArgumentException(
                $"'{operation}' is not an operation. This reader answers 'ping', 'layers', "
                + "'features', 'fixture', 'export', 'tabular', 'raster', 'tiff', 'pyramid' and 'pdfpage'."),
        };
    }

    /// <summary>
    /// A raster in any format this build reads — JPEG 2000, NetCDF, HDF, ERDAS Imagine, ASCII grids — written as tiled,
    /// deflated GeoTIFFs in a directory: ADR-157. A file of subdatasets, as NetCDF and HDF are, gives every variable with
    /// two dimensions of space, or the one named (ADR-159). A NetCDF variable whose bands are steps along its other
    /// dimensions — time, depth, a pressure level — gives a GeoTIFF a band, each with its variable and its dimensions'
    /// values, and its time as a date (ADR-153): a multidimensional mosaic the server chooses among.
    /// </summary>
    private static object Raster(string source, string directory, string? variable, string? name)
    {
        using Dataset? opened = Gdal.Open(source, OSGeo.GDAL.Access.GA_ReadOnly);

        if (opened is null)
        {
            return new { ok = false, error = "GDAL cannot read it as a raster." };
        }

        string stem = name is { Length: > 0 } ? Path.GetFileNameWithoutExtension(name) : Path.GetFileNameWithoutExtension(source);
        List<string> variables = [.. (opened.GetMetadata("SUBDATASETS") ?? [])
            .Where(m => m.Contains("_NAME=", StringComparison.Ordinal))
            .Select(m => m[(m.IndexOf('=', StringComparison.Ordinal) + 1)..])];
        List<(string? Variable, Dataset Data, bool Owned)> sets = [];

        try
        {
            if (opened.RasterCount == 0 && variables.Count > 0)
            {
                List<string> chosen = variable is { Length: > 0 }
                    ? [.. variables.Where(v => v.EndsWith(":" + variable, StringComparison.Ordinal))]
                    : variables;

                if (chosen.Count == 0)
                {
                    return new
                    {
                        ok = false,
                        error = $"It has no variable '{variable}'. It has: {string.Join(", ", variables.Select(v => v.Split(':')[^1]))}.",
                    };
                }

                foreach (string one in chosen)
                {
                    // A variable that is not a grid — a list of times, a bounds array — has no two dimensions of space.
                    if (Gdal.Open(one, OSGeo.GDAL.Access.GA_ReadOnly) is { RasterXSize: > 1, RasterYSize: > 1 } grid)
                    {
                        sets.Add((one.Split(':')[^1].Trim('"'), grid, true));
                    }
                }
            }
            else
            {
                // One variable read straight from the file: NetCDF names it on each band.
                string? named = opened.RasterCount == 0 ? null : (opened.GetRasterBand(1).GetMetadata("") ?? [])
                    .FirstOrDefault(m => m.StartsWith("NETCDF_VARNAME=", StringComparison.Ordinal))?.Split('=', 2)[1];
                sets.Add((opened.GetDriver().ShortName == "netCDF" ? named : null, opened, false));
            }

            if (sets.Count == 0 || sets.All(s => s.Data.RasterCount == 0))
            {
                return new { ok = false, error = "It holds no raster bands." };
            }

            List<object> images = [];

            foreach ((string? varName, Dataset dataset, _) in sets)
            {
                string projection = dataset.GetProjectionRef() ?? string.Empty;
                double[] transform = new double[6];
                dataset.GetGeoTransform(transform);

                if (projection.Length == 0 && transform[1] > 0 && Math.Abs(transform[0]) <= 360 && Math.Abs(transform[3]) <= 90)
                {
                    // A grid of longitudes and latitudes that names no datum, as many NetCDF files are, is WGS 84.
                    projection = "EPSG:4326";
                }

                if (projection.Length == 0)
                {
                    return new { ok = false, error = "It carries no coordinate system, so this server cannot say where it is." };
                }

                string[] metadata = dataset.GetMetadata("") ?? [];
                string Meta(string key) => metadata.FirstOrDefault(m => m.StartsWith(key + "=", StringComparison.Ordinal))?.Split('=', 2)[1] ?? string.Empty;

                // The dimensions beyond space: NETCDF_DIM_EXTRA={time,depth}.
                string[] extra = [.. Meta("NETCDF_DIM_EXTRA").Trim('{', '}').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                string? timeDimension = extra.FirstOrDefault(d => d.Equals("time", StringComparison.OrdinalIgnoreCase)
                    || Meta(d + "#units").Contains(" since ", StringComparison.Ordinal));
                (DateTimeOffset Origin, double PerUnit)? origin = timeDimension is null ? null : TimeOrigin(Meta(timeDimension + "#units"));
                string[] common = ["-of", "GTiff", "-co", "TILED=YES", "-co", "COMPRESS=DEFLATE", "-co", "BIGTIFF=IF_SAFER", "-a_srs", projection];
                bool sliced = extra.Length > 0 && dataset.RasterCount > 1;

                if (!sliced)
                {
                    string target = Path.Combine(directory, $"{Guid.NewGuid():N}.tif");
                    Translate(dataset, target, common);
                    images.Add(new { path = target, name = varName is null ? stem : $"{stem} {varName}", acquired = (string?)null, variable = varName, dimensions = (object?)null });
                    continue;
                }

                for (int band = 1; band <= dataset.RasterCount; band++)
                {
                    string[] bandMeta = dataset.GetRasterBand(band).GetMetadata("") ?? [];
                    Dictionary<string, double> dimensions = [];

                    foreach (string dimension in extra)
                    {
                        string? raw = bandMeta.FirstOrDefault(m => m.StartsWith($"NETCDF_DIM_{dimension}=", StringComparison.Ordinal))?.Split('=', 2)[1];

                        if (raw is not null && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        {
                            dimensions[dimension] = v;
                        }
                    }

                    DateTimeOffset? when = timeDimension is not null && origin is { } o && dimensions.TryGetValue(timeDimension, out double t)
                        ? o.Origin.AddSeconds(t * o.PerUnit) : null;
                    string target = Path.Combine(directory, $"{Guid.NewGuid():N}.tif");
                    Translate(dataset, target, [.. common, "-b", band.ToString(CultureInfo.InvariantCulture)]);
                    string others = string.Join(" ", dimensions.Where(d => d.Key != timeDimension)
                        .Select(d => FormattableString.Invariant($"{d.Key}={d.Value:G6}")));
                    images.Add(new
                    {
                        path = target,
                        name = string.Join(" ", new[] { stem, varName, when?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), others }
                            .Where(p => !string.IsNullOrEmpty(p))),
                        acquired = when?.ToString("O", CultureInfo.InvariantCulture),
                        variable = varName,
                        dimensions = (object?)dimensions.Where(d => d.Key != timeDimension).ToDictionary(d => d.Key, d => d.Value),
                    });
                }
            }

            return new { ok = true, driver = opened.GetDriver().ShortName, images };
        }
        finally
        {
            foreach ((_, Dataset data, bool owned) in sets)
            {
                if (owned)
                {
                    data.Dispose();
                }
            }
        }
    }

    private static void Translate(Dataset dataset, string target, string[] options)
    {
        using OSGeo.GDAL.GDALTranslateOptions translate = new(options);
        using Dataset? written = Gdal.wrapper_GDALTranslate(target, dataset, translate, null, null);

        if (written is null)
        {
            throw new InvalidOperationException($"GDAL could not write {Path.GetFileName(target)}: {Gdal.GetLastErrorMsg()}");
        }
    }

    /// <summary>A CF time's origin and seconds per unit, from <c>days since 1970-01-01</c> and the like.</summary>
    private static (DateTimeOffset Origin, double SecondsPerUnit)? TimeOrigin(string units)
    {
        string[] parts = units.Split(" since ", 2, StringSplitOptions.TrimEntries);

        if (parts.Length != 2)
        {
            return null;
        }

        double? per = parts[0].ToLowerInvariant() switch
        {
            "seconds" or "second" or "s" => 1,
            "minutes" or "minute" => 60,
            "hours" or "hour" or "h" => 3600,
            "days" or "day" or "d" => 86_400,
            _ => null,
        };

        return per is { } seconds && DateTimeOffset.TryParse(parts[1].Replace(' ', 'T').TrimEnd('Z') + (parts[1].Contains('+', StringComparison.Ordinal) ? string.Empty : "Z"),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset origin)
            ? (origin, seconds)
            : null;
    }


    /// <summary>
    /// Writes a small File Geodatabase, for a test that needs a valid one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two layers, because one would not test the case that matters.</b> A geodatabase holds
    /// many, and [ADR-038](../../docs/adr/ADR-038-how-a-geodatabase-becomes-a-service.md) turns
    /// each into a layer of one service — so a fixture with a single layer would leave the
    /// multi-layer path unexercised, which is the path the owner's archives actually take.
    /// </para>
    /// <para>
    /// <b>A field of each kind the importer infers.</b> Text, integer, real and date, because
    /// what a reader gets wrong is types rather than coordinates, and a fixture with one string
    /// column would pass while the inference was broken.
    /// </para>
    /// <para>
    /// <b>Points and polygons, in EPSG:4326.</b> Two geometry kinds so the geometry-type
    /// declaration is exercised on both sides, and a reference the whole product understands so
    /// that a failure is about the archive rather than about a projection.
    /// </para>
    /// </remarks>
    /// <param name="request">Carries <c>path</c>, the directory to create.</param>
    /// <returns>What was written.</returns>
    private static object Fixture(JsonElement request)
    {
        string path = request.TryGetProperty("path", out JsonElement given)
            ? given.GetString() ?? string.Empty
            : string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("'fixture' needs a 'path' to write the geodatabase to.");
        }

        OSGeo.OGR.Driver driver = Ogr.GetDriverByName("OpenFileGDB")
            ?? throw new InvalidOperationException(
                "This build has no OpenFileGDB driver, so it cannot write a geodatabase. "
                + "GDAL has been able to since 3.6; ask 'ping' what this one carries.");

        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        int written = 0;

        using (DataSource made = driver.CreateDataSource(path, []))
        {
            SpatialReference wgs84 = new(null);
            wgs84.ImportFromEPSG(4326);

            written += Write(made, wgs84, "places", wkbGeometryType.wkbPoint);
            written += Write(made, wgs84, "parcels", wkbGeometryType.wkbPolygon);

            // ADR-213: a table, and the attachments of `places`, which an archive from ArcGIS Pro carries beside it.
            written += Visits(made);
            Attachments(made);

            made.FlushCache();
        }

        Bound(path);
        Contingent(path);

        return new { path, layers = 2, tables = 1, attachments = FixtureAttachments.Length, features = written };
    }

    /// <summary>The files the fixture attaches to <c>places</c>: by object id, the first place twice and the third once.</summary>
    private static readonly (int Place, string Name, string Text)[] FixtureAttachments =
    [
        (1, "first.txt", "the first place"),
        (1, "again.txt", "the first place, again"),
        (3, "third.txt", "the third place"),
    ];

    /// <summary>A table with no geometry beside the fixture's layers — ADR-213.</summary>
    private static int Visits(DataSource into)
    {
        Layer visits = into.CreateLayer("visits", null, wkbGeometryType.wkbNone, []);

        foreach ((string field, FieldType type) in new[] { ("place", FieldType.OFTString), ("minutes", FieldType.OFTInteger) })
        {
            using FieldDefn defined = new(field, type);
            visits.CreateField(defined, 1);
        }

        int written = 0;

        foreach ((string place, int minutes) in new[] { ("places 1", 20), ("places 1", 5), ("places 2", 45) })
        {
            using Feature feature = new(visits.GetLayerDefn());
            feature.SetField("place", place);
            feature.SetField("minutes", minutes);
            visits.CreateFeature(feature);
            written++;
        }

        visits.SyncToDisk();
        return written;
    }

    /// <summary>
    /// <c>places__ATTACH</c>, as ArcGIS names a feature class's attachment table, keyed by <c>REL_OBJECTID</c> — ADR-213
    /// condition 2. The files are text, so a test reads them back by eye as well as by byte.
    /// </summary>
    private static void Attachments(DataSource into)
    {
        Layer attach = into.CreateLayer("places__ATTACH", null, wkbGeometryType.wkbNone, []);

        foreach ((string field, FieldType type) in new[]
        {
            ("REL_OBJECTID", FieldType.OFTInteger), ("CONTENT_TYPE", FieldType.OFTString),
            ("ATT_NAME", FieldType.OFTString), ("DATA", FieldType.OFTBinary),
        })
        {
            using FieldDefn defined = new(field, type);
            attach.CreateField(defined, 1);
        }

        foreach ((int place, string name, string text) in FixtureAttachments)
        {
            using Feature feature = new(attach.GetLayerDefn());
            feature.SetField("REL_OBJECTID", place);
            feature.SetField("CONTENT_TYPE", "text/plain");
            feature.SetField("ATT_NAME", name);
            feature.SetFieldBinaryFromHexString("DATA", System.Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(text)));
            attach.CreateFeature(feature);
        }

        attach.SyncToDisk();
    }

    /// <summary>
    /// Gives the fixture's <c>count</c> field on <c>places</c> a range domain — ADR-065.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A range and not a list, because a range is what this binding can write.</b> GDAL's C#
    /// binding creates a range domain and cannot create a coded-value one, and the OGR data source that
    /// wrote the layers cannot add a domain at all — so the archive is reopened as a GDAL dataset, the
    /// domain added there, and the field altered to name it. What the import then reads is the
    /// <c>GPRangeDomain2</c> item GDAL's writer puts in <c>GDB_Items</c>, which is the path an
    /// Esri-written archive's domains take too. A coded-value list read from an Esri-written archive was
    /// measured by hand against GDAL's own <c>Domains.gdb</c> test archive, and is recorded in ADR-065
    /// rather than committed, for Q-138's reason.
    /// </para>
    /// <para>
    /// <b>0 to 100, and every value the fixture writes is inside it</b> (3 to 15), so the import is
    /// tested carrying a domain rather than tripping over one.
    /// </para>
    /// </remarks>
    private static void Bound(string path)
    {
        // `ALTER_DOMAIN_FLAG`, which the binding does not name: GDAL's ogr_core.h gives it as 64.
        const int AlterDomain = 64;

        using Dataset opened = Gdal.OpenEx(path, (uint)(GdalConst.OF_VECTOR | GdalConst.OF_UPDATE), null, null, null)
            ?? throw new InvalidOperationException($"GDAL could not reopen the fixture it just wrote at '{path}'.");

        using FieldDomain visits = Ogr.CreateRangeFieldDomain(
            "Visits", "How many visits a place has had", FieldType.OFTInteger, FieldSubType.OFSTNone,
            0, true, 100, true);

        if (!opened.AddFieldDomain(visits))
        {
            throw new InvalidOperationException("GDAL refused to add the fixture's range domain.");
        }

        using Layer places = opened.GetLayerByName("places");
        using FeatureDefn definition = places.GetLayerDefn();

        using FieldDefn bounded = new("count", FieldType.OFTInteger);
        bounded.SetDomainName("Visits");

        if (places.AlterFieldDefn(definition.GetFieldIndex("count"), bounded, AlterDomain) != 0)
        {
            throw new InvalidOperationException("GDAL refused to give the fixture's count field its domain.");
        }

        // ADR-213 condition 3: a relationship class from each place to its visits, by the place's name, which the import
        // declares on the server.
        using OSGeo.GDAL.Relationship visited = new(
            "PlaceVisits", "places", "visits", OSGeo.GDAL.RelationshipCardinality.GRC_ONE_TO_MANY);
        visited.SetLeftTableFields(["name"]);
        visited.SetRightTableFields(["place"]);

        if (!opened.AddRelationship(visited))
        {
            throw new InvalidOperationException("GDAL refused to add the fixture's relationship class.");
        }

        opened.FlushCache();
    }

    /// <summary>
    /// The contingent values the fixture gives <c>places</c> (ADR-312 §5.8, D-473): <c>GDB_Items.ContingentValues</c>
    /// as the message ArcGIS Pro writes, read by hand from <c>docs/research/mobile-geodatabase-format.md</c> §7's table
    /// rather than copied from a file Pro wrote.
    /// </summary>
    /// <remarks>
    /// <code>
    /// place_values (count, seen, area)
    ///   1  range 3–15 (member 2) · range 2026-01-01–2026-12-31 in OLE days 46023–46387 (member 2) · 4.5 (member 7)
    ///   2  6 (member 5) · 2026-09-03, OLE day 46268 (member 8) · range 1.5–7.5 (member 3)
    ///   3  retired · 9 (member 5) · ANY (no member) · NULL (member 1), on the one column a row leaves empty
    /// place_names (name)
    ///   4  'places 1' (member 10, string 0) · 5  'places 2' (member 10, string 1)
    /// </code>
    /// </remarks>
    private const string FixtureContingentValues =
        "0A6C0A0C706C6163655F76616C756573125C0A210801220612040806101E220A1208088ECF0510E6D40522093900000000000012400A270802"
        + "2202280C220941000000008097E64022141A1209000000000000F83F110000000000001E400A0E0803180122022812220022020A000A1F0A0B"
        + "706C6163655F6E616D657312100A060804220250000A060805220250011208706C6163657320311208706C616365732032";

    /// <summary>
    /// Gives the fixture's <c>places</c> two field groups and their contingent values — ADR-312 §5.8, D-473.
    /// </summary>
    /// <remarks>
    /// <b>GDAL writes neither, so the catalogue is edited after it.</b> GDAL's writer makes <c>GDB_Items</c> without the
    /// <c>ContingentValues</c> column ArcGIS Pro's has (measured 2026-12-11 against GDAL 3.12), so the column is added,
    /// and the <c>FieldGroups</c> element Pro writes in a table's definition is appended to <c>places</c>' — what the
    /// import reads is then where an archive from Pro keeps them. As with the domain above, this tests everything from the
    /// catalogue to the served layer, and not Pro's writer.
    /// </remarks>
    private static void Contingent(string path)
    {
        using Dataset opened = Gdal.OpenEx(
                path, (uint)(GdalConst.OF_VECTOR | GdalConst.OF_UPDATE), ["OpenFileGDB"], ["LIST_ALL_TABLES=YES"], null)
            ?? throw new InvalidOperationException($"GDAL could not reopen the fixture it just wrote at '{path}'.");

        using Layer items = opened.GetLayerByName("GDB_Items")
            ?? throw new InvalidOperationException("The fixture has no GDB_Items table.");

        using (FieldDefn column = new("ContingentValues", FieldType.OFTBinary))
        {
            if (items.CreateField(column, 1) != 0)
            {
                throw new InvalidOperationException("GDAL refused to add the ContingentValues column to GDB_Items.");
            }
        }

        System.Xml.Linq.XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";

        System.Xml.Linq.XElement Group(string name, bool restrictive, params string[] fields) =>
            new("FieldGroup", new System.Xml.Linq.XAttribute(xsi + "type", "typens:FieldGroup"),
                new System.Xml.Linq.XElement("Name", name),
                new System.Xml.Linq.XElement("Fields", new System.Xml.Linq.XAttribute(xsi + "type", "typens:Names"),
                    fields.Select(f => new System.Xml.Linq.XElement("Name", f))),
                new System.Xml.Linq.XElement("IsEditingRestrictive", restrictive ? "true" : "false"));

        items.ResetReading();

        for (Feature? item = items.GetNextFeature(); item is not null; item = items.GetNextFeature())
        {
            using (item)
            {
                if (item.GetFieldAsString("Name") != "places")
                {
                    continue;
                }

                System.Xml.Linq.XDocument definition = System.Xml.Linq.XDocument.Parse(item.GetFieldAsString("Definition"));
                definition.Root!.Add(new System.Xml.Linq.XElement(
                    "FieldGroups", new System.Xml.Linq.XAttribute(xsi + "type", "typens:ArrayOfFieldGroup"),
                    Group("place_values", true, "count", "seen", "area"),
                    Group("place_names", false, "name")));

                item.SetField("Definition", definition.ToString(System.Xml.Linq.SaveOptions.DisableFormatting));
                item.SetFieldBinaryFromHexString("ContingentValues", FixtureContingentValues);

                if (items.SetFeature(item) != 0)
                {
                    throw new InvalidOperationException("GDAL refused to write the fixture's contingent values.");
                }

                opened.FlushCache();
                return;
            }
        }

        throw new InvalidOperationException("The fixture's catalogue has no item for 'places'.");
    }

    /// <summary>One layer of the fixture, with its fields and a handful of features.</summary>
    /// <param name="into">The geodatabase.</param>
    /// <param name="reference">EPSG:4326.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="kind">Point or polygon.</param>
    /// <returns>How many features were written.</returns>
    private static int Write(
        DataSource into, SpatialReference reference, string name, wkbGeometryType kind)
    {
        Layer layer = into.CreateLayer(name, reference, kind, []);

        foreach ((string field, FieldType type) in new[]
        {
            ("name", FieldType.OFTString),
            ("count", FieldType.OFTInteger),
            ("area", FieldType.OFTReal),
            ("seen", FieldType.OFTDate),
        })
        {
            using FieldDefn defined = new(field, type);

            if (type == FieldType.OFTString)
            {
                defined.SetWidth(64);
            }

            // <b>One field with an alias and three without</b>, so the import is tested carrying a
            // label and not inventing one — ADR-063. A geodatabase's alias is its owner's label
            // for the field, and the published layer should show it.
            if (field == "count")
            {
                defined.SetAlternativeName("Visit count");
            }

            layer.CreateField(defined, 1);
        }

        int written = 0;

        for (int i = 1; i <= 5; i++)
        {
            using Feature feature = new(layer.GetLayerDefn());

            feature.SetField("name", $"{name} {i}");
            feature.SetField("count", i * 3);
            // Every place has an area, though the fixture's contingent value 3 offers NULL on it: the import must leave
            // `area` nullable rather than refuse the archive's definition (D-601). Until 2026-12-11 the fifth place had
            // none, which is how the fixture stepped round that refusal.
            feature.SetField("area", i * 1.5);

            feature.SetField("seen", 2026, 9, 3, 12, 0, 0, 0);

            double x = 32.0 + (i * 0.01);
            double y = 39.0 + (i * 0.01);

            using Geometry geometry = kind == wkbGeometryType.wkbPoint
                ? Point(x, y)
                : Square(x, y);

            feature.SetGeometry(geometry);
            layer.CreateFeature(feature);
            written++;
        }

        layer.SyncToDisk();

        return written;
    }

    private static Geometry Point(double x, double y)
    {
        Geometry point = new(wkbGeometryType.wkbPoint);
        point.AddPoint_2D(x, y);
        return point;
    }

    private static Geometry Square(double x, double y)
    {
        Geometry ring = new(wkbGeometryType.wkbLinearRing);

        ring.AddPoint_2D(x, y);
        ring.AddPoint_2D(x + 0.005, y);
        ring.AddPoint_2D(x + 0.005, y + 0.005);
        ring.AddPoint_2D(x, y + 0.005);
        ring.AddPoint_2D(x, y);

        Geometry polygon = new(wkbGeometryType.wkbPolygon);
        polygon.AddGeometry(ring);

        return polygon;
    }

    /// <summary>
    /// One geometry as base64 WKB, or null when the feature carries none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Little-endian explicitly.</b> The reader on the other side takes the byte order from the
    /// first byte and would accept either, but a format written by whichever end happens to run is a
    /// format nobody can capture and replay.
    /// </para>
    /// <para>
    /// <b>25D geometries keep their Z here and lose it there.</b> GDAL writes the 2.5D form — the type
    /// code with the high bit set — and <c>WkbReader</c> reads that, drops the Z and says it did. This
    /// end does not flatten, because a reader that discarded ordinates before anybody asked would make
    /// *what was lost* unanswerable at the only place that can report it.
    /// </para>
    /// </remarks>
    private static string? Wkb(Geometry? geometry)
    {
        if (geometry is null)
        {
            return null;
        }

        byte[] bytes = new byte[geometry.WkbSize()];

        // A non-zero return is OGR's failure code, and an empty array would then be read as a
        // geometry rather than as a refusal.
        if (geometry.ExportToWkb(bytes, wkbByteOrder.wkbNDR) != 0)
        {
            throw new InvalidOperationException(
                "GDAL declined to write this geometry as WKB, which means it is something OGR holds "
                + "and cannot serialise rather than anything about the layer.");
        }

        return System.Convert.ToBase64String(bytes);
    }

    /// <summary>
    /// Every feature of one layer, a line at a time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three shapes of line, and the last one is what makes the stream self-terminating.</b> A header
    /// naming the coordinate system and the fields, then one line per feature, then a trailer with the
    /// count. The host reads until the trailer rather than until the pipe closes, so a reader that dies
    /// halfway is a stream that ended without a trailer — which is a different thing from a layer with no
    /// features, and the two must not look alike.
    /// </para>
    /// <para>
    /// <b>The geometry is WKB, base64 in the JSON line, and it was GeoJSON for one afternoon.</b>
    /// ADR-038 §4B chose GeoJSON because GDAL writes it in one call and this server already reads it —
    /// and the first real archive refused all eight of its layers, because
    /// <c>GeoJsonGeometry.TryRead</c> enforces RFC 7946: coordinates are WGS 84 longitude and latitude.
    /// The owner's data is EPSG:2952, so every position was *outside WGS 84* and the check was right.
    /// GeoJSON's coordinate system is part of the format; a wire carrying a projected layer needs a
    /// format with no opinion about it, and WKB is that. <c>WkbReader</c> reads it straight into the
    /// server's geometry model, reports Z it had to drop, and refuses curves — all of which the GeoJSON
    /// path did silently or not at all.
    /// </para>
    /// <para>
    /// <b>Coordinates are not reprojected here.</b> The header says which system they are in and the
    /// importer decides what to store them as, which is where that decision already lives — a reader that
    /// silently reprojected would be making a storage decision from inside a parser.
    /// </para>
    /// </remarks>
    private static object? Features(string archive, string layerName, string? encoding)
    {
        List<string> said = [];

        _messages = said;

        using Dataset source = Open(archive, encoding);
        using Layer layer = source.GetLayerByName(layerName)
            ?? throw new ArgumentException(
                $"'{layerName}' is not a layer in this archive. Ask 'layers' for the ones that are.");

        using FeatureDefn definition = layer.GetLayerDefn();

        // <b>ADR-065: the geodatabase's domains and this table's subtypes</b>, which GDAL's binding
        // cannot hand over and the catalogue's own XML can. Read once per layer, and an archive whose
        // catalogue cannot be read imports as it did before — `catalogUnread` says why.
        Graticula.Platform.Admin.GeodatabaseDefinitions catalog = GeodatabaseCatalog.Read(Vsi(archive), DriverOf(source));

        List<object> fields = [];
        Dictionary<string, string?> ownDomains = new(StringComparer.OrdinalIgnoreCase);

        for (int f = 0; f < definition.GetFieldCount(); f++)
        {
            using FieldDefn field = definition.GetFieldDefn(f);

            string? domainName = Nothing(field.GetDomainName());
            ownDomains[field.GetName()] = domainName;

            fields.Add(new
            {
                name = field.GetName(),
                type = field.GetFieldTypeName(field.GetFieldType()),

                // <b>The label the archive's owner gave the field, on the stream that imports it and
                // not only on the inspection that describes it</b> — ADR-063. It was reported and
                // dropped, because the schema had nowhere to put it; it has now.
                alias = Nothing(field.GetAlternativeName()),

                // <b>The field's domain, whole — ADR-065.</b> The inspection reports its name; this is
                // the list or the range, in the ArcGIS domain object's shape the server stores.
                domain = catalog.Domain(domainName),
            });
        }

        Answer(new
        {
            ok = true,
            header = true,
            srid = Epsg(layer),
            geometry = definition.GetGeomType().ToString(),
            fields,

            // The table's subtypes, with the archive's own field names; the importer maps them.
            subtypes = catalog.Subtypes(layerName, ownDomains),

            // Its field groups and contingent values (ADR-312 §5.8), also with source field names.
            contingentValues = catalog.ContingentValues(layerName),
            catalogUnread = catalog.Unread,
        });

        long written = 0;

        layer.ResetReading();

        for (Feature feature = layer.GetNextFeature();
             feature is not null;
             feature = layer.GetNextFeature())
        {
            using (feature)
            {
                Dictionary<string, object?> values = new(StringComparer.Ordinal);

                for (int f = 0; f < definition.GetFieldCount(); f++)
                {
                    using FieldDefn field = definition.GetFieldDefn(f);

                    string name = field.GetName();

                    if (!feature.IsFieldSet(f) || feature.IsFieldNull(f))
                    {
                        values[name] = null;
                        continue;
                    }

                    // <b>Read as the type the field declares, not as text.</b> A double written as a
                    // string arrives as a text column on the other side, and the importer would size a
                    // varchar for a number — which is how a schema comes to disagree with its own data.
                    values[name] = field.GetFieldType() switch
                    {
                        FieldType.OFTInteger => feature.GetFieldAsInteger(f),
                        FieldType.OFTInteger64 => feature.GetFieldAsInteger64(f),
                        FieldType.OFTReal => feature.GetFieldAsDouble(f),
                        _ => feature.GetFieldAsString(f),
                    };
                }

                // <b>Not in a `using`, because this does not own what it points at.</b> GDAL
                // documents `OGR_F_GetGeometryRef` as returning the feature's own geometry — the caller
                // must not free it — and the feature is disposed one line later. A `using` here would
                // read as ownership that is not ours to claim.
                Geometry? geometry = feature.GetGeometryRef();

                Answer(new { g = Wkb(geometry), v = values });

                written++;
            }
        }

        Answer(new { ok = true, done = true, features = written, messages = said });

        // Nothing for the caller to print: every line is already out.
        return null;
    }

    /// <summary>
    /// The archive's relationship classes, as GDAL reports them — ADR-213 condition 3.
    /// </summary>
    /// <param name="archive">The archive.</param>
    /// <param name="encoding">The archive's encoding, or null.</param>
    /// <returns>Each one's name, its two classes, their key fields, its cardinality and its kind.</returns>
    /// <remarks>
    /// <b>Left is the origin and right the destination</b>, in GDAL's words: the left table's fields are the origin's
    /// primary key, the right's the destination's foreign key. A many-to-many class names a mapping table as well, and
    /// is reported so that the importer can say it did not carry it.
    /// </remarks>
    private static object Relationships(string archive, string? encoding)
    {
        using Dataset source = Open(archive, encoding);

        List<object> found = [];

        foreach (string name in source.GetRelationshipNames(null) ?? [])
        {
            // Not disposed: the dataset owns the relationships it hands out, as it owns its layers' definitions.
            OSGeo.GDAL.Relationship? relationship = source.GetRelationship(name);

            if (relationship is null)
            {
                continue;
            }

            found.Add(new
            {
                name,
                left = relationship.GetLeftTableName(),
                right = relationship.GetRightTableName(),
                leftFields = relationship.GetLeftTableFields() ?? [],
                rightFields = relationship.GetRightTableFields() ?? [],
                mapping = Nothing(relationship.GetMappingTableName()),
                cardinality = relationship.GetCardinality().ToString(),
                kind = relationship.GetRelationshipType().ToString(),
            });
        }

        return new { ok = true, relationships = found };
    }

    /// <summary>
    /// Streams an attachment table's files, each naming the feature it belongs to — ADR-213 condition 2.
    /// </summary>
    /// <param name="archive">The archive.</param>
    /// <param name="layerName">The attachment table, <c>&lt;class&gt;__ATTACH</c>.</param>
    /// <param name="parentName">The feature class it belongs to.</param>
    /// <param name="encoding">The archive's encoding, or null.</param>
    /// <returns>Null: every line is written as it is read.</returns>
    /// <remarks>
    /// <para>
    /// <b>By GlobalID where the table keeps one</b> (<c>REL_GLOBALID</c>, what ArcGIS Pro writes), because the importer
    /// carries the feature class's GlobalIDs over as they are. <b>By position otherwise</b> (<c>REL_OBJECTID</c>): the
    /// importer gives the copied rows new object ids 1, 2, 3 … in the order this reader reads them, so an object id is
    /// translated here into that position — the archive's own ids may have gaps, and the new ones have none.
    /// </para>
    /// <para>
    /// <b>The file is base64 in the line</b>, as a geometry's WKB is: the pipe carries text.
    /// </para>
    /// </remarks>
    private static object? Attachments(string archive, string layerName, string parentName, string? encoding)
    {
        List<string> said = [];

        _messages = said;

        using Dataset source = Open(archive, encoding);
        using Layer layer = source.GetLayerByName(layerName)
            ?? throw new ArgumentException($"'{layerName}' is not a layer in this archive.");
        using FeatureDefn definition = layer.GetLayerDefn();

        int Field(string name)
        {
            for (int f = 0; f < definition.GetFieldCount(); f++)
            {
                using FieldDefn field = definition.GetFieldDefn(f);

                if (string.Equals(field.GetName(), name, StringComparison.OrdinalIgnoreCase))
                {
                    return f;
                }
            }

            return -1;
        }

        int globalId = Field("REL_GLOBALID");
        int objectId = Field("REL_OBJECTID");
        int data = Field("DATA");
        int fileName = Field("ATT_NAME");
        int contentType = Field("CONTENT_TYPE");

        if (data < 0 || (globalId < 0 && objectId < 0))
        {
            throw new ArgumentException(
                $"'{layerName}' has no DATA column, or neither REL_GLOBALID nor REL_OBJECTID, so it is not an attachment "
                + "table this reader can match to its features.");
        }

        // The position each of the parent's features is read at, which is the object id the importer gives it.
        Dictionary<long, long> positions = [];

        if (globalId < 0)
        {
            using Layer parent = source.GetLayerByName(parentName)
                ?? throw new ArgumentException($"'{parentName}' is not a layer in this archive.");

            long position = 0;
            parent.ResetReading();

            for (Feature feature = parent.GetNextFeature(); feature is not null; feature = parent.GetNextFeature())
            {
                using (feature)
                {
                    positions[feature.GetFID()] = ++position;
                }
            }
        }

        Answer(new { ok = true, header = true, by = globalId >= 0 ? "globalId" : "position" });

        long written = 0;
        layer.ResetReading();

        for (Feature feature = layer.GetNextFeature(); feature is not null; feature = layer.GetNextFeature())
        {
            using (feature)
            {
                if (!feature.IsFieldSetAndNotNull(data))
                {
                    continue;
                }

                string? owner = null;
                long? position = null;

                if (globalId >= 0 && feature.IsFieldSetAndNotNull(globalId))
                {
                    owner = feature.GetFieldAsString(globalId);
                }
                else if (objectId >= 0 && feature.IsFieldSetAndNotNull(objectId)
                         && positions.TryGetValue(feature.GetFieldAsInteger64(objectId), out long at))
                {
                    position = at;
                }

                Answer(new
                {
                    globalId = owner,
                    position,
                    name = fileName >= 0 && feature.IsFieldSetAndNotNull(fileName) ? feature.GetFieldAsString(fileName) : null,
                    type = contentType >= 0 && feature.IsFieldSetAndNotNull(contentType) ? feature.GetFieldAsString(contentType) : null,
                    // OGR gives a binary field as hex text — its own `GetFieldAsString` for `OFTBinary` — and this binding
                    // has no other way to read one.
                    data = System.Convert.ToBase64String(System.Convert.FromHexString(feature.GetFieldAsString(data))),
                });

                written++;
            }
        }

        Answer(new { ok = true, done = true, attachments = written, messages = said });
        return null;
    }

    /// <summary>
    /// What is in the archive, without reading any of it.
    /// </summary>
    /// <remarks>
    /// <b>Every layer the driver reports, including the ones nobody would publish.</b> A geodatabase's
    /// attachment tables have no geometry — one of the owner's archives holds six of them beside six
    /// feature classes — and filtering them out here would be deciding for the screen. The screen needs
    /// to say *why* something is not offered rather than quietly shortening its list, so the geometry
    /// type is reported and the caller chooses.
    /// </remarks>
    private static object Layers(string archive, string? encoding)
    {
        using Dataset source = Open(archive, encoding);

        List<object> layers = [];

        for (int i = 0; i < source.GetLayerCount(); i++)
        {
            using Layer layer = source.GetLayer(i);
            using FeatureDefn definition = layer.GetLayerDefn();

            List<object> fields = [];

            for (int f = 0; f < definition.GetFieldCount(); f++)
            {
                using FieldDefn field = definition.GetFieldDefn(f);

                fields.Add(new
                {
                    name = field.GetName(),
                    type = field.GetFieldTypeName(field.GetFieldType()),

                    // The geodatabase's own alias, which is what an operator reads in ArcGIS. Reported
                    // here for the picker, and carried by the `features` stream to the published
                    // layer as its label since ADR-063 gave the schema somewhere to put it.
                    alias = Nothing(field.GetAlternativeName()),

                    // A coded value domain, by name. We have no domains either; this is the same
                    // honesty for the same reason.
                    domain = Nothing(field.GetDomainName()),
                });
            }

            layers.Add(new
            {
                name = layer.GetName(),

                // `wkbNone` for a table. That is the fact a picker needs to tell an attachment table
                // apart from a feature class.
                geometry = ((wkbGeometryType)definition.GetGeomType()).ToString(),

                // Force, because a lazy count is a guess and a picker showing one is worse than a
                // picker that waited. These archives answer in milliseconds.
                features = layer.GetFeatureCount(1),

                srid = Epsg(layer),

                fields,
            });
        }

        return new { ok = true, layers };
    }

    /// <summary>
    /// The geometry type a File Geodatabase layer is made with, when the staged layer has none: its family's multipart
    /// type, from its first geometry — or null, when GDAL already knows the type.
    /// </summary>
    /// <remarks>
    /// <b>Found on the showcase on 2026-10-14.</b> The staged GeoJSON is one table's geometry column, so its geometries
    /// are of one family, but a layer mixing <c>Polygon</c> and <c>MultiPolygon</c> is reported by GDAL as of no type,
    /// and the File Geodatabase driver cannot make a layer of no type: 1,658,511 buildings, 31 of them multipart, were
    /// refused with <i>Unsupported geometry type</i> after every row was staged. Multipart is what ArcGIS's own
    /// polygons and lines are, and <c>PROMOTE_TO_MULTI</c> does not help — measured, it leaves a layer of no type as it
    /// is — so the type is named.
    /// </remarks>
    private static string? FileGeodatabaseType(Dataset source)
    {
        if (source.GetLayerCount() == 0) return null;

        Layer layer = source.GetLayer(0);

        if (Ogr.GT_Flatten(layer.GetGeomType()) != wkbGeometryType.wkbUnknown) return null;

        layer.ResetReading();

        try
        {
            for (Feature? feature = layer.GetNextFeature(); feature is not null; feature = layer.GetNextFeature())
            {
                using (feature)
                {
                    Geometry? geometry = feature.GetGeometryRef();

                    if (geometry is null || geometry.IsEmpty()) continue;

                    wkbGeometryType type = geometry.GetGeometryType();
                    string z = Ogr.GT_HasZ(type) != 0 ? "Z" : string.Empty;

                    return Ogr.GT_Flatten(type) switch
                    {
                        wkbGeometryType.wkbPoint or wkbGeometryType.wkbMultiPoint => "MULTIPOINT" + z,
                        wkbGeometryType.wkbLineString or wkbGeometryType.wkbMultiLineString => "MULTILINESTRING" + z,
                        wkbGeometryType.wkbPolygon or wkbGeometryType.wkbMultiPolygon => "MULTIPOLYGON" + z,
                        _ => null,
                    };
                }
            }

            return null;
        }
        finally
        {
            layer.ResetReading();
        }
    }

    /// <summary>
    /// Translates a GeoJSON file into a GeoPackage, a shapefile folder, a workbook, a File Geodatabase folder, KML, CSV
    /// or GeoJSON — ADR-107, and ADR-106's formats on the same road.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The input names its reference in the legacy <c>crs</c> member. <b>GeoPackage, shapefile, File Geodatabase and the
    /// workbook are not reprojected</b>: the rows leave in the reference they are stored in, so a TUREF layer leaves as
    /// TUREF. A shapefile and a File Geodatabase are written into <paramref name="output"/> as a folder, which the host
    /// zips; the shapefile's text is UTF-8 and says so in a <c>.cpg</c>. A workbook holds the attributes only.
    /// </para>
    /// <para>
    /// <b>KML, GeoJSON and CSV are WGS 84</b>, because their readers assume it: KML's specification fixes it, RFC 7946
    /// fixes it for GeoJSON, and a spreadsheet's longitude and latitude are what a CSV of places is opened for (ADR-106
    /// §5.6). A point layer's CSV carries X and Y columns; any other geometry is one WKT column. The CSV starts with a
    /// byte-order mark so Excel reads its Turkish as UTF-8, as the console's own CSV always did.
    /// </para>
    /// </remarks>
    /// <param name="input">The staged GeoJSON.</param>
    /// <param name="output">The file or folder to write.</param>
    /// <param name="format">The format's request token.</param>
    /// <param name="layer">The layer's name in the output.</param>
    /// <param name="append">
    /// <b>Add to an output that exists</b> — GDAL's <c>-update -append</c>. The host asks for it only for the formats it
    /// has measured able to (ADR-106 §5.6); a format that could not would write a second dataset over the first.
    /// </param>
    /// <param name="domains">The layer's field domains, written into a GeoPackage or File Geodatabase (<see cref="ExportDomains"/>).</param>
    /// <param name="table">Whether the layer is a table, written to a File Geodatabase as one with no geometry.</param>
    private static object Export(
        string input, string output, string format, string layer, bool append = false, JsonElement? domains = null,
        bool table = false)
    {
        string driver = format switch
        {
            "gpkg" => "GPKG",
            "shapefile" => "ESRI Shapefile",
            "xlsx" => "XLSX",
            "fgdb" => "OpenFileGDB",
            "kml" => "LIBKML",
            "csv" => "CSV",
            "geojson" => "GeoJSON",
            _ => throw new ArgumentException(
                $"'{format}' is not an export format; 'gpkg', 'shapefile', 'xlsx', 'fgdb', 'kml', 'csv' and 'geojson' are."),
        };

        List<string> said = [];
        _messages = said;

        try
        {
            using Dataset source = Gdal.OpenEx(input, 0, null, null, null)
                ?? throw new InvalidOperationException($"GDAL could not open '{input}'.");

            List<string> options = ["-f", driver, "-nln", layer];

            if (append) options.AddRange(["-update", "-append"]);

            if (format == "shapefile") options.AddRange(["-lco", "ENCODING=UTF-8"]);

            if (format is "kml" or "csv" or "geojson") options.AddRange(["-t_srs", "EPSG:4326"]);

            if (format == "geojson") options.AddRange(["-lco", "RFC7946=YES"]);

            // <b>A table says it has no geometry</b> (2026-11-09): its GeoJSON staging reads as an unknown type, which the
            // File Geodatabase driver refuses — a form's repeat table failed the whole export.
            if (format == "fgdb" && table) options.AddRange(["-nlt", "NONE"]);
            else if (format == "fgdb" && FileGeodatabaseType(source) is { } declared) options.AddRange(["-nlt", declared]);

            if (format == "csv")
            {
                bool points = source.GetLayerCount() > 0
                    && Ogr.GT_Flatten(source.GetLayer(0).GetGeomType()) == wkbGeometryType.wkbPoint;

                options.AddRange(["-lco", points ? "GEOMETRY=AS_XY" : "GEOMETRY=AS_WKT", "-lco", "WRITE_BOM=YES"]);
            }

            // <b>KML as Google Earth shows it — ADR-106 condition 3, 2026-11-01.</b> Google Earth Pro labelled each of a
            // Schema's SimpleFields in a balloon with the schema's resolved address — "D:/temp/turkce.kml:şehir" — and
            // named every placemark "[no name]". The fields stay SimpleFields, because GDAL reads plain Data elements back
            // with every non-ASCII letter as an underscore; the balloon is the document's own (KmlForGoogleEarth, after
            // the file is written); and the first text field names the placemark, as an ArcGIS KML's display field does.
            if (format == "kml")
            {
                // The name is a copy, so the field it came from stays in the balloon: LIBKML moves its name field out
                // of the attributes, and naming by şehir itself took şehir out of every placemark's data.
                if (FirstTextField(source) is { } named)
                {
                    string from = source.GetLayer(0).GetName().Replace("\"", "\"\"", StringComparison.Ordinal);
                    options.AddRange(["-dialect", "SQLITE", "-sql",
                        $"SELECT *, \"{named.Replace("\"", "\"\"", StringComparison.Ordinal)}\" AS graticula_kml_name FROM \"{from}\""]);
                    Gdal.SetConfigOption("LIBKML_NAME_FIELD", "graticula_kml_name");
                }
            }

            try
            {
                using Dataset written = Gdal.wrapper_GDALVectorTranslateDestName(
                    output, source, new GdalVectorTranslateOptions([.. options]), null, null)
                    ?? throw new InvalidOperationException($"GDAL refused to write '{layer}' as {driver}. {string.Join(" ", said)}");
            }
            finally
            {
                Gdal.SetConfigOption("LIBKML_NAME_FIELD", null);
            }
        }
        finally
        {
            _messages = null;
        }

        if (format == "kml" && output.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(output, KmlForGoogleEarth(File.ReadAllText(output)));
        }

        // After the dataset GDAL wrote is closed: the domains are added to the file it left.
        List<string> domained = format is "gpkg" or "fgdb" && domains is { } listed && listed.GetArrayLength() > 0
            ? ExportDomains.Apply(output, layer, listed)
            : [];

        return new { ok = true, messages = said, domains = domained };
    }

    /// <summary>
    /// A KML file as GDAL wrote it, with each Schema named, each field given a displayName, and a balloon of the
    /// document's own that every placemark uses.
    /// </summary>
    /// <remarks>
    /// Measured in Google Earth Pro on 2026-11-01: its default balloon labels a SimpleField with the schema's resolved
    /// address whether or not the field has a displayName; a BalloonStyle that names the rows by
    /// <c>$[schema/field/displayName]</c> shows them as written, Turkish letters included. The template needs the
    /// schema's name, which LIBKML does not write.
    /// </remarks>
    internal static string KmlForGoogleEarth(string kml)
    {
        Regex schemas = new("<Schema id=\"(?<id>(?<name>[^\"]*?)(\\.schema)?)\">(?<fields>.*?)</Schema>", RegexOptions.Singleline);
        Regex field = new("<SimpleField name=\"(?<name>[^\"]*)\" type=\"(?<type>[^\"]*)\"\\s*/>");

        return schemas.Replace(kml, schema =>
        {
            string name = schema.Groups["name"].Value;
            string style = "graticula_balloon_" + name;
            StringBuilder rows = new();

            string fields = field.Replace(schema.Groups["fields"].Value, simple =>
            {
                string column = simple.Groups["name"].Value;
                rows.Append(CultureInfo.InvariantCulture,
                    $"<tr><td>$[{name}/{column}/displayName]</td><td>$[{name}/{column}]</td></tr>");

                return $"<SimpleField name=\"{column}\" type=\"{simple.Groups["type"].Value}\"><displayName>{column}</displayName></SimpleField>";
            });

            return $"<Schema name=\"{name}\" id=\"{schema.Groups["id"].Value}\">{fields}</Schema>"
                + $"<Style id=\"{style}\"><BalloonStyle><text><![CDATA[<b>$[name]</b><table border=\"1\">{rows}</table>]]></text></BalloonStyle></Style>";
        }) is var named && schemas.Match(kml) is { Success: true } first
            ? Regex.Replace(
                named,
                "(<Placemark[^>]*>\\s*(<name>[^<]*</name>)?)",
                $"$1<styleUrl>#graticula_balloon_{first.Groups["name"].Value}</styleUrl>")
            : kml;
    }

    /// <summary>The first text field of a dataset's first layer, or null when it has none.</summary>
    private static string? FirstTextField(Dataset source)
    {
        if (source.GetLayerCount() == 0)
        {
            return null;
        }

        FeatureDefn definition = source.GetLayer(0).GetLayerDefn();

        for (int i = 0; i < definition.GetFieldCount(); i++)
        {
            using FieldDefn field = definition.GetFieldDefn(i);

            if (field.GetFieldType() == FieldType.OFTString)
            {
                return field.GetName();
            }
        }

        return null;
    }

    /// <summary>
    /// A CSV or the first sheet of an Excel workbook as GeoJSON, its points from X and Y columns or its shapes from a
    /// WKT column — ADR-112.
    /// </summary>
    /// <remarks>
    /// <b>GDAL's CSV driver does the reading</b>, with the columns it should look for named: the ones the caller gives,
    /// then the usual English and Turkish names. A workbook is written to CSV first, because the Excel driver reads
    /// attributes and has no X/Y option. Numbers stay numbers (<c>AUTODETECT_TYPE</c>).
    /// </remarks>
    private static object Tabular(string input, string output, string? x, string? y, bool geometryOptional = false)
    {
        List<string> said = [];
        _messages = said;

        string? scratch = null;

        try
        {
            string csv = input;

            if (input.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                scratch = Path.Combine(Path.GetDirectoryName(output) ?? Path.GetTempPath(), Path.GetFileNameWithoutExtension(input) + ".sheet.csv");

                using Dataset book = Gdal.OpenEx(input, 0, null, null, null)
                    ?? throw new InvalidOperationException("GDAL could not open the workbook.");
                using Dataset sheet = Gdal.wrapper_GDALVectorTranslateDestName(
                    scratch, book, new GdalVectorTranslateOptions(["-f", "CSV", "-lco", "GEOMETRY=AS_WKT"]), null, null)
                    ?? throw new InvalidOperationException($"The workbook could not be read as a table. {string.Join(" ", said)}");

                csv = scratch;
            }

            string[] xNames = [.. new[] { x }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!)
                .Concat(["x", "lon", "lng", "long", "longitude", "boylam", "easting", "doğu"])];
            string xs = string.Join(",", xNames);

            // <b>Which X column was used, said back</b>, so the host can tell degrees from metres: an `easting` read as
            // longitude lands a layer in the sea off Africa, and the host refuses that without an EPSG code.
            string? matched = null;

            using (Dataset plain = Gdal.OpenEx(csv, 0, ["CSV"], null, null)
                ?? throw new InvalidOperationException("GDAL could not open the table."))
            {
                Layer? head = plain.GetLayerCount() > 0 ? plain.GetLayer(0) : null;
                FeatureDefn? defn = head?.GetLayerDefn();
                HashSet<string> present = new(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; defn is not null && i < defn.GetFieldCount(); i++)
                {
                    present.Add(defn.GetFieldDefn(i).GetName());
                }

                matched = xNames.FirstOrDefault(present.Contains);
            }
            string ys = string.Join(",", new[] { y }.Where(n => !string.IsNullOrWhiteSpace(n))
                .Concat(["y", "lat", "latitude", "enlem", "northing", "kuzey"]));

            using Dataset table = Gdal.OpenEx(csv, 0, ["CSV"],
                [$"X_POSSIBLE_NAMES={xs}", $"Y_POSSIBLE_NAMES={ys}", "GEOM_POSSIBLE_NAMES=wkt,WKT,geometry,geom,the_geom,shape",
                 "KEEP_GEOM_COLUMNS=NO", "AUTODETECT_TYPE=YES"], null)
                ?? throw new InvalidOperationException("GDAL could not open the table.");

            {
                Layer? first = table.GetLayerCount() > 0 ? table.GetLayer(0) : null;

                // <b>`geometryOptional`: rows that are located later</b> (ADR-310 — a table of addresses the host geocodes). The rows
                // are written as GeoJSON features with no geometry, and the host puts one on each it can.
                if (!geometryOptional && (first is null || first.GetGeomType() == wkbGeometryType.wkbNone))
                {
                    return new
                    {
                        ok = false,
                        error = "No coordinates were found in the table: name its columns x and y (or lon and lat), or send "
                            + "a WKT column, or say which columns hold them.",
                    };
                }
            }

            using Dataset written = Gdal.wrapper_GDALVectorTranslateDestName(
                output, table, new GdalVectorTranslateOptions(["-f", "GeoJSON"]), null, null)
                ?? throw new InvalidOperationException($"The table could not be written as GeoJSON. {string.Join(" ", said)}");

            return new { ok = true, x = matched, messages = said };
        }
        finally
        {
            _messages = null;

            if (scratch is not null && File.Exists(scratch))
            {
                File.Delete(scratch);
            }
        }
    }

    // ------------------------------------------------------------------------------ plumbing

    /// <summary>Where GDAL's own messages go while a conversion is running.</summary>
    /// <remarks>
    /// <b>A field rather than a parameter because the handler is a C callback.</b> GDAL's error handler
    /// is process-wide and takes no state, so the only way to attribute a message to the operation that
    /// caused it is to hold the list while that operation runs.
    /// </remarks>
    private static List<string>? _messages;

    private static void OnGdalMessage(int kind, int code, IntPtr text)
    {
        string? message = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(text);

        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _messages?.Add(message);

        Console.Error.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"gdal[{kind}/{code}] {message}"));
    }

    /// <summary>
    /// The character set an operator says a shapefile's attribute table is in, or null.
    /// </summary>
    /// <remarks>
    /// <b>Optional and unused for a geodatabase, which stores its own encoding.</b> A
    /// shapefile's DBF does not have to: a `.cpg` file beside it declares one and often is
    /// not there. Measured on this repository's own corpus — GDAL reads
    /// `turkish_cp1254.zip` correctly because it has a `.cpg`, and reads
    /// `turkish_undeclared.zip` as mojibake because it does not. **Our own parser gets that
    /// second case wrong too**, and its own tests assert as much, which is why
    /// [ADR-024](../../docs/adr/ADR-024-shapefile-import.md) makes it the operator's to
    /// say. This is the channel that answer travels down.
    /// </remarks>
    private static string? Encoding(JsonElement request) =>
        request.TryGetProperty("encoding", out JsonElement said) ? Nothing(said.GetString()) : null;

    /// <summary>Opens an archive, or says which one it could not open.</summary>
    /// <remarks>
    /// <b>The encoding is a GDAL config option rather than an open option, which is not a
    /// preference.</b> `SHAPE_ENCODING` is what the OGR Shapefile driver reads, and it is
    /// read when the DBF is opened — so it has to be set before this call and cleared
    /// after, or one request's answer changes the next request's. That is a real hazard
    /// here: this process is long-lived and serves many requests.
    /// </remarks>
    private static Dataset Open(string archive, string? encoding = null)
    {
        /*
          <b>`OpenEx` with an open option, and the two channels that do not work were
          measured rather than assumed.</b> The Shapefile driver takes the DBF's character
          set three ways and only one of them is per-request:

          - `Gdal.SetConfigOption("SHAPE_ENCODING", …)` before the open: **no effect.**
            Read `turkish_undeclared.zip` — CP1254 bytes, no `.cpg` — and it came back as
            `\uFFFDi\uFFFDli \uFFFDay\uFFFDr\uFFFD` with the option set and without it.
          - `SHAPE_ENCODING` in the process environment at start: **works**, and is useless
            here. This process is long-lived and shared, so an encoding fixed at start is
            one encoding for every import. Setting the variable from inside does not work
            either — CPL reads the environment before any of this runs.
          - `-oo ENCODING=` as an open option: per open, which is the only shape that
            matches a per-request protocol.

          <b>So the type changes from `OGR.DataSource` to `GDAL.Dataset`</b>, because
          `Ogr.Open` has no open options and `Gdal.OpenEx` does. The layers are the same
          `OGR.Layer` objects either way, which is why the rest of this file is unchanged.
        */
        string[]? options = encoding is null ? null : ["ENCODING=" + encoding];

        return Gdal.OpenEx(Vsi(archive), (uint)GdalConst.OF_VECTOR, null, options, null)
            ?? throw new InvalidOperationException(
                $"GDAL could not open '{archive}'. A File Geodatabase is a directory, so it "
                + "arrives zipped and is read through /vsizip/ — an archive that is not one, "
                + "or one holding nothing GDAL recognises, fails here.");
    }

    /// <summary>
    /// Turns a path into something GDAL reads without unpacking it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A path that is already a <c>/vsi*</c> handle passes through, which is what lets a caller point at
    /// object storage later without this method learning about it.
    /// </para>
    /// <para>
    /// <b>And a zip is descended into, because the archive root is not the dataset.</b> This first
    /// version stopped at <c>/vsizip/x.zip</c>, which is the folder holding the geodatabase rather than
    /// the geodatabase — <c>OpenFileGDB</c> opens a directory named <c>something.gdb</c> and does not
    /// go looking for one. Every upload failed with *GDAL could not open*, and the earlier measurement
    /// that said this worked had been pointed at an **already-extracted** <c>.gdb</c> directory sitting
    /// beside the archive. Two different things named by two paths that differ by four characters,
    /// which is how a measurement comes to prove something adjacent to the claim.
    /// </para>
    /// </remarks>
    private static string Vsi(string archive)
    {
        if (archive.StartsWith("/vsi", StringComparison.Ordinal))
        {
            return archive;
        }

        if (!archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return archive;
        }

        string inside = "/vsizip/" + archive.Replace('\\', '/');

        return Descend(inside) ?? inside;
    }

    /// <summary>
    /// The geodatabase inside an archive, as a path GDAL can open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read from the archive's own index, not guessed from its file name.</b>
    /// <c>PointofInvestigation.gdb.zip</c> usually holds <c>PointofInvestigation.gdb/</c> and sometimes
    /// does not — an archive made by selecting the folder in Explorer, or one renamed after the fact,
    /// carries whatever it carries. <c>ReadDirRecursive</c> asks.
    /// </para>
    /// <para>
    /// <b>The shortest match, so a nested backup does not win.</b> A geodatabase can contain another
    /// directory ending in <c>.gdb</c>; the one nearest the archive root is the one somebody meant to
    /// send. Null when there is none, and the caller then opens the root — which is right for the zipped
    /// shapefile this same door will take later.
    /// </para>
    /// </remarks>
    private static string? Descend(string inside)
    {
        string[]? entries = Gdal.ReadDirRecursive(inside);

        if (entries is null)
        {
            return null;
        }

        string? best = null;

        foreach (string entry in entries)
        {
            string path = entry.Replace('\\', '/').TrimEnd('/');

            // The entry may be a file *inside* the geodatabase — `x.gdb/a00000001.gdbtable` — so the
            // directory is the prefix up to and including the `.gdb` segment rather than the entry.
            int at = path.IndexOf(".gdb/", StringComparison.OrdinalIgnoreCase);

            string? candidate = at >= 0
                ? path[..(at + 4)]
                : path.EndsWith(".gdb", StringComparison.OrdinalIgnoreCase) ? path : null;

            if (candidate is not null && (best is null || candidate.Length < best.Length))
            {
                best = candidate;
            }
        }

        if (best is not null)
        {
            return inside + "/" + best;
        }

        // <b>ADR-120: a GeoPackage or a KML in the archive</b>, the one nearest its root — GDAL reads either through
        // /vsizip/ in place, so neither is unpacked. A shapefile's archive has neither and opens at its root as before.
        string? file = entries
            .Select(entry => entry.Replace('\\', '/'))
            .Where(path => path.EndsWith(".gpkg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path.Count(c => c == '/'))
            .ThenBy(path => path.Length)
            .FirstOrDefault();

        return file is null ? null : inside + "/" + file;
    }

    /// <summary>The layer's authority code, or null when it has none.</summary>
    /// <remarks>
    /// <b>Resolved through PROJ rather than matched as a string.</b> Our shapefile import demands an
    /// `srid` from the operator because a `.prj` is bare WKT and comparing it to a code by text is how a
    /// layer comes to declare a system it is not in. This asks the authority database instead, so there
    /// is nothing to ask the operator.
    /// </remarks>
    private static int? Epsg(Layer layer)
    {
        using SpatialReference? reference = layer.GetSpatialRef();

        if (reference is null)
        {
            return null;
        }

        reference.AutoIdentifyEPSG();

        string? code = reference.GetAuthorityCode(null);

        return int.TryParse(code, CultureInfo.InvariantCulture, out int parsed) ? parsed : null;
    }

    /// <summary>
    /// Opens a GeoTIFF the server is about to catalogue, and decodes a block at each end of it — ADR-009 condition 1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Opened and decoded, not only opened.</b> Opening reads the tags and allocates nothing from them; the
    /// allocation a file can force is a block's, at the first read, and a block is as large as the tags say. A file
    /// of 310 bytes declaring 23,000 × 23,000 samples in one Deflate strip passes every bound on its dimensions and
    /// makes each read allocate 2,117 MB — measured, <c>ATiffIsOpenedApartFirstTests</c>. Here that is a refused
    /// allocation against this process's heap ceiling; in the server it would be every tile request.
    /// </para>
    /// <para>
    /// <b>The bound on the dimensions is checked before anything is decoded</b>, because a file past it is refused
    /// whatever its blocks hold and decoding it would spend the ceiling on an answer that is already known.
    /// </para>
    /// <para>
    /// <b>A file the parser refuses is answered as refused, with the parser's sentence</b>, and the host lets its own
    /// open say it again in the words each route already uses. Anything else that goes wrong — an exception that is
    /// not the parser's refusal, an allocation the ceiling stops, a process that dies — is the case this exists for.
    /// </para>
    /// </remarks>
    private static object Tiff(string path, int maximumSide, long maximumPixels)
    {
        ICoverageReader reader;

        try
        {
            reader = new TiffCoverageReaderFactory().OpenAsync(path, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (InvalidDataException refused)
        {
            return new { ok = false, refused = true, error = refused.Message };
        }

        using (reader)
        {
            CoverageInfo info = reader.Info;

            if (info.Width > maximumSide || info.Height > maximumSide || (long)info.Width * info.Height > maximumPixels)
            {
                return new { ok = true, width = info.Width, height = info.Height, decoded = false };
            }

            int across = Math.Min(256, info.Width);
            int down = Math.Min(256, info.Height);

            reader.ReadAsync(0, 0, 0, across, down, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            reader.ReadAsync(0, info.Width - across, info.Height - down, across, down, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

            return new { ok = true, width = info.Width, height = info.Height, decoded = true };
        }
    }

    /// <summary>
    /// Writes an image's overviews beside it — the server's own <see cref="TiffPyramidBuilder"/>, run here (D-295).
    /// </summary>
    /// <remarks>
    /// A file that cannot be read or written is an answer with <c>unreadable</c> set, which the host turns back into the
    /// exception the in-process builder threw, so its callers keep their one catch.
    /// </remarks>
    private static object Pyramid(string path)
    {
        try
        {
            int levels = new TiffPyramidBuilder().BuildAsync(path, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

            return new { ok = true, levels };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new { ok = false, unreadable = true, error = e.Message };
        }
    }

    private static string Text(JsonElement request, string name) =>
        request.TryGetProperty(name, out JsonElement value) && value.GetString() is { } said
            ? said
            : throw new ArgumentException($"The request has no '{name}'.");

    /// <summary>The short name of the driver that opened an archive, or empty.</summary>
    private static string DriverOf(Dataset source)
    {
        using OSGeo.GDAL.Driver? driver = source.GetDriver();
        return driver?.ShortName ?? string.Empty;
    }

    private static string? Nothing(string? said) =>
        string.IsNullOrWhiteSpace(said) ? null : said;

    /// <summary>Writes one response and flushes it.</summary>
    /// <remarks>
    /// <b>The flush is load-bearing.</b> A pipe buffers, and a host waiting on a line that is sitting in
    /// this process's buffer looks exactly like a process that hung — which the host would then kill,
    /// correctly and for the wrong reason.
    /// </remarks>
    private static void Answer(object answer)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(answer, Wire));
        Console.Out.Flush();
    }
}
