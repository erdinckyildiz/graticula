using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Coverages;

/// <summary>One raster a custom function takes, and what the caller gave for it — ADR-395.</summary>
/// <param name="Name">The function's name for it.</param>
/// <param name="Given">A function object, an image, <c>"$$"</c>, or nothing, which is <c>"$$"</c>.</param>
public sealed record CustomRasterArgument(string Name, JsonNode? Given);

/// <summary>One raster's values, as a custom function is given them.</summary>
/// <param name="Window">The values.</param>
/// <param name="Bands">Their bands.</param>
public sealed record CustomRasterInput(CoverageWindow Window, IReadOnlyList<BandInfo> Bands);

/// <summary>Where a window lies, and how much of it is margin.</summary>
/// <param name="Left">The ground X of its left edge.</param>
/// <param name="Top">The ground Y of its top edge.</param>
/// <param name="PixelWidth">A cell's width in the reference's units.</param>
/// <param name="PixelHeight">A cell's height, positive.</param>
/// <param name="Srid">The reference.</param>
/// <param name="MarginLeft">Columns on the left that are only there to be read.</param>
/// <param name="MarginTop">Rows at the top.</param>
/// <param name="MarginRight">Columns on the right.</param>
/// <param name="MarginBottom">Rows at the bottom.</param>
public sealed record CustomRasterPlace(
    double Left, double Top, double PixelWidth, double PixelHeight, int Srid,
    int MarginLeft = 0, int MarginTop = 0, int MarginRight = 0, int MarginBottom = 0);

/// <summary>
/// A raster function somebody registered, with its arguments — ADR-395. What computes it is outside the core: this is the port.
/// </summary>
public interface ICustomRasterFunction
{
    /// <summary>The name it is registered by.</summary>
    string Name { get; }

    /// <summary>How many cells beyond a window it needs read.</summary>
    int Margin { get; }

    /// <summary>The rasters it takes, in order; a name that takes several comes once for each.</summary>
    IReadOnlyList<CustomRasterArgument> Rasters { get; }

    /// <summary>What its result's bands are over rasters of these bands. It may run the function, and remembers the answer.</summary>
    /// <param name="inputs">Each raster's bands, in the order of <see cref="Rasters"/>.</param>
    /// <param name="why">Why it cannot be applied to them.</param>
    /// <returns>The bands, or null.</returns>
    IReadOnlyList<BandInfo>? Describe(IReadOnlyList<IReadOnlyList<BandInfo>> inputs, out string? why);

    /// <summary>Whether its result is bytes, which are drawn as they are and not stretched.</summary>
    bool Bytes { get; }

    /// <summary>Computes a window.</summary>
    /// <param name="inputs">The rasters' values, all of the same size, in the order of <see cref="Rasters"/>.</param>
    /// <param name="place">Where the window lies.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A window of the same size, whose margins hold no value; NaN is no value.</returns>
    Task<CoverageWindow> ComputeAsync(IReadOnlyList<CustomRasterInput> inputs, CustomRasterPlace place, CancellationToken cancellationToken);
}

/// <summary>The raster functions registered on this server — ADR-395.</summary>
public interface ICustomRasterRegistry
{
    /// <summary>Those that run on an image by their name alone, with a line about each.</summary>
    IReadOnlyList<(string Name, string Description)> Ready { get; }

    /// <summary>Finds a function and gives it its arguments.</summary>
    /// <param name="name">Its name, in any case.</param>
    /// <param name="arguments">The arguments, by the function's own names.</param>
    /// <param name="why">Why they do not suit it; null when there is no such function.</param>
    /// <returns>The function, or null.</returns>
    ICustomRasterFunction? Bind(string name, JsonObject arguments, out string? why);
}

/// <summary>
/// The registry in force for what is being done now, which the host sets for a request or a job: the parsers of a
/// <c>renderingRule</c> and of a chain are called in many places and know nothing of the server around them.
/// </summary>
public static class CustomRasterFunctions
{
    private static readonly AsyncLocal<ICustomRasterRegistry?> Scope = new();

    /// <summary>The registry, or null where there is none.</summary>
    public static ICustomRasterRegistry? Current => Scope.Value;

    /// <summary>Uses a registry until what is returned is disposed.</summary>
    /// <param name="registry">The registry.</param>
    /// <returns>What ends it.</returns>
    public static IDisposable Use(ICustomRasterRegistry? registry)
    {
        ICustomRasterRegistry? before = Scope.Value;
        Scope.Value = registry;
        return new Ending(before);
    }

    private sealed class Ending(ICustomRasterRegistry? before) : IDisposable
    {
        public void Dispose() => Scope.Value = before;
    }
}
