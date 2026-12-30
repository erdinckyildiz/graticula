using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Platform.Catalog;
using Graticula.Platform.Tenancy;

namespace Graticula.Host.RasterFunctions;

/// <summary>One thing a registered function takes, as its <c>getParameterInfo</c> says it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Kind"><c>raster</c>, <c>rasters</c>, <c>numeric</c>, <c>string</c> or <c>boolean</c>.</param>
/// <param name="Value">What it is where nobody gives it, or null.</param>
/// <param name="Required">Whether it has to be given or have a value.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Domain">The only texts it may be, or null.</param>
internal sealed record RasterFunctionParameter(
    string Name, string Kind, JsonNode? Value, bool Required, string DisplayName, string Description, IReadOnlyList<string>? Domain)
{
    /// <summary>Whether it is an image or several.</summary>
    public bool IsRaster => Kind is "raster" or "rasters";

    /// <summary>Reads the list as it is kept.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The parameters.</returns>
    public static IReadOnlyList<RasterFunctionParameter> Read(string json) =>
    [
        .. JsonNode.Parse(json)!.AsArray().Select(p => new RasterFunctionParameter(
            p!["name"]!.GetValue<string>(), p["dataType"]!.GetValue<string>(), p["value"]?.DeepClone(), p["required"]!.GetValue<bool>(),
            p["displayName"]!.GetValue<string>(), p["description"]!.GetValue<string>(),
            p["domain"] is JsonArray domain ? [.. domain.Select(d => d!.GetValue<string>())] : null)),
    ];

    /// <summary>Whether a function that takes these runs on an image by its name alone.</summary>
    /// <param name="parameters">What it takes.</param>
    /// <returns>Whether it does.</returns>
    public static bool RunOnAnImage(IReadOnlyList<RasterFunctionParameter> parameters) =>
        parameters.Count(p => p.IsRaster && p.Required) <= 1 && parameters.All(p => p.IsRaster || !p.Required || p.Value is not null);
}

/// <summary>
/// The raster functions registered in the organization of the work in progress — ADR-395: finds one by its name, checks what it is
/// given, and asks its process.
/// </summary>
internal sealed class CustomRasterRegistry : ICustomRasterRegistry
{
    /// <summary>How long another node's change may go unseen here.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromSeconds(5);

    /// <summary>The most answers remembered: how a function is configured by arguments, and what it makes of an image's bands.</summary>
    private const int MostRemembered = 2000;

    /// <summary>The side of the block a window is computed by.</summary>
    internal const int Block = 1024;

    private readonly IRasterFunctionStore _store;
    private readonly RasterFunctionProcesses _processes;
    private readonly ToolSettings _settings;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, Listed> _listed = new();
    private readonly ConcurrentDictionary<string, Lazy<JsonObject>> _answers = new(StringComparer.Ordinal);

    /// <summary>Over the store and the processes.</summary>
    /// <param name="store">Where the functions are.</param>
    /// <param name="processes">What runs them.</param>
    /// <param name="settings">Whether anything runs here.</param>
    /// <param name="clock">The time.</param>
    public CustomRasterRegistry(IRasterFunctionStore store, RasterFunctionProcesses processes, ToolSettings settings, TimeProvider clock)
    {
        _store = store;
        _processes = processes;
        _settings = settings;
        _clock = clock;
    }

    /// <inheritdoc/>
    public IReadOnlyList<(string Name, string Description)> Ready
    {
        get
        {
            if (_settings.Refusal is not null)
            {
                return [];
            }

            try
            {
                return [.. All().Where(f => RasterFunctionParameter.RunOnAnImage(f.Parameters)).Select(f => (f.Function.Name, f.Function.Description))];
            }
            catch (Exception e) when (StoreOutage.Is(e))
            {
                // A service's document says what it can of itself while the store is away.
                return [];
            }
        }
    }

    /// <summary>Reads the list again at the next question: a function was registered, changed or taken away here.</summary>
    public void Forget() => _listed.TryRemove(TenantScope.Effective, out _);

    /// <inheritdoc/>
    public ICustomRasterFunction? Bind(string name, JsonObject arguments, out string? why)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        why = null;

