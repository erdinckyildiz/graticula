using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <summary>A request on a server extension of a feature service, and how its parameters are read.</summary>
/// <param name="Context">The request.</param>
/// <param name="Caller">Who asks.</param>
/// <param name="Service">The service, its layers read in the version that was asked for.</param>
/// <param name="Face">The extension's name in the address.</param>
/// <param name="Cancellation">Cancellation.</param>
internal record ExtensionCall(HttpContext Context, RequestPrincipal Caller, PublishedService Service, string Face, CancellationToken Cancellation)
{
    /// <summary>When it was asked.</summary>
    public DateTimeOffset Now { get; } = Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

    /// <summary>What the layers' shapes are kept in, one for all of them.</summary>
    public int Srid => Service.LayersAndTables.First(l => !l.IsTable).Definition.Srid;

    /// <summary>A parameter, or null when it was not sent.</summary>
    public Task<string?> AskedAsync(string name) => BranchVersioning.AskedAsync(Context, name, Cancellation);

    /// <summary>A parameter that must be there.</summary>
    public async Task<string> NeededAsync(string name) => await AskedAsync(name).ConfigureAwait(false)
        ?? throw new ExtensionCallException(400, ExtensionCalls.Missing, $"'{name}' is required.");

    /// <summary>A parameter that is true or false.</summary>
    public async Task<bool> YesAsync(string name, bool otherwise = false) =>
        await AskedAsync(name).ConfigureAwait(false) is { } said ? said.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) : otherwise;

    /// <summary>A parameter that is a whole number.</summary>
    public async Task<int?> WholeAsync(string name) => await AskedAsync(name).ConfigureAwait(false) is not { } said ? null
        : int.TryParse(said, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n
        : throw new ExtensionCallException(400, ExtensionCalls.Failed, $"'{name}' is a whole number.");

    /// <summary>A parameter that is JSON; null too when it says nothing.</summary>
    public async Task<JsonElement?> JsonAsync(string name)
    {
        if (await AskedAsync(name).ConfigureAwait(false) is not { } said || said.Trim() is "null" or "{}" or "[]")
        {
            return null;
        }

        try
        {
            using JsonDocument read = JsonDocument.Parse(said);
            return read.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ExtensionCallException(400, ExtensionCalls.Failed, $"'{name}' is not JSON.");
        }
    }
}

/// <summary>An operation that is not carried out: its sentence, and the code ArcGIS answers it with.</summary>
internal sealed class ExtensionCallException(int status, int code, string message) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public int Status { get; } = status;

    /// <summary>The code.</summary>
    public int Code { get; } = code;
}

/// <summary>
/// What the extensions of a feature service have in common, as Esri's public REST reference has it for all of them: how they
/// refuse, how they answer later, and how they say what they wrote.
/// </summary>
internal static class ExtensionCalls
{
    /// <summary>The code ArcGIS answers for a parameter that is not there.</summary>
    public const int Missing = -2147208597;

    /// <summary>E_FAIL, which ArcGIS answers where it has no code of its own.</summary>
    public const int Failed = -2147467259;

    private const int MostJobs = 50;

    /// <summary>The most changed features an answer has.</summary>
    public const int MostEdits = 2_000;

    /// <summary>The methods of an operation that only reads.</summary>
    public static readonly string[] GetOrPost = ["GET", "POST"];

    /// <summary>The methods of one that writes.</summary>
    public static readonly string[] OnlyPost = ["POST"];

    /// <summary>What an asynchronous operation answered, and the files of exports: this process's, for an hour.</summary>
    public static readonly ConcurrentDictionary<Guid, (Guid Service, DateTimeOffset At, JsonObject Status)> Jobs = new();

    /// <summary>A refusal, as these services answer it.</summary>
    public static JsonObject Failure(int status, int extended, string message) => new()
    {
        ["success"] = false,
        ["error"] = new JsonObject
        {
            ["code"] = status, ["extendedCode"] = extended, ["message"] = message, ["details"] = new JsonArray(),
        },
    };

