using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Coverages;

/// <summary>One step of a raster function chain — ADR-325 §5.3.</summary>
public abstract record RasterStep
{
    /// <summary>How many cells beyond a window this step and everything under it needs read.</summary>
    public abstract int Reach { get; }
}

/// <summary>An input image, by its position in <see cref="RasterChain.Inputs"/>.</summary>
/// <param name="Input">Which input, from zero.</param>
public sealed record RasterInputStep(int Input) : RasterStep
{
    /// <inheritdoc/>
    public override int Reach => 0;
}

/// <summary>One of the server's raster functions over another step.</summary>
/// <param name="Function">The function, as <see cref="RasterFunction.TryParseRule"/> read it.</param>
/// <param name="Raster">What it is applied to.</param>
public sealed record RasterFunctionStep(RasterFunction Function, RasterStep Raster) : RasterStep
{
    /// <inheritdoc/>
    public override int Reach => Function.Margin + Raster.Reach;
}

/// <summary>
/// ArcGIS's <c>RasterCalculator</c>: an expression over one or more rasters, each named — ADR-325 §5.3. The expression is
/// a <see cref="BandExpression"/> with each name standing for one band, in the order the names are given.
/// </summary>
/// <param name="Names">The names, as given.</param>
/// <param name="Expression">The expression, its names read as bands.</param>
/// <param name="Rasters">The rasters, one a name.</param>
/// <param name="Text">The expression as it was written.</param>
public sealed record RasterCalculatorStep(
    IReadOnlyList<string> Names, BandExpression Expression, IReadOnlyList<RasterStep> Rasters, string Text) : RasterStep
{
    /// <inheritdoc/>
    public override int Reach => Rasters.Max(r => r.Reach);
}

/// <summary>A registered function over the rasters it takes — ADR-395.</summary>
/// <param name="Function">The function, with its arguments.</param>
/// <param name="Rasters">The rasters, in the order of its <see cref="ICustomRasterFunction.Rasters"/>.</param>
public sealed record RasterCustomStep(ICustomRasterFunction Function, IReadOnlyList<RasterStep> Rasters) : RasterStep
{
    /// <inheritdoc/>
    public override int Reach => Function.Margin + Rasters.Max(r => r.Reach);
}

/// <summary>
/// Where the chain's result lies: the first input's grid, at full resolution, trimmed to a window of it — ADR-325 §5.4.
/// </summary>
/// <param name="Left">The ground X of the left edge.</param>
/// <param name="Top">The ground Y of the top edge.</param>
/// <param name="PixelWidth">A cell's width in ground units.</param>
/// <param name="PixelHeight">A cell's height in ground units, positive.</param>
/// <param name="Width">Cells across.</param>
/// <param name="Height">Cells down.</param>
/// <param name="Srid">The reference.</param>
/// <param name="Geographic">Whether the reference is geographic.</param>
public sealed record RasterGrid(
    double Left, double Top, double PixelWidth, double PixelHeight, int Width, int Height, int Srid, bool Geographic);

/// <summary>
/// Where a chain reads one input's values, on the result's grid — ADR-325 §5.4. Implemented over an
/// <see cref="ICoverageReader"/> by <see cref="RasterGridSource"/>.
/// </summary>
public interface IRasterSource
{
    /// <summary>The input's bands.</summary>
    IReadOnlyList<BandInfo> Bands { get; }

    /// <summary>Reads a window of the result's grid, which may reach past it; cells off the image have no value.</summary>
    /// <param name="x">Left column, on the result's grid.</param>
    /// <param name="y">Top row, on the result's grid.</param>
    /// <param name="width">Columns.</param>
    /// <param name="height">Rows.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The values.</returns>
    Task<CoverageWindow> ReadAsync(int x, int y, int width, int height, CancellationToken cancellationToken);
}