        if (All().FirstOrDefault(f => f.Function.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } entry)
        {
            return null;
        }

        if (!Given(entry.Function.Name, entry.Parameters, arguments, out List<CustomRasterArgument> rasters, out JsonObject scalars, out why))
        {
            return null;
        }

        RasterFunctionProgram program = ProgramOf(entry.Function);

        try
        {
            JsonObject configured = Remembered(program, "configure", new JsonObject { ["do"] = "configure", ["args"] = scalars.DeepClone() });
            return new Bound(this, program, rasters, [.. rasters.Select(r => entry.Parameters.First(p => p.Name == r.Name).Kind == "rasters")],
                scalars, configured["padding"]!.GetValue<int>());
        }
        catch (RasterFunctionException e)
        {
            why = e.Message;
            return null;
        }
    }

    /// <summary>What a function runs as, from files that are not registered yet: a registration asks it before it keeps it.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="package">Its files.</param>
    /// <returns>The parameters it takes, its own name and description.</returns>
    /// <exception cref="RasterFunctionException">It is not a raster function, or does not run.</exception>
    public JsonObject Describe(string name, RasterFunctionPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        RasterFunctionProgram program = new("new:" + Guid.NewGuid().ToString("N"), name, package.Module, () => package.Files);
        JsonObject described = _processes.Say(program, new JsonObject { ["do"] = "describe" }).Said;
        IReadOnlyList<RasterFunctionParameter> parameters = RasterFunctionParameter.Read(described["parameters"]!.ToJsonString());

        // The template's values stand where the function's own were, as they do in ArcGIS; one the function does not take is said.
        JsonArray kept = described["parameters"]!.AsArray();

        for (int i = 0; i < parameters.Count; i++)
        {
            RasterFunctionParameter p = parameters[i];

            if (!p.IsRaster && package.Values.TryGetValue(p.Name, out JsonNode? value))
            {
                if (Scalar(p, value, out string? wrong) is not { } taken)
                {
                    throw new RasterFunctionException($"The template gives {wrong}");
                }

                kept[i]!["value"] = taken;
            }
        }

        // With everything it needs, it is configured once: what is wrong with it is better heard now than from a map.
        parameters = RasterFunctionParameter.Read(kept.ToJsonString());

        if (parameters.All(p => p.IsRaster || !p.Required || p.Value is not null))
        {
            _processes.Say(program, new JsonObject
            {
                ["do"] = "configure",
                ["args"] = new JsonObject(parameters.Where(p => !p.IsRaster).Select(p => KeyValuePair.Create(p.Name, p.Value?.DeepClone()))),
            });
        }

        return described;
    }

    private IReadOnlyList<Entry> All()
    {
        Guid tenant = TenantScope.Effective;
        DateTimeOffset now = _clock.GetUtcNow();

        if (_listed.TryGetValue(tenant, out Listed? held) && now - held.At < Kept)
        {
            return held.Entries;
        }

        try
        {
            using IDisposable scope = TenantScope.Enter(tenant);
            Dictionary<(Guid, int), Entry> known = held?.Entries.ToDictionary(e => (e.Function.Id, e.Function.Revision)) ?? [];
            Entry[] entries =
            [
                .. _store.List().Select(f => known.TryGetValue((f.Id, f.Revision), out Entry? same)
                    ? same with { Function = f } : new Entry(f, RasterFunctionParameter.Read(f.Parameters))),
            ];
            _listed[tenant] = new Listed(now, entries);
            return entries;
        }
        catch (Exception e) when (held is not null && StoreOutage.Is(e))
        {
            // What was last read is served while the store is away, as the catalogue's services are.
            _listed[tenant] = held with { At = now };
            return held.Entries;
        }
    }

    private RasterFunctionProgram ProgramOf(RegisteredRasterFunction function)
    {
        Guid tenant = TenantScope.Effective;

        return new RasterFunctionProgram(
            $"{function.Id:N}.{function.Revision.ToString(CultureInfo.InvariantCulture)}", function.Name, function.Module, () =>
            {
                // On the process's own thread, which belongs to nobody.
                using IDisposable scope = TenantScope.Enter(tenant);
                return _store.Package(function.Id, function.Revision) is { } zip ? RasterFunctionPackage.Unzip(zip, out _) : null;
            });
    }

    /// <summary>An answer that is the same whenever it is asked, asked once. What went wrong is not remembered.</summary>
    private JsonObject Remembered(RasterFunctionProgram program, string what, JsonObject message)
    {
        string key = $"{program.Key}|{what}|{message.ToJsonString()}";

        if (_answers.Count > MostRemembered)
        {
            _answers.Clear();
        }

        Lazy<JsonObject> asked = _answers.GetOrAdd(key, _ => new Lazy<JsonObject>(() => _processes.Say(program, message).Said));

        try
        {
            return asked.Value;
        }
        catch
        {
            _answers.TryRemove(KeyValuePair.Create(key, asked));
            throw;
        }
    }

    /// <summary>Reads what a caller gave a function by what the function takes.</summary>
    internal static bool Given(
        string name, IReadOnlyList<RasterFunctionParameter> parameters, JsonObject arguments, out List<CustomRasterArgument> rasters,
        out JsonObject scalars, out string? why)
    {
        rasters = [];
        scalars = [];
        why = null;
        Dictionary<string, JsonNode> given = new(StringComparer.OrdinalIgnoreCase);
        RasterFunctionParameter[] images = [.. parameters.Where(p => p.IsRaster)];

        foreach ((string key, JsonNode? value) in arguments)
        {
            // The argument every function written here calls Raster names the one image of a function that calls it otherwise.
            RasterFunctionParameter? named = parameters.FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? (images.Length == 1 && key.Equals("Raster", StringComparison.OrdinalIgnoreCase) ? images[0] : null);

            if (named is null)
            {
                why = $"{name} takes no '{key}'. It takes {string.Join(", ", parameters.Select(p => p.Name))}.";
                return false;
            }

            if (value is not null && !given.TryAdd(named.Name, value))
            {
                why = $"{name} is given '{named.Name}' twice.";
                return false;
            }
        }

        RasterFunctionParameter[] missing = [.. images.Where(p => p.Required && !given.ContainsKey(p.Name))];

        if (missing.Length > 1)
        {
            why = $"{name} takes {string.Join(" and ", missing.Select(p => p.Name))}, and is given none of them.";
            return false;
        }

        bool none = images.All(p => !given.ContainsKey(p.Name)) && missing.Length == 0;

        foreach (RasterFunctionParameter p in images)
        {
            if (!given.TryGetValue(p.Name, out JsonNode? image))
            {
                // One it needs, or the first where nothing was said: the image it is applied to.
                if (p.Required || (none && p == images[0]))
                {
                    rasters.Add(new CustomRasterArgument(p.Name, null));
                }
            }
            else if (image is JsonArray several)
            {
                if (p.Kind != "rasters" || several.Count == 0 || several.Any(s => s is null))
                {
                    why = p.Kind == "rasters" ? $"{name} is given no images for '{p.Name}'." : $"{name} takes one image for '{p.Name}', not a list.";
                    return false;
                }

                rasters.AddRange(several.Select(s => new CustomRasterArgument(p.Name, s!.DeepClone())));
            }
            else
            {
                rasters.Add(new CustomRasterArgument(p.Name, image.DeepClone()));
            }
        }

        foreach (RasterFunctionParameter p in parameters.Where(p => !p.IsRaster))
        {
            if (!given.TryGetValue(p.Name, out JsonNode? value))
            {
                if (p.Value is null && p.Required)
                {
                    why = $"{name} needs '{p.Name}'{(p.Description.Length > 0 ? $": {p.Description}" : ".")}";
                    return false;
                }

                scalars[p.Name] = p.Value?.DeepClone();
                continue;
            }

            if (Scalar(p, value, out string? wrong) is not { } taken)
            {
                why = $"{name} is given {wrong}";
                return false;
            }

            scalars[p.Name] = taken;
        }

        return true;
    }

    private static JsonNode? Scalar(RasterFunctionParameter p, JsonNode value, out string? wrong)
    {
        wrong = null;
        string text = value is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : value.ToJsonString();
        const NumberStyles style = NumberStyles.Float;

        switch (p.Kind)
        {
            case "numeric" when value is JsonValue:
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
                {
                    return whole;
                }

                if (double.TryParse(text, style, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                {
                    return number;
                }

                break;

            case "boolean" when value is JsonValue:
                if (text.ToLowerInvariant() is "true" or "1")
                {
                    return true;
                }

                if (text.ToLowerInvariant() is "false" or "0")
                {
                    return false;
                }

                break;

            case "string" when value is JsonValue:
                if (p.Domain is null)
                {
                    return value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : text;
                }

                if (p.Domain.FirstOrDefault(d => d.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } one)
                {
                    return one;
                }

                wrong = $"'{p.Name}' the value {Short(text)}; it is one of {string.Join(", ", p.Domain)}.";
                return null;
        }

        wrong = $"'{p.Name}' the value {Short(text)}; it is {(p.Kind == "numeric" ? "a number" : p.Kind == "boolean" ? "true or false" : "a text")}.";
        return null;
    }

    private static string Short(string text) => text.Length <= 60 ? text : text[..60] + "…";

    private sealed record Entry(RegisteredRasterFunction Function, IReadOnlyList<RasterFunctionParameter> Parameters);

    private sealed record Listed(DateTimeOffset At, IReadOnlyList<Entry> Entries);

    /// <summary>A function with its arguments.</summary>
    private sealed class Bound(
        CustomRasterRegistry registry, RasterFunctionProgram program, IReadOnlyList<CustomRasterArgument> rasters, bool[] many, JsonObject scalars,
        int margin) : ICustomRasterFunction
    {
        public string Name => program.Name;

        public int Margin => margin;

        public IReadOnlyList<CustomRasterArgument> Rasters => rasters;

        public bool Bytes { get; private set; }

        public IReadOnlyList<BandInfo>? Describe(IReadOnlyList<IReadOnlyList<BandInfo>> inputs, out string? why)
        {
            why = null;

            try
            {
                // Over a window of no place in particular: what it says of its bands is asked, not of their cells.
                JsonObject said = registry.Remembered(program, "info", new JsonObject
                {
                    ["do"] = "info",
                    ["args"] = scalars.DeepClone(),
                    ["inputs"] = Told(inputs),
                    ["place"] = Place(0, 0, 1, 1, 3857, 256, 256, (0, 0, 0, 0)),
                });

                string kind = said["pixelType"]!.GetValue<string>();
                Bytes = kind is "u1" or "t1" or "t2" or "t4";

                return
                [
                    .. said["statistics"]!.AsArray().Select((s, i) => new BandInfo(
                        i, SampleKind.Real32, double.NaN, (s as JsonArray)?[0]?.GetValue<double>(), (s as JsonArray)?[1]?.GetValue<double>())),
                ];
            }
            catch (RasterFunctionException e)
            {
                why = e.Message;
                return null;
            }
        }

        public async Task<CoverageWindow> ComputeAsync(
            IReadOnlyList<CustomRasterInput> inputs, CustomRasterPlace place, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            ArgumentNullException.ThrowIfNull(place);
            CoverageWindow whole = inputs[0].Window;
            int width = whole.Width - place.MarginLeft - place.MarginRight, height = whole.Height - place.MarginTop - place.MarginBottom;
            JsonArray told = Told([.. inputs.Select(i => i.Bands)]);
            int bands = 0;
            double[]? result = null;
            object sizing = new();

            List<(int X, int Y)> blocks = [];

            for (int y = 0; y < height; y += Block)
            {
                for (int x = 0; x < width; x += Block)
                {
                    blocks.Add((x, y));
                }
            }

            await Parallel.ForEachAsync(
                blocks, new ParallelOptions { MaxDegreeOfParallelism = RasterFunctionProcesses.Most, CancellationToken = cancellationToken },
                async (block, stop) =>
                {
                    int w = Math.Min(Block, width - block.X), h = Math.Min(Block, height - block.Y);

                    // Its margin is the window's own where it lies at the window's side, and its neighbours' cells where it does not.
                    int x = place.MarginLeft + block.X, y = place.MarginTop + block.Y;
                    int left = Math.Min(margin, x), top = Math.Min(margin, y);
                    int right = Math.Min(margin, whole.Width - x - w), bottom = Math.Min(margin, whole.Height - y - h);

                    double[][] arrays = [.. inputs.Select(i => Part(i.Window, x - left, y - top, w + left + right, h + top + bottom))];

                    RasterFunctionAnswer answer = await registry._processes.AskAsync(program, new JsonObject
                    {
                        ["do"] = "pixels",
                        ["args"] = scalars.DeepClone(),
                        ["inputs"] = told.DeepClone(),
                        ["place"] = Place(place.Left + (x * place.PixelWidth), place.Top - (y * place.PixelHeight), place.PixelWidth, place.PixelHeight,
                            place.Srid, w, h, (left, top, right, bottom)),
                    }, arrays, w * h, stop).ConfigureAwait(false);

                    int made = answer.Values!.Length / (w * h);

                    lock (sizing)
                    {
                        if (result is null)
                        {
                            bands = made;
                            result = new double[whole.Width * whole.Height * made];
                            Array.Fill(result, double.NaN);
                        }
                        else if (bands != made)
                        {
                            throw new RasterFunctionException($"The raster function '{Name}' answers {bands} bands for one window and {made} for another.");
                        }
                    }

                    for (int row = 0; row < h; row++)
                    {
                        Array.Copy(answer.Values, row * w * made, result, (((y + row) * whole.Width) + x) * made, w * made);
                    }
                }).ConfigureAwait(false);

            return result is null ? throw new RasterFunctionException($"The raster function '{Name}' was asked for a window of no cells.")
                : new CoverageWindow(whole.Width, whole.Height, bands, result);
        }

        private static double[] Part(CoverageWindow window, int x, int y, int width, int height)
        {
            if (x == 0 && y == 0 && width == window.Width && height == window.Height)
            {
                return window.Samples;
            }

            int bands = window.Bands;
            double[] part = new double[width * height * bands];

            for (int row = 0; row < height; row++)
            {
                Array.Copy(window.Samples, (((y + row) * window.Width) + x) * bands, part, row * width * bands, width * bands);
            }

            return part;
        }

        private JsonArray Told(IReadOnlyList<IReadOnlyList<BandInfo>> inputs) =>
        [
            .. inputs.Select((bands, i) => new JsonObject
            {
                // In lower case, as ArcGIS Pro gives them (ADR-395 §4).
                ["name"] = rasters[i].Name.ToLowerInvariant(),
                ["bandCount"] = bands.Count,
                ["pixelType"] = bands.Select(b => b.Kind).Distinct().Count() == 1 ? TypeOf(bands[0].Kind) : "f8",
                ["noData"] = new JsonArray([.. bands.Select(b => Number(b.NoData))]),
                ["statistics"] = new JsonArray([.. bands.Select(b =>
                    Number(b.Minimum) is { } low && Number(b.Maximum) is { } high ? new JsonArray(low, high) : (JsonNode?)null)]),
                ["many"] = many[i],
            }),
        ];

        private static JsonValue? Number(double? value) => value is { } v && double.IsFinite(v) ? JsonValue.Create(v) : null;

        private static string TypeOf(SampleKind kind) => kind switch
        {
            SampleKind.Unsigned8 => "u1",
            SampleKind.Signed16 => "i2",
            SampleKind.Unsigned16 => "u2",
            SampleKind.Signed32 => "i4",
            SampleKind.Real32 => "f4",
            _ => "f8",
        };

        private static JsonObject Place(
            double left, double top, double pixelWidth, double pixelHeight, int srid, int width, int height, (int L, int T, int R, int B) margins) => new()
            {
                ["extent"] = new JsonArray(left, top - (height * pixelHeight), left + (width * pixelWidth), top),
                ["cellWidth"] = pixelWidth,
                ["cellHeight"] = pixelHeight,
                ["srid"] = srid,
                ["width"] = width,
                ["height"] = height,
                ["margins"] = new JsonArray(margins.L, margins.T, margins.R, margins.B),
            };
    }
}