    /// <summary>An answer that says it was done, and when.</summary>
    public static JsonObject Done(DateTimeOffset? moment = null)
    {
        JsonObject done = [];

        if (moment is { } at)
        {
            done["moment"] = at.ToUnixTimeMilliseconds();
        }

        done["success"] = true;
        return done;
    }

    /// <summary>Whether the caller owns the service or administers the organization.</summary>
    public static bool Owns(ExtensionCall call) => !call.Caller.Principal.IsAnonymous
        && (call.Service.LayersAndTables[0].Owner == call.Caller.Principal.Id || call.Caller.Authorization.Allows(Privilege.AdminManageAllContent));

    /// <summary>An answer now, or the address where it is, as the request asks.</summary>
    public static async Task<JsonNode> LaterAsync<T>(T call, Func<T, Task<JsonObject>> does)
        where T : ExtensionCall
    {
        JsonObject answer = await does(call).ConfigureAwait(false);

        if (!await call.YesAsync("async").ConfigureAwait(false))
        {
            return answer;
        }

        JsonObject status = new()
        {
            ["status"] = "Completed", ["submissionTime"] = call.Now.ToUnixTimeMilliseconds(),
            ["lastUpdatedTime"] = call.Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeMilliseconds(),
        };

        foreach ((string name, JsonNode? value) in answer)
        {
            status[name] = value?.DeepClone();
        }

        return new JsonObject { ["statusUrl"] = Keep(call, status) };
    }

    /// <summary>Keeps an answer for an hour.</summary>
    /// <returns>The address where it is.</returns>
    public static string Keep(ExtensionCall call, JsonObject what)
    {
        foreach ((Guid old, _) in Jobs.Where(j => call.Now - j.Value.At > TimeSpan.FromHours(1))
            .Concat(Jobs.OrderByDescending(j => j.Value.At).Skip(MostJobs - 1)).ToArray())
        {
            Jobs.TryRemove(old, out _);
        }

        Guid job = Guid.NewGuid();
        Jobs[job] = (call.Service.Id, call.Now, what);
        return $"{FaceOf(call)}/jobs/{job:D}";
    }

    /// <summary>The address of the extension, as the caller reached it.</summary>
    public static string FaceOf(ExtensionCall call)
    {
        string path = ArcGisAddresses.Asked(call.Context), face = "/" + call.Face;
        return $"{TileFaces.Origin(call.Context)}{path[..(path.IndexOf(face, StringComparison.OrdinalIgnoreCase) + face.Length)]}";
    }

    /// <summary>What the operation writes, answered beside it.</summary>
    public static EditNotes Notes(ExtensionCall call, int? outSr) => new(async (layer, ids) =>
    {
        (IFeatureSource source, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>()
            .GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        FeatureServerQueryWriter writer = new(layer.Definition, 0, described.Fields);
        Dictionary<long, JsonNode> found = [];

        foreach (long[] some in ids.Chunk(1000))
        {
            using MemoryStream buffer = new();

            await using (Utf8JsonWriter json = new(buffer))
            {
                await writer.WriteAsync(json, source, new FeatureQuery(
                    some.Length, fields: [.. described.Fields.Select(f => f.Name)], includeGeometry: !layer.IsTable, identities: some,
                    outSrid: layer.IsTable ? null : outSr ?? layer.PublishedSrid)
                {
                    KeepOrdinates = described.StoredOrdinates,
                }, layer.GeometryType, call.Cancellation).ConfigureAwait(false);
            }

            foreach (JsonNode? feature in JsonNode.Parse(buffer.ToArray())!["features"]!.AsArray())
            {
                found[feature!["attributes"]![layer.Definition.IntegerIdentityColumn!]!.GetValue<long>()] = feature.DeepClone();
            }
        }

        return found;
    }, MostEdits);

    /// <summary>Puts what was written into an answer.</summary>
    public static void Say(JsonObject answer, EditNotes notes, int srid)
    {
        answer["exceededTransferLimit"] = notes.Exceeded;
        answer["serviceEdits"] = notes.Answer();
        answer["spatialReference"] = Reference(srid);
    }

    /// <summary>A spatial reference as ArcGIS writes it.</summary>
    public static JsonObject Reference(int srid) => new() { ["wkid"] = srid == 3857 ? 102100 : srid, ["latestWkid"] = srid };

    /// <summary>The <c>outSR</c> of the request.</summary>
    public static async Task<int?> OutSrAsync(ExtensionCall call)
    {
        if (await call.AskedAsync("outSR").ConfigureAwait(false) is not { } sent)
        {
            return null;
        }

        try
        {
            if (!int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out int wkid))
            {
                using JsonDocument read = JsonDocument.Parse(sent);
                wkid = WkidOf(read.RootElement) ?? throw new JsonException();
            }

            return ArcGisGeometryReader.Canonical(wkid);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw new ExtensionCallException(400, Failed, "'outSR' must be a well-known id, or {\"wkid\": id}.");
        }
    }

