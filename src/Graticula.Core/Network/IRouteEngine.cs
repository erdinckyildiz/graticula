using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Network;

/// <summary>A position in WGS 84 longitude and latitude, degrees.</summary>
/// <param name="Lon">Longitude.</param>
/// <param name="Lat">Latitude.</param>
public readonly record struct RoutePosition(double Lon, double Lat);

/// <summary>What a route engine is asked to minimise.</summary>
public enum RouteMetric
{
    /// <summary>Travel time.</summary>
    Minutes,

    /// <summary>Distance.</summary>
    Meters,
}

/// <summary>One instruction of a route an engine found.</summary>
/// <param name="Text">The sentence, in the language asked for when the engine has it.</param>
/// <param name="Type">ArcGIS's <c>esriDMT…</c> manoeuvre type.</param>
/// <param name="Meters">Its length.</param>
/// <param name="Minutes">Its time.</param>
/// <param name="Shape">Its part of the route's line.</param>
public sealed record EngineManeuver(string Text, string Type, double Meters, double Minutes, IReadOnlyList<RoutePosition> Shape);

/// <summary>A route an engine found through ordered stops.</summary>
/// <param name="Meters">Its length.</param>
/// <param name="Minutes">Its time.</param>
/// <param name="Shape">Its line, start to finish.</param>
/// <param name="Maneuvers">Its instructions, departure to arrival.</param>
public sealed record EngineRoute(double Meters, double Minutes, IReadOnlyList<RoutePosition> Shape, IReadOnlyList<EngineManeuver> Maneuvers);

/// <summary>The area reached within one break.</summary>
/// <param name="Break">The break, in the metric asked for: minutes, or metres.</param>
/// <param name="Rings">Its rings, each closed; outer rings first as the engine gave them.</param>
public sealed record EngineIsochrone(double Break, IReadOnlyList<IReadOnlyList<RoutePosition>> Rings);

/// <summary>A source-to-target cost; both NaN when the target cannot be reached.</summary>
/// <param name="Meters">The distance.</param>
/// <param name="Minutes">The time.</param>
/// <param name="Shape">The path's shape, when the matrix was asked for shapes and the engine drew one; else null.</param>
public readonly record struct EngineCost(double Meters, double Minutes, IReadOnlyList<RoutePosition>? Shape = null)
{
    /// <summary>Whether the target was reached.</summary>
    public bool Reached => !double.IsNaN(Meters) && !double.IsNaN(Minutes);
}

/// <summary>
/// A routing engine outside this process — ADR-323 §5.1. Every type here is ours, so no engine's vocabulary reaches the
/// NAServer that answers through it. A null answer is <i>no solution</i>; an engine that cannot answer throws
/// <see cref="RouteEngineUnavailableException"/>.
/// </summary>
public interface IRouteEngine
{
    /// <summary>A route through the stops in order, or null when there is none.</summary>
    /// <param name="stops">Two or more stops.</param>
    /// <param name="metric">What to minimise.</param>
    /// <param name="avoid">Positions the route may not pass.</param>
    /// <param name="language">A two-letter language for the instructions, or null for English.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The route.</returns>
    Task<EngineRoute?> RouteAsync(
        IReadOnlyList<RoutePosition> stops, RouteMetric metric, IReadOnlyList<RoutePosition> avoid, string? language,
        CancellationToken cancellationToken);

    /// <summary>The area reached from (or, reversed, to) a position within each break; null when it cannot be placed.</summary>
    /// <param name="origin">The facility.</param>
    /// <param name="breaks">Ascending breaks, in minutes or metres as <paramref name="metric"/> says.</param>
    /// <param name="metric">The breaks' metric.</param>
    /// <param name="reverse">True for travel towards the facility.</param>
    /// <param name="avoid">Positions travel may not pass.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One area per break.</returns>
    Task<IReadOnlyList<EngineIsochrone>?> IsochronesAsync(
        RoutePosition origin, IReadOnlyList<double> breaks, RouteMetric metric, bool reverse, IReadOnlyList<RoutePosition> avoid,
        CancellationToken cancellationToken);

    /// <summary>The cost from every source to every target, indexed [source, target].</summary>
    /// <param name="sources">Where travel starts.</param>
    /// <param name="targets">Where it ends.</param>
    /// <param name="metric">What to minimise.</param>
    /// <param name="avoid">Positions travel may not pass.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="shapes">
    /// True to ask for each path's shape too (D-512); an engine that cannot draw them leaves <see cref="EngineCost.Shape"/>
    /// null, and the caller draws those with <see cref="RouteAsync"/>.
    /// </param>
    /// <returns>The matrix.</returns>
    Task<EngineCost[,]> MatrixAsync(
        IReadOnlyList<RoutePosition> sources, IReadOnlyList<RoutePosition> targets, RouteMetric metric,
        IReadOnlyList<RoutePosition> avoid, CancellationToken cancellationToken, bool shapes = false);
}

/// <summary>The engine could not be asked or did not answer; its message never repeats the engine's body.</summary>
public sealed class RouteEngineUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RouteEngineUnavailableException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong, said for the caller.</param>
    public RouteEngineUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong, said for the caller.</param>
    /// <param name="inner">The cause.</param>
    public RouteEngineUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