/// <summary>
/// A raster function chain as ArcGIS's <c>GenerateRaster</c> takes it — ADR-325: parsed from <c>rasterFunction</c> and
/// <c>functionArguments</c>, fitted to its inputs' bands, and computed block by block.
/// </summary>
/// <remarks>
/// <para>
/// <b>No function is computed here.</b> Each step is one of <see cref="RasterFunction"/>'s, read by its own
/// <see cref="RasterFunction.TryParseRule"/> with the step's <c>Raster</c> argument taken out, and applied by its own
/// <see cref="RasterFunction.Apply(CoverageWindow, double, double, IReadOnlyList{BandInfo}, ValueTuple{double, double, double, double}?)"/>;
/// the calculator's expression is a <see cref="BandExpression"/>. What is new is the nesting: each step reads what is
/// under it a margin wider, applies itself, and cuts the margin off again — the same widening the image service does for
/// one function (ADR-136), done once per step.
/// </para>
/// <para>
/// <b>The edge of the first image is the edge of the world</b>, as it is for a drawn function: a window reaching past it is
/// read only as far as the image goes, and a surface step repeats the edge cell there. A window that reaches past the
/// result's trimmed grid but not past the image reads real cells.
/// </para>
/// </remarks>
public sealed class RasterChain
{
    /// <summary>The most function steps a chain may have — ADR-325 §5.8.</summary>
    public const int MaximumSteps = 8;

    /// <summary>The most inputs a chain may name — ADR-325 §5.8.</summary>
    public const int MaximumInputs = 8;

    /// <summary>The arguments a function object may carry beside its function and its arguments, which describe it.</summary>
    private static readonly string[] Describing = ["variableName", "name", "description", "help", "type", "outputPixelType", "rasterFunctionInfos"];

    private RasterChain(RasterStep root, IReadOnlyList<string> inputs)
    {
        Root = root;
        Inputs = inputs;
    }

    /// <summary>The last step, whose result is the output.</summary>
    public RasterStep Root { get; }

    /// <summary>
    /// The inputs, each as the request named it — <c>{"url": …}</c>, <c>{"itemId": …}</c> or a bare URL, as JSON text —
    /// in the order <see cref="RasterInputStep.Input"/> counts them. The first is the one whose grid the result takes.
    /// </summary>
    public IReadOnlyList<string> Inputs { get; }

    /// <summary>The functions, outermost first, by ArcGIS's names: what a job's messages say it ran.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            List<string> names = [];

            void Walk(RasterStep step)
            {
                switch (step)
                {
                    case RasterFunctionStep f:
                        names.Add(f.Function.Name);
                        Walk(f.Raster);
                        break;
                    case RasterCalculatorStep c:
                        names.Add("RasterCalculator");
                        foreach (RasterStep r in c.Rasters) Walk(r);
                        break;
                    case RasterCustomStep c:
                        names.Add(c.Function.Name);
                        foreach (RasterStep r in c.Rasters) Walk(r);
                        break;
                }
            }