    /// <summary>The well-known id a spatial reference has.</summary>
    public static int? WkidOf(JsonElement reference) => reference.ValueKind != JsonValueKind.Object ? null
        : reference.TryGetProperty("latestWkid", out JsonElement latest) && latest.ValueKind == JsonValueKind.Number ? latest.GetInt32()
        : reference.TryGetProperty("wkid", out JsonElement wkid) && wkid.ValueKind == JsonValueKind.Number ? wkid.GetInt32() : null;

    /// <summary>A value a request sends, as the field holds it.</summary>
    public static object? ValueOf(FieldDescription field, JsonElement said)
    {
        try
        {
            return said.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : field.Type switch
            {
                FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger => long.Parse(said.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture),
                FieldType.Single or FieldType.Double => double.Parse(said.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture),
                FieldType.Date => DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(said.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture)),
                FieldType.Guid => Guid.Parse(said.ToString()),
                FieldType.Boolean => said.ToString() is "1" or "True" or "true",
                _ => said.ToString(),
            };
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            throw new ExtensionCallException(400, Failed, $"'{said}' is not a value of the field '{field.Name}'.");
        }
    }

    /// <summary>An envelope a request sends, in the layers' own coordinates.</summary>
    public static async Task<(double XMin, double YMin, double XMax, double YMax)> ExtentAsync(ExtensionCall call, JsonElement sent, string name)
    {
        double[] box;

        try
        {
            box = [.. ((string[])["xmin", "ymin", "xmax", "ymax"]).Select(n => sent.GetProperty(n).GetDouble())];
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ExtensionCallException(400, Failed, $"'{name}' is an envelope: xmin, ymin, xmax, ymax and a spatialReference.");
        }

        if (sent.TryGetProperty("spatialReference", out JsonElement reference) && WkidOf(reference) is { } wkid && ArcGisGeometryReader.Canonical(wkid) is var from && from != call.Srid)
        {
            // The sides are bent by the projection, so points along them are taken and not only the corners.
            Geometry[] rim = [.. Enumerable.Range(0, 9).SelectMany(i => Enumerable.Range(0, 9).Where(j => i % 8 == 0 || j % 8 == 0)
                .Select(j => (Geometry)new Point(box[0] + ((box[2] - box[0]) * i / 8), box[1] + ((box[3] - box[1]) * j / 8))))];
            Point[] there = [.. (await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync(rim, from, call.Srid, call.Cancellation).ConfigureAwait(false))
                .Projected.OfType<Point>()];
            return (there.Min(p => p.X), there.Min(p => p.Y), there.Max(p => p.X), there.Max(p => p.Y));
        }

        return (box[0], box[1], box[2], box[3]);
    }
}
