using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <summary>A column of a table that is handed out as a file.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">What it holds.</param>
/// <param name="Length">How long a text may be.</param>
/// <param name="Alias">What it is shown as.</param>
internal sealed record FileColumn(string Name, FieldType Type, int? Length = null, string? Alias = null);

/// <summary>A table, or a feature class, that is handed out as a file.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Columns">Its columns.</param>
/// <param name="Rows">Its rows, each with a shape in the system of <paramref name="Srid"/> or without one.</param>
/// <param name="Shape">What its shapes are; null for a table.</param>
/// <param name="Srid">Their coordinate system.</param>
internal sealed record FileTable(
    string Name, IReadOnlyList<FileColumn> Columns, IReadOnlyList<(object?[] Values, Geometry? Shape)> Rows, GeometryKind? Shape = null, int Srid = 0);

/// <summary>
/// The files a linear referencing system reads and hands out — ADR-378 §5.7: zipped File Geodatabases, JSON and CSV. A file is kept
/// for an hour, by the server that made it, and only those who may read the service get it.
/// </summary>
internal static class LrsFiles
{
    private const int MostFiles = 50;

    private static readonly TimeSpan Life = TimeSpan.FromHours(1);
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);

    private static readonly ConcurrentDictionary<Guid, (Guid Service, DateTimeOffset At, string Path)> Kept = new();

    /// <summary>A file of a service, or null when it has none of that id.</summary>
    /// <param name="service">The service.</param>
    /// <param name="id">The file.</param>
    /// <returns>Where it is.</returns>
    public static string? Find(Guid service, Guid id) => Kept.TryGetValue(id, out (Guid Service, DateTimeOffset At, string Path) file) && file.Service == service && File.Exists(file.Path)
        ? file.Path : null;

    // ------------------------------------------------------------------------------------------------ handing out

    /// <summary>Keeps text as a file.</summary>
    /// <param name="call">The request.</param>
    /// <param name="extension">The file's ending, with its point.</param>
    /// <param name="text">What it says.</param>
    /// <returns>Its address.</returns>
    public static async Task<string> TextAsync(ExtensionCall call, string extension, string text)
    {
        (string path, string address) = Place(call, extension);

        // A spreadsheet reads a CSV as UTF-8 only when it begins with the mark that says so.
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(extension == ".csv"), call.Cancellation).ConfigureAwait(false);
        return address;
    }

    /// <summary>Writes tables into a File Geodatabase and keeps it, zipped.</summary>
    /// <param name="call">The request.</param>
    /// <param name="tables">Them.</param>
    /// <returns>Its address.</returns>
    public static async Task<string> GeodatabaseAsync(ExtensionCall call, IReadOnlyList<FileTable> tables)
    {
        GeodatabaseReader reader = Reader(call);
        (string path, string address) = Place(call, ".zip");
        string staging = path + ".staging", input = Path.Combine(staging, "rows.jsonl"), output = Path.Combine(staging, "gdb", "LRS.gdb");
        Directory.CreateDirectory(staging);

        try
        {
            await using (StreamWriter lines = new(input, append: false, new UTF8Encoding(false)))
            {
                foreach (FileTable table in tables)
                {
                    await lines.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        table = new
                        {
                            name = table.Name, srid = table.Srid, geometry = Word(table),
                            fields = table.Columns.Select(c => new { name = c.Name, type = Word(c.Type), alias = c.Alias, length = c.Length }),
                        },
                    }).AsMemory(), call.Cancellation).ConfigureAwait(false);

                    foreach ((object?[] values, Geometry? shape) in table.Rows)
                    {
                        await lines.WriteLineAsync(JsonSerializer.Serialize(new { g = shape is null ? null : Binary(shape), v = values.Select(Plain) }).AsMemory(), call.Cancellation)
                            .ConfigureAwait(false);
                    }
                }
            }

            using JsonDocument answer = await reader.AskAsync(new { op = "tables", @in = input, @out = output }, Deadline, call.Cancellation).ConfigureAwait(false);

            if (!answer.RootElement.TryGetProperty("ok", out JsonElement ok) || ok.ValueKind != JsonValueKind.True)
            {
                throw new ExtensionCallException(500, Failed, "The File Geodatabase could not be written. "
                    + (answer.RootElement.TryGetProperty("error", out JsonElement said) ? said.GetString() : string.Empty));
            }

            ZipFile.CreateFromDirectory(Path.GetDirectoryName(output)!, path, CompressionLevel.Fastest, includeBaseDirectory: false);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }

        return address;
    }

    /// <summary>Writes a table as a feature set in ArcGIS's JSON.</summary>
    /// <param name="table">It.</param>
    /// <returns>The feature set.</returns>
    public static JsonObject FeatureSet(FileTable table)
    {
        JsonObject set = new()
        {
            ["fields"] = new JsonArray([.. table.Columns.Select(c =>
            {
                JsonObject field = new()
                {
                    ["name"] = c.Name, ["type"] = c.Type switch
                    {
                        FieldType.Integer or FieldType.SmallInteger => "esriFieldTypeInteger", FieldType.BigInteger => "esriFieldTypeBigInteger",
                        FieldType.Double or FieldType.Single => "esriFieldTypeDouble", FieldType.Date => "esriFieldTypeDate", _ => "esriFieldTypeString",
                    },
                    ["alias"] = c.Alias ?? c.Name,
                };

                if (c.Length is { } length)
                {
                    field["length"] = length;
                }

                return (JsonNode)field;
            })]),
        };

        if (table.Shape is { } kind)
        {
            set["geometryType"] = ArcGisGeometryWriter.TypeName(kind);
            set["hasM"] = Word(table) == "measured line";
            set["spatialReference"] = Reference(table.Srid);
        }

        set["features"] = new JsonArray([.. table.Rows.Select(r =>
        {
            JsonObject feature = new() { ["attributes"] = new JsonObject(table.Columns.Select((c, i) => KeyValuePair.Create(c.Name, JsonSerializer.SerializeToNode(Plain(r.Values[i]))))) };

            if (table.Shape is not null)
            {
                feature["geometry"] = r.Shape is null ? null : Drawn(r.Shape, table.Srid);
            }

            return (JsonNode)feature;
        })]);
        return set;
    }

    /// <summary>Keeps each table as a JSON file of its own, zipped together.</summary>
    /// <param name="call">The request.</param>
    /// <param name="tables">Them.</param>
    /// <returns>The address.</returns>
    public static async Task<string> JsonAsync(ExtensionCall call, IReadOnlyList<FileTable> tables)
    {
        (string path, string address) = Place(call, ".zip");
        await using FileStream file = File.Create(path);
        using ZipArchive zip = new(file, ZipArchiveMode.Create);

        foreach (FileTable table in tables)
        {
            await using Stream entry = zip.CreateEntry(table.Name + ".json", CompressionLevel.Fastest).Open();
            await JsonSerializer.SerializeAsync(entry, FeatureSet(table), cancellationToken: call.Cancellation).ConfigureAwait(false);
        }

        return address;
    }

    /// <summary>A table as CSV.</summary>
    /// <param name="table">It.</param>
    /// <returns>The text.</returns>
    public static string Csv(FileTable table)
    {
        StringBuilder text = new();
        text.AppendJoin(',', table.Columns.Select(c => c.Name)).Append("\r\n");

        foreach ((object?[] values, _) in table.Rows)
        {
            text.AppendJoin(',', values.Select(v => Cell(v switch
            {
                null => string.Empty,
                DateTimeOffset or DateTime or DateOnly => UtilityNetworks.At(v)?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                IFormattable some => some.ToString(null, CultureInfo.InvariantCulture),
                _ => v.ToString()!,
            }))).Append("\r\n");
        }

        return text.ToString();

        static string Cell(string said) => said.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + said.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : said;
    }

    /// <summary>A shape without its spatial reference, as ArcGIS's JSON has it.</summary>
    /// <param name="shape">It.</param>
    /// <param name="srid">Its coordinate system.</param>
    /// <returns>The JSON.</returns>
    public static JsonNode Drawn(Geometry shape, int srid)
    {
        using MemoryStream buffer = new();

        using (Utf8JsonWriter json = new(buffer))
        {
            ArcGisGeometryWriter.Write(json, shape, srid);
        }

        JsonObject said = JsonNode.Parse(buffer.ToArray())!.AsObject();
        said.Remove("spatialReference");
        return said;
    }

    // ------------------------------------------------------------------------------------------------ reading

    /// <summary>
    /// Reads the rows that are loaded: those of an upload, as ArcGIS sends them, or, by our own <c>source</c>, those of a layer that is
    /// published here and that the caller may read: <c>{"service": "hosted/roads", "layer": 0, "where": "…"}</c>.
    /// </summary>
    /// <param name="call">The request.</param>
    /// <param name="srid">The coordinate system the shapes are wanted in.</param>
    /// <param name="table">Whether it may be a table.</param>
    /// <returns>Its rows, and what spends the upload once they were written.</returns>
    public static async Task<(ImportedDataset Data, Action Spend)> RowsAsync(ExtensionCall call, int srid, bool table) =>
        await call.JsonAsync("source").ConfigureAwait(false) is { } source ? (await PublishedAsync(call, source, srid, table).ConfigureAwait(false), () => { })
            : await UploadedAsync(call, srid, table).ConfigureAwait(false);

    private static async Task<ImportedDataset> PublishedAsync(ExtensionCall call, JsonElement source, int srid, bool table)
    {
        string? said = source.ValueKind == JsonValueKind.Object && source.TryGetProperty("service", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim('/', ' ') : null;

        if (string.IsNullOrEmpty(said) || !source.TryGetProperty("layer", out JsonElement l) || l.ValueKind != JsonValueKind.Number || !l.TryGetInt32(out int number))
        {
            throw new ExtensionCallException(400, Failed, "'source' is a published layer: {\"service\": \"folder/name\", \"layer\": 0}.");
        }

        IServiceProvider services = call.Context.RequestServices;
        int slash = said.LastIndexOf('/');
        PublishedLayer? layer = (await services.GetRequiredService<PostgresLayerCatalog>().FindServiceAsync(slash > 0 ? said[..slash] : null, said[(slash + 1)..], call.Cancellation).ConfigureAwait(false))
            ?.LayerOrTable(number);

        // One that the caller may not read is answered as one that is not there.
        if (layer is null || call.Context.Features.Get<RequestPrincipal>() is not { } caller
            || !LayerAccess.Evaluate(layer.Sharing, layer.Owner, caller.Principal, caller.Authorization, layer.SharedWith).IsAllowed())
        {
            throw new ExtensionCallException(404, Failed, $"There is no layer {number} in '{said}'.");
        }

        if (layer.IsTable && !table)
        {
            throw new ExtensionCallException(400, Failed, $"'{layer.DisplayName}' is a table, and shapes are needed here.");
        }

        (IFeatureSource rows, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        string[] fields = [.. described.Fields.Select(f => f.Name)];
        ParsedWhere? where = source.TryGetProperty("where", out JsonElement w) && w.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(w.GetString()) ? Condition(w.GetString()!) : null;
        ImportLimits limits = HostedDataEndpoints.Limits(call.Context);
        long all = await rows.CountAsync(new FeatureQuery(1, where: where), call.Cancellation).ConfigureAwait(false);

        if (all > limits.Features)
        {
            throw new ExtensionCallException(400, Failed, string.Create(CultureInfo.InvariantCulture,
                $"'{layer.DisplayName}' has {all:N0} features, and up to {limits.Features:N0} are loaded at once. Choose fewer with 'where'."));
        }

        List<ImportedFeature> read = [];
        int page = FeatureQuery.MaximumLimit, count;

        do
        {
            count = 0;

            await foreach (Feature feature in rows.ReadAsync(new FeatureQuery(page, fields: fields, offset: read.Count, includeGeometry: !layer.IsTable, where: where,
                orderBy: [new Graticula.Features.SortKey(layer.Definition.IdentityColumn, false)], outSrid: layer.IsTable ? null : srid) { KeepOrdinates = GeometryOrdinates.Z | GeometryOrdinates.M },
                call.Cancellation).ConfigureAwait(false))
            {
                count++;
                read.Add(new ImportedFeature(feature.Geometry, Enumerable.Range(0, feature.Schema.Count)
                    .ToDictionary(i => feature.Schema.Names[i], i => Element(feature[i]), StringComparer.OrdinalIgnoreCase)));
            }
        }
        while (count == page);

        return new ImportedDataset(read, [.. fields.Select(f => new InferredColumn { Name = f })], null, srid);

        ParsedWhere Condition(string text) => WhereClause.TryParse(text, fields, Graticula.Catalog.LayerDefinition.Quote, out ParsedWhere parsed, out string? wrong,
            described.Fields.ToDictionary(f => f.Name, f => f.Type)) ? parsed : throw new ExtensionCallException(400, Failed, $"'where' cannot be read: {wrong}");

        // A date goes the way ArcGIS sends one.
        static JsonElement Element(object? value) => JsonSerializer.SerializeToElement(value switch
        {
            DateTimeOffset at => at.ToUnixTimeMilliseconds(),
            DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            DateOnly on => new DateTimeOffset(on, TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            double number when !double.IsFinite(number) => null,
            float number when !float.IsFinite(number) => null,
            bool or string or short or int or long or float or double or decimal or Guid or null => value,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        });
    }

    /// <summary>Reads the only table or feature class of an uploaded, zipped File Geodatabase.</summary>
    /// <param name="call">The request.</param>
    /// <param name="srid">The coordinate system the shapes are wanted in.</param>
    /// <param name="table">Whether it may be a table.</param>
    /// <returns>Its rows, and what spends the upload once they were written.</returns>
    private static async Task<(ImportedDataset Data, Action Spend)> UploadedAsync(ExtensionCall call, int srid, bool table)
    {
        string id = (await call.NeededAsync("uploadItemId").ConfigureAwait(false)).Trim('"', ' ');
        (string path, _, Action spend) = ArcGisAppendEndpoints.Waiting(call.Context, id)
            ?? throw new ExtensionCallException(404, Failed, $"No upload '{id}' of yours is waiting here. An upload is kept for an hour, on the server it was sent to.");
        GeodatabaseReader reader = Reader(call);

        // The reader opens an archive by its ending.
        string archive = call.Context.RequestServices.GetRequiredService<ImportScratch>().PathFor(Guid.NewGuid());
        File.Copy(path, archive);

        try
        {
            string[] names;

            using (JsonDocument listed = await reader.AskAsync(new { op = "layers", archive }, Deadline, call.Cancellation).ConfigureAwait(false))
            {
                names = listed.RootElement.TryGetProperty("layers", out JsonElement layers) && layers.ValueKind == JsonValueKind.Array
                    ? [.. layers.EnumerateArray().Select(l => l.GetProperty("name").GetString()).OfType<string>()] : [];
            }

            if (names.Length != 1)
            {
                throw new ExtensionCallException(400, Failed, names.Length == 0
                    ? "The upload is no zipped File Geodatabase that can be read."
                    : $"The upload holds {names.Length} tables ({string.Join(", ", names.Take(10))}), and one is loaded at a time.");
            }

            (ImportedDataset? data, string? wrong) = await ShapefileViaReader.ReadAsync(
                reader, archive, 0, null, HostedDataEndpoints.Limits(call.Context), call.Cancellation, names[0], locatedLater: table).ConfigureAwait(false);

            if (data is null)
            {
                throw new ExtensionCallException(400, Failed, (wrong ?? "It could not be read.").Replace("This shapefile", $"'{names[0]}'", StringComparison.Ordinal));
            }

            int[] with = [.. data.Features.Select((f, i) => (f.Geometry, i)).Where(f => f.Geometry is not null).Select(f => f.i)];

            if (with.Length > 0 && data.Srid != srid)
            {
                if (data.Srid == 0)
                {
                    throw new ExtensionCallException(400, Failed, $"'{names[0]}' does not say its coordinate system by an EPSG number, so its shapes cannot be placed.");
                }

                IReadOnlyList<Geometry> there = (await call.Context.RequestServices.GetRequiredService<IProjector>()
                    .ProjectAsync([.. with.Select(i => data.Features[i].Geometry!)], data.Srid, srid, call.Cancellation).ConfigureAwait(false)).Projected;
                ImportedFeature[] all = [.. data.Features];

                for (int i = 0; i < with.Length; i++)
                {
                    all[with[i]] = all[with[i]] with { Geometry = there[i] };
                }

                data = data with { Features = all, Srid = srid };
            }

            return (data, spend);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    /// <summary>A value of an uploaded row, as the field it goes into holds it.</summary>
    /// <param name="field">The field.</param>
    /// <param name="said">The value.</param>
    /// <returns>It.</returns>
    public static object? ValueOf(FieldDescription field, JsonElement said) =>
        field.Type == FieldType.Date && said.ValueKind == JsonValueKind.String ? DateOf(said)
        : field.Type == FieldType.Text && said.ValueKind == JsonValueKind.String && said.GetString() is { Length: 0 } ? null
        : said.ValueKind == JsonValueKind.Number && field.Type is FieldType.Integer or FieldType.SmallInteger or FieldType.BigInteger && said.TryGetDouble(out double whole)
            && whole == Math.Floor(whole) ? (long)whole
        : ExtensionCalls.ValueOf(field, said);

    /// <summary>A date of an uploaded row.</summary>
    /// <param name="said">The value.</param>
    /// <returns>It, or null for none.</returns>
    public static DateTimeOffset? DateOf(JsonElement said) => said.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String when string.IsNullOrWhiteSpace(said.GetString()) => null,
        JsonValueKind.String when OgrDateText.TryParse(said.GetString(), out DateTimeOffset at) => at,
        JsonValueKind.String when DateTimeOffset.TryParse(said.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at) => at,
        _ => throw new ExtensionCallException(400, Failed, $"'{said}' is no date."),
    };

    // ------------------------------------------------------------------------------------------------ parts

    private static GeodatabaseReader Reader(ExtensionCall call) => call.Context.RequestServices.GetRequiredService<GeodatabaseReader>() is { Available: true } reader ? reader
        : throw new ExtensionCallException(503, Failed, "This deployment did not ship the import reader, which reads and writes File Geodatabases.");

    private static (string Path, string Address) Place(ExtensionCall call, string extension)
    {
        string directory = Path.Combine(call.Context.RequestServices.GetRequiredService<ImportScratch>().Directory, "lrs");
        Directory.CreateDirectory(directory);

        foreach ((Guid old, (_, _, string gone)) in Kept.Where(k => call.Now - k.Value.At > Life).Concat(Kept.OrderByDescending(k => k.Value.At).Skip(MostFiles - 1)).ToArray())
        {
            Kept.TryRemove(old, out _);
            File.Delete(gone);
        }

        // What a server that was stopped left behind.
        foreach (string left in Directory.EnumerateFiles(directory).Where(f => call.Now.UtcDateTime - File.GetLastWriteTimeUtc(f) > Life * 2))
        {
            File.Delete(left);
        }

        Guid id = Guid.NewGuid();
        string name = $"lrs_{id:N}{extension}", path = Path.Combine(directory, name);
        Kept[id] = (call.Service.Id, call.Now, path);
        return (path, $"{FaceOf(call)}/files/{id:D}/{name}");
    }

    private static string? Word(FileTable table) => table.Shape switch
    {
        null => null,
        GeometryKind.Point => "point",
        GeometryKind.LineString or GeometryKind.MultiLineString =>
            table.Rows.Any(r => r.Shape is { } shape && Ordinates.Of(shape).HasFlag(GeometryOrdinates.M)) ? "measured line" : "line",
        _ => "area",
    };

    private static string Word(FieldType type) => type switch
    {
        FieldType.Integer or FieldType.SmallInteger => "integer",
        FieldType.BigInteger => "big",
        FieldType.Double or FieldType.Single => "double",
        FieldType.Date => "date",
        _ => "text",
    };

    private static byte[] Binary(Geometry shape)
    {
        // A route that nobody measured goes without measures: a File Geodatabase has no number for none.
        if (shape is MultiLineString lines && lines.Parts.Any(p => p.Coordinates.HasM && p.Coordinates.MSpan().ContainsAnyExceptInRange(double.MinValue, double.MaxValue)))
        {
            shape = Ordinates.Keep(shape, Ordinates.Of(shape) & ~GeometryOrdinates.M);
        }

        byte[] bytes = new byte[WkbWriter.SizeOf(shape)];
        WkbWriter.Write(shape, bytes);
        return bytes;
    }

    private static object? Plain(object? value) => value switch
    {
        DateTimeOffset or DateTime or DateOnly => UtilityNetworks.At(value)?.ToUnixTimeMilliseconds(),
        double number => double.IsFinite(number) ? number : null,
        Guid id => GlobalIds.Braced(id),
        IEnumerable<string> some => string.Join(", ", some),
        _ => value,
    };
}