            Walk(Root);
            return names;
        }
    }

    /// <summary>
    /// Reads <c>GenerateRaster</c>'s <c>rasterFunction</c> and <c>functionArguments</c> — ADR-325 §5.2.
    /// </summary>
    /// <param name="rasterFunction">A function's name, or a function object, possibly a chain.</param>
    /// <param name="functionArguments">With a name, the function's arguments; with an object, the variables it names.</param>
    /// <param name="chain">The chain, when it read.</param>
    /// <param name="error">Why not, naming what was refused.</param>
    /// <returns>Whether it read.</returns>
    public static bool TryParse(string? rasterFunction, string? functionArguments, out RasterChain? chain, out string? error)
    {
        chain = null;
        error = null;
        string text = (rasterFunction ?? string.Empty).Trim();

        if (text.Length == 0)
        {
            error = "rasterFunction is required: a function's name, such as Slope, or a raster function object "
                + "{\"rasterFunction\": \"Slope\", \"rasterFunctionArguments\": {…}}.";
            return false;
        }

        // D-523: the ArcGIS API for Python's generate_raster(layer) sends the layer printed as text (str(layer)), since the
        // parameter is a GPString; its save() is the call that sends the layer's function as JSON.
        if (text.StartsWith("<ImageryLayer", StringComparison.Ordinal) || text.StartsWith("<Raster url", StringComparison.Ordinal))
        {
            error = $"rasterFunction is a layer printed as text ({(text.Length > 60 ? text[..60] + "…" : text)}), not a raster "
                + "function. With the ArcGIS API for Python, call the layer's save(\"<name>\"), which sends its functions as JSON.";
            return false;
        }

        if (text.StartsWith('<'))
        {
            error = "rasterFunction is the contents of a raster function template (.rft.xml), which this server does not read. "
                + "Send the function as JSON: {\"rasterFunction\": \"<name>\", \"rasterFunctionArguments\": {…}}.";
            return false;
        }

        JsonObject variables;

        try
        {
            // D-523: JSON null is no arguments. The ArcGIS API for Python sends `null` for an ImageryLayer's save(), whose
            // function carries its inputs inside it (json.dumps(None)), and was refused for it.
            variables = string.IsNullOrWhiteSpace(functionArguments) || functionArguments.Trim() == "null"
                ? []
                : JsonNode.Parse(functionArguments) as JsonObject
                    ?? throw new JsonException();
        }
        catch (JsonException)
        {
            error = "functionArguments is a JSON object.";
            return false;
        }

        JsonObject root;

        try
        {
            if (text.StartsWith('{'))
            {
                root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException();

                // With an object, functionArguments only binds the variable its leaves name: "$$" is Raster.
                if (variables.Select(p => p.Key).FirstOrDefault(k => !k.Equals("Raster", StringComparison.OrdinalIgnoreCase)) is { } stray)
                {
                    error = $"functionArguments names '{stray}'. With a raster function object, functionArguments only binds the "
                        + "input its \"$$\" stands for, as {\"Raster\": {\"url\": …}}; put a function's own arguments in its "
                        + "rasterFunctionArguments.";
                    return false;
                }
            }
            else
            {
                // A name: functionArguments are the function's arguments, its input among them.
                root = new JsonObject { ["rasterFunction"] = text, ["rasterFunctionArguments"] = variables.DeepClone() };
                variables = [];
            }
        }
        catch (JsonException)
        {
            error = "rasterFunction is not JSON, and not a function's name either.";
            return false;
        }

        Parser parser = new(variables);
        RasterStep? step = parser.Step(root, out error);

        if (step is null)
        {
            return false;
        }

        if (step is RasterInputStep)
        {
            error = "rasterFunction names an image and no function to apply to it. GenerateRaster writes a function's result.";
            return false;
        }

        chain = new RasterChain(step, parser.Inputs);
        return true;
    }

    /// <summary>
    /// Checks every step against the bands of what it is applied to, and says what the result's bands are — or why a step
    /// cannot be applied, naming it.
    /// </summary>
    /// <param name="inputBands">Each input's bands, in <see cref="Inputs"/>' order.</param>
    /// <param name="bands">The result's bands.</param>
    /// <param name="error">Why not.</param>
    /// <returns>Whether the chain fits.</returns>
    public bool TryFit(IReadOnlyList<IReadOnlyList<BandInfo>> inputBands, out IReadOnlyList<BandInfo>? bands, out string? error)
    {
        ArgumentNullException.ThrowIfNull(inputBands);
        error = null;
        string? why = null;

        IReadOnlyList<BandInfo>? Fit(RasterStep step)
        {
            switch (step)
            {
                case RasterInputStep input:
                    return inputBands[input.Input];

                case RasterFunctionStep f:
                {
                    IReadOnlyList<BandInfo>? under = Fit(f.Raster);

                    if (under is null)
                    {
                        return null;
                    }

                    if (!f.Function.FitsBands(under.Count, out string? refused))
                    {
                        why = refused!.Replace("`renderingRule` asks for", "The chain asks for", StringComparison.Ordinal)
                            .Replace("this image service is", "what it is applied to is", StringComparison.Ordinal);
                        return null;
                    }

                    return f.Function.ResultBandsFor(under);
                }

                case RasterCustomStep c:
                {
                    IReadOnlyList<BandInfo>[] under = new IReadOnlyList<BandInfo>[c.Rasters.Count];

                    for (int i = 0; i < under.Length; i++)
                    {
                        if (Fit(c.Rasters[i]) is not { } fitted)
                        {
                            return null;
                        }

                        under[i] = fitted;
                    }

                    return c.Function.Describe(under, out why);
                }

                case RasterCalculatorStep c:
                {
                    for (int i = 0; i < c.Rasters.Count; i++)
                    {
                        IReadOnlyList<BandInfo>? under = Fit(c.Rasters[i]);

                        if (under is null)
                        {
                            return null;
                        }

                        if (under.Count != 1)
                        {
                            why = $"RasterCalculator's '{c.Names[i]}' has {under.Count} bands; the calculator here takes rasters of one "
                                + "band each. Choose one with ExtractBand first.";
                            return null;
                        }
                    }

                    return RasterFunction.ResultBands;
                }

                default:
                    throw new InvalidOperationException("A step of no known kind.");
            }
        }

        bands = Fit(Root);
        error = why;
        return bands is not null;
    }

    /// <summary>
    /// Computes one block of the result.
    /// </summary>
    /// <param name="sources">Each input, read on the result's grid, in <see cref="Inputs"/>' order.</param>
    /// <param name="grid">The result's grid.</param>
    /// <param name="domain">
    /// The first image's own extent on the result's grid, in cells — left, top, right, bottom, the right and bottom
    /// exclusive: how far a step may read beyond a block.
    /// </param>
    /// <param name="x">The block's left column.</param>
    /// <param name="y">The block's top row.</param>
    /// <param name="width">Its columns.</param>
    /// <param name="height">Its rows.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result's values over the block, its bands interleaved by pixel.</returns>
    public async Task<CoverageWindow> ComputeAsync(
        IReadOnlyList<IRasterSource> sources,
        RasterGrid grid,
        (int Left, int Top, int Right, int Bottom) domain,
        int x,
        int y,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(grid);

        (CoverageWindow window, _) = await StepAsync(Root, sources, grid, domain, x, y, width, height, cancellationToken)
            .ConfigureAwait(false);
        return window;
    }

    private static async Task<(CoverageWindow Window, IReadOnlyList<BandInfo> Bands)> StepAsync(
        RasterStep step,
        IReadOnlyList<IRasterSource> sources,
        RasterGrid grid,
        (int Left, int Top, int Right, int Bottom) domain,
        int x,
        int y,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        switch (step)
        {
            case RasterInputStep input:
            {
                IRasterSource source = sources[input.Input];
                return (await source.ReadAsync(x, y, width, height, cancellationToken).ConfigureAwait(false), source.Bands);
            }

            case RasterCustomStep c:
            {
                (int left, int top, int right, int bottom) = Widened(c.Function.Margin, domain, x, y, width, height);
                CustomRasterInput[] inputs = new CustomRasterInput[c.Rasters.Count];

                for (int i = 0; i < inputs.Length; i++)
                {
                    (CoverageWindow read, IReadOnlyList<BandInfo> held) = await StepAsync(
                        c.Rasters[i], sources, grid, domain, x - left, y - top, width + left + right, height + top + bottom, cancellationToken)
                        .ConfigureAwait(false);
                    inputs[i] = new CustomRasterInput(read, held);
                }

                CoverageWindow computed = await c.Function.ComputeAsync(
                    inputs,
                    new CustomRasterPlace(
                        grid.Left + ((x - left) * grid.PixelWidth), grid.Top - ((y - top) * grid.PixelHeight), grid.PixelWidth, grid.PixelHeight,
                        grid.Srid, left, top, right, bottom),
                    cancellationToken).ConfigureAwait(false);

                return (Cut(computed, left, top, width, height),
                    c.Function.Describe([.. inputs.Select(i => i.Bands)], out _) ?? RasterFunction.ResultBands);
            }

            case RasterFunctionStep f:
            {
                RasterFunction function = f.Function;

                // Widened by the function's margin, as far as the first image goes.
                (int left, int top, int right, int bottom) = Widened(function.Margin, domain, x, y, width, height);
                int wideX = x - left, wideY = y - top, wideWidth = width + left + right, wideHeight = height + top + bottom;

                (CoverageWindow under, IReadOnlyList<BandInfo> bands) = await StepAsync(
                    f.Raster, sources, grid, domain, wideX, wideY, wideWidth, wideHeight, cancellationToken).ConfigureAwait(false);

                // ADR-136: a cell's size in metres at the block's latitude; a clip is told where the window lies.
                double latitude = grid.Top - ((y + (height / 2.0)) * grid.PixelHeight);
                (double metresX, double metresY) = RasterFunction.Metres(grid.PixelWidth, grid.PixelHeight, grid.Geographic, latitude);
                CoverageWindow applied = function.Apply(
                    under, metresX, metresY, bands,
                    (grid.Left + (wideX * grid.PixelWidth), grid.Top - (wideY * grid.PixelHeight), grid.PixelWidth, grid.PixelHeight));

                return (Cut(applied, left, top, width, height), function.ResultBandsFor(bands));
            }

            case RasterCalculatorStep c:
            {
                CoverageWindow[] values = new CoverageWindow[c.Rasters.Count];
                double?[] absent = new double?[c.Rasters.Count];

                for (int i = 0; i < c.Rasters.Count; i++)
                {
                    (CoverageWindow read, IReadOnlyList<BandInfo> bands) = await StepAsync(
                        c.Rasters[i], sources, grid, domain, x, y, width, height, cancellationToken).ConfigureAwait(false);
                    values[i] = read;
                    absent[i] = bands.Count > 0 ? bands[0].NoData : null;
                }

                int pixels = width * height;
                double[] result = new double[pixels];

                for (int p = 0; p < pixels; p++)
                {
                    int pixel = p;
                    result[p] = c.Expression.Evaluate(band =>
                    {
                        if (band >= values.Length)
                        {
                            return double.NaN;
                        }

                        CoverageWindow w = values[band];
                        double v = w.Samples[pixel * w.Bands];
                        return double.IsNaN(v) || (absent[band] is { } nd && v == nd) ? double.NaN : v;
                    });
                }

                return (new CoverageWindow(width, height, 1, result), RasterFunction.ResultBands);
            }

            default:
                throw new InvalidOperationException("A step of no known kind.");
        }
    }

    /// <summary>How far a block may be read beyond its sides for a margin: no further than the first image goes.</summary>
    private static (int Left, int Top, int Right, int Bottom) Widened(
        int margin, (int Left, int Top, int Right, int Bottom) domain, int x, int y, int width, int height) =>
        (Math.Max(0, Math.Min(margin, x - domain.Left)),
            Math.Max(0, Math.Min(margin, y - domain.Top)),
            Math.Max(0, Math.Min(margin, domain.Right - (x + width))),
            Math.Max(0, Math.Min(margin, domain.Bottom - (y + height))));

    /// <summary>The part of a window that starts <paramref name="left"/> across and <paramref name="top"/> down.</summary>
    private static CoverageWindow Cut(CoverageWindow window, int left, int top, int width, int height)
    {
        if (left == 0 && top == 0 && width == window.Width && height == window.Height)
        {
            return window;
        }

        int bands = window.Bands;
        double[] cut = new double[width * height * bands];

        for (int row = 0; row < height; row++)
        {
            Array.Copy(window.Samples, (((row + top) * window.Width) + left) * bands, cut, row * width * bands, width * bands);
        }

        return new CoverageWindow(width, height, bands, cut);
    }

    /// <summary>Reads function objects into steps, collecting the inputs they name.</summary>
    private sealed class Parser(JsonObject variables)
    {
        private readonly List<string> _inputs = [];
        private int _steps;
        private RasterStep? _bound;
        private bool _binding;

        public IReadOnlyList<string> Inputs => _inputs;

        public RasterStep? Step(JsonNode? node, out string? error)
        {
            error = null;

            switch (node)
            {
                case JsonValue value when value.TryGetValue(out string? text):
                {
                    if (text == "$$")
                    {
                        JsonNode? bound = variables.FirstOrDefault(p => p.Key.Equals("Raster", StringComparison.OrdinalIgnoreCase)).Value;

                        if (bound is null)
                        {
                            error = "The chain's \"$$\" stands for functionArguments' Raster, and functionArguments has no Raster.";
                            return null;
                        }

                        // Read once, and the same input wherever "$$" is used again; "$$" within what it is bound to would
                        // never end, so it is refused.
                        if (_bound is not null)
                        {
                            return _bound;
                        }

                        if (_binding)
                        {
                            error = "functionArguments' Raster uses \"$$\", which stands for itself.";
                            return null;
                        }

                        _binding = true;
                        _bound = Step(bound, out error);
                        _binding = false;
                        return _bound;
                    }

                    if (text.Contains("/rest/services/", StringComparison.OrdinalIgnoreCase))
                    {
                        return Input(JsonSerializer.Serialize(new { url = text }), out error);
                    }

                    error = $"The chain's raster '{text}' is neither \"$$\", an image service's URL nor a function object. "
                        + "Name an input as {\"url\": \"…/ImageServer\"} or {\"itemId\": \"…\"}.";
                    return null;
                }

                case JsonObject o when o.ContainsKey("rasterFunction"):
                    return Function(o, out error);

                case JsonObject o when o.ContainsKey("uri"):
                    error = "An input named by `uri` (a cloud store or a shared path) is not read here. Name one of this server's "
                        + "image services, {\"url\": \"…/ImageServer\"} or {\"itemId\": \"…\"}.";
                    return null;

                case JsonObject o when o.ContainsKey("url") || o.ContainsKey("itemId"):
                {
                    JsonObject named = [];

                    foreach (string key in (string[])["url", "itemId"])
                    {
                        if (o[key] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0)
                        {
                            named[key] = s;
                        }
                    }

                    return Input(named.ToJsonString(), out error);
                }

                default:
                    error = "A raster in the chain is a function object, an image service as {\"url\": …} or {\"itemId\": …}, or \"$$\".";
                    return null;
            }
        }

        private RasterInputStep? Input(string named, out string? error)
        {
            error = null;
            int at = _inputs.IndexOf(named);

            if (at >= 0)
            {
                return new RasterInputStep(at);
            }

            if (_inputs.Count == MaximumInputs)
            {
                error = $"The chain names more than {MaximumInputs} images; GenerateRaster here takes at most {MaximumInputs}.";
                return null;
            }

            _inputs.Add(named);
            return new RasterInputStep(_inputs.Count - 1);
        }

        private RasterStep? Function(JsonObject o, out string? error)
        {
            error = null;

            if (++_steps > MaximumSteps)
            {
                error = $"The chain has more than {MaximumSteps} functions; GenerateRaster here applies at most {MaximumSteps}.";
                return null;
            }

            string name = o["rasterFunction"] is JsonValue n && n.TryGetValue(out string? s) ? s.Trim() : string.Empty;

            if (o.Select(p => p.Key).FirstOrDefault(k => k != "rasterFunction" && k != "rasterFunctionArguments"
                && !Describing.Contains(k, StringComparer.Ordinal)) is { } unknown)
            {
                error = $"The function object for '{name}' has '{unknown}', which this server does not read.";
                return null;
            }

            // The result's type is the function's; a different one asked for is refused rather than ignored.
            if (o["outputPixelType"] is JsonValue pixel && pixel.TryGetValue(out string? asked)
                && !string.IsNullOrEmpty(asked) && !asked.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase)
                && !asked.Equals("F32", StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{name}' asks for outputPixelType {asked}; a function's result is written here as 32-bit floats (F32), "
                    + "or in the image's own type for Clip, Mask and ExtractBand. Leave outputPixelType out.";
                return null;
            }

            JsonObject arguments = o["rasterFunctionArguments"] as JsonObject ?? [];

            if (name.Equals("RasterCalculator", StringComparison.OrdinalIgnoreCase))
            {
                return Calculator(arguments, out error);
            }

            // ADR-395: one somebody registered, whose rasters have the names it gives them.
            if (!RasterFunction.IsTaken(name) && CustomRasterFunctions.Current is { } registry)
            {
                if (registry.Bind(name, arguments, out error) is { } registered)
                {
                    List<RasterStep> steps = [];

                    foreach (CustomRasterArgument one in registered.Rasters)
                    {
                        if (Step(one.Given ?? JsonValue.Create("$$"), out error) is not { } taken)
                        {
                            return null;
                        }

                        steps.Add(taken);
                    }

                    return new RasterCustomStep(registered, steps);
                }

                if (error is not null)
                {
                    return null;
                }
            }

            // The function's own arguments, read by the image service's own parser with the input taken out.
            JsonNode? raster = null;
            JsonObject own = [];

            foreach ((string key, JsonNode? value) in arguments)
            {
                if (key.Equals("Raster", StringComparison.OrdinalIgnoreCase))
                {
                    raster = value;
                }
                else
                {
                    own[key] = value?.DeepClone();
                }
            }

            string rule = new JsonObject { ["rasterFunction"] = name, ["rasterFunctionArguments"] = own }.ToJsonString();

            if (!RasterFunction.TryParseRule(rule, out RasterFunction? function, out string? refused))
            {
                error = refused!.Replace("`renderingRule` asks for the raster function", "The chain asks for the raster function", StringComparison.Ordinal)
                    .Replace("this image service applies", "GenerateRaster here applies", StringComparison.Ordinal)
                    .Replace("`renderingRule`", "The chain", StringComparison.Ordinal);
                return null;
            }

            // Esri's default for a function's raster is "$$".
            RasterStep? under = Step(raster ?? JsonValue.Create("$$"), out error);

            if (under is null)
            {
                return null;
            }

            return function is null || function.Kind == RasterFunctionKind.None ? under : new RasterFunctionStep(function, under);
        }

        private RasterCalculatorStep? Calculator(JsonObject arguments, out string? error)
        {
            error = null;

            foreach ((string key, JsonNode? value) in arguments)
            {
                switch (key)
                {
                    case "InputNames" or "Expression" or "Rasters" or "MatchVariable" or "UnionDimension":
                        break;

                    // FirstOf, ArcGIS's default for both: the first raster's extent and cell size.
                    case "ExtentType" or "CellsizeType":
                        if (value is not null && !(value is JsonValue v && ((v.TryGetValue(out int i) && i == 0)
                            || (v.TryGetValue(out string? t) && (t == "0" || t.Equals("FirstOf", StringComparison.OrdinalIgnoreCase))))))
                        {
                            error = $"RasterCalculator's {key} {value.ToJsonString()} is not applied here: the result takes the first "
                                + "raster's extent and cell size (FirstOf, 0). IntersectionOf, UnionOf and the rest are refused "
                                + "rather than approximated.";
                            return null;
                        }

                        break;

                    default:
                        error = $"RasterCalculator's argument '{key}' is not read here; it takes InputNames, Expression and Rasters.";
                        return null;
                }
            }

            string[] names = arguments["InputNames"] switch
            {
                JsonArray a => [.. a.Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : string.Empty)],
                JsonValue v when v.TryGetValue(out string? s) => [.. s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)],
                _ => [],
            };
            JsonArray? rasters = arguments["Rasters"] as JsonArray;
            string expression = arguments["Expression"] is JsonValue e && e.TryGetValue(out string? x) ? x : string.Empty;

            if (names.Length == 0 || rasters is null || names.Length != rasters.Count)
            {
                error = "RasterCalculator takes InputNames and Rasters, one name for each raster, and an Expression over the names.";
                return null;
            }

            if (names.FirstOrDefault(n => !Regex.IsMatch(n, "^[A-Za-z_][A-Za-z0-9_]*$")) is { } bad)
            {
                error = $"RasterCalculator's input name '{bad}' is not a name: letters, digits and _, starting with a letter.";
                return null;
            }

            if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            {
                error = "RasterCalculator's InputNames name each raster once.";
                return null;
            }

            // Each name becomes B1, B2… in the order given, and BandExpression reads the rest.
            string? unknown = null;
            string translated = Regex.Replace(expression, "[A-Za-z_][A-Za-z0-9_]*", m =>
            {
                int at = Array.FindIndex(names, n => n.Equals(m.Value, StringComparison.OrdinalIgnoreCase));

                if (at < 0)
                {
                    unknown ??= m.Value;
                    return m.Value;
                }

                return "B" + (at + 1).ToString(CultureInfo.InvariantCulture);
            });

            if (unknown is not null)
            {
                error = $"RasterCalculator's Expression uses '{unknown}', which is none of its InputNames ({string.Join(", ", names)}). "
                    + "The expression here takes the names, numbers, + - * /, and parentheses.";
                return null;
            }

            if (!BandExpression.TryParse(translated, out BandExpression? parsed, out string? refused))
            {
                error = $"RasterCalculator's Expression '{expression}' could not be read: "
                    + (string.IsNullOrWhiteSpace(expression) ? "it is empty." : refused);
                return null;
            }

            List<RasterStep> steps = [];

            foreach (JsonNode? raster in rasters)
            {
                if (Step(raster, out error) is not { } step)
                {
                    return null;
                }

                steps.Add(step);
            }

            return new RasterCalculatorStep(names, parsed!, steps, expression);
        }
    }
}

/// <summary>
/// One image read onto a chain's grid — ADR-325 §5.4. The image whose grid it is reads straight through; another, in the
/// same reference, is sampled at each cell's centre by the run's resampling method (nearest neighbour unless
/// <c>resamplingMethod</c> says otherwise, D-521), with no value off its edge.
/// </summary>
public sealed class RasterGridSource : IRasterSource
{
    private readonly ICoverageReader _reader;
    private readonly CoverageInfo _info;
    private readonly RasterGrid _grid;
    private readonly int _offsetX;
    private readonly int _offsetY;
    private readonly bool _aligned;
    private readonly RasterResampling _method;

    /// <summary>Reads an image onto a grid.</summary>
    /// <param name="reader">The image, opened.</param>
    /// <param name="grid">The chain's grid.</param>
    /// <param name="method">How a cell not on the image's own grid is sampled.</param>
    public RasterGridSource(ICoverageReader reader, RasterGrid grid, RasterResampling method = RasterResampling.Nearest)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(grid);
        _reader = reader;
        _info = reader.Info;
        _grid = grid;
        _method = method;

        double dx = (grid.Left - _info.Extent.MinX) / _info.PixelWidth;
        double dy = (_info.Extent.MaxY - grid.Top) / _info.PixelHeight;
        _offsetX = (int)Math.Round(dx);
        _offsetY = (int)Math.Round(dy);

        // On the image's own grid when the cells coincide: read straight through, no sampling.
        _aligned = Math.Abs(grid.PixelWidth - _info.PixelWidth) <= _info.PixelWidth * 1e-9
            && Math.Abs(grid.PixelHeight - _info.PixelHeight) <= _info.PixelHeight * 1e-9
            && Math.Abs(dx - _offsetX) < 1e-6 && Math.Abs(dy - _offsetY) < 1e-6;
    }

    /// <inheritdoc/>
    public IReadOnlyList<BandInfo> Bands => _info.Bands;

    /// <inheritdoc/>
    public async Task<CoverageWindow> ReadAsync(int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        if (_aligned)
        {
            int left = x + _offsetX, top = y + _offsetY;

            // Wholly inside: the reader's own window.
            if (left >= 0 && top >= 0 && left + width <= _info.Width && top + height <= _info.Height)
            {
                return await _reader.ReadAsync(0, left, top, width, height, cancellationToken).ConfigureAwait(false);
            }
        }

        // Each cell's centre on the image, in its pixels; off the image, no value.
        double[] columns = new double[width * height];
        double[] rows = new double[width * height];

        for (int j = 0; j < height; j++)
        {
            double row = (_info.Extent.MaxY - (_grid.Top - ((y + j + 0.5) * _grid.PixelHeight))) / _info.PixelHeight;

            for (int i = 0; i < width; i++)
            {
                columns[(j * width) + i] = (_grid.Left + ((x + i + 0.5) * _grid.PixelWidth) - _info.Extent.MinX) / _info.PixelWidth;
                rows[(j * width) + i] = row;
            }
        }

        double scale = Math.Max(_grid.PixelWidth / _info.PixelWidth, _grid.PixelHeight / _info.PixelHeight);
        return await GridSampler.SampleAsync(_reader, columns, rows, width, height, _aligned ? RasterResampling.Nearest : _method, scale, cancellationToken)
            .ConfigureAwait(false);
    }
}
