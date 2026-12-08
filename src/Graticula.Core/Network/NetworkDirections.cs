using System;
using System.Collections.Generic;

namespace Graticula.Network;

/// <summary>One manoeuvre of turn-by-turn directions — ADR-322 §5.7.</summary>
/// <param name="Text">What to do, in the language asked for.</param>
/// <param name="Type">ArcGIS's manoeuvre type, <c>esriDMT…</c>.</param>
/// <param name="LengthMeters">How far it goes.</param>
/// <param name="Minutes">How long it takes; 0 on a network without time.</param>
/// <param name="Shape">Its line, longitude then latitude.</param>
public sealed record NetworkManeuver(string Text, string Type, double LengthMeters, double Minutes, IReadOnlyList<(double Lon, double Lat)> Shape);

/// <summary>
/// Turn-by-turn directions from a path — ADR-322 §5.7: consecutive edges with the same street name are one manoeuvre,
/// and the turn between two is named from the change of bearing.
/// </summary>
/// <remarks>
/// <b>Our own wording, in English and Turkish</b> (INFERRED j). Thresholds on the change of bearing: under 20° straight,
/// to 45° bear, to 135° turn, past it sharp, from 175° a U-turn.
/// </remarks>
public static class NetworkDirections
{
    /// <summary>A piece shorter than this, in metres, is not announced.</summary>
    public const double NegligibleMeters = 0.01;

    /// <summary>Builds directions for a path.</summary>
    /// <param name="network">The network.</param>
    /// <param name="path">The path.</param>
    /// <param name="start">The first location's name.</param>
    /// <param name="finish">The last location's name.</param>
    /// <param name="language"><c>tr</c> for Turkish; anything else English.</param>
    /// <returns>The manoeuvres: a departure, one per street, an arrival.</returns>
    public static IReadOnlyList<NetworkManeuver> Build(RoadNetwork network, NetworkPath path, string start, string finish, string? language)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(path);
        bool tr = language is not null && language.StartsWith("tr", StringComparison.OrdinalIgnoreCase);
        List<NetworkManeuver> steps = [];

        // Runs of pieces on one street name.
        List<(string? Name, List<(double Lon, double Lat)> Shape, double Length, double Minutes)> runs = [];

        foreach (PathPiece piece in path.Pieces)
        {
            string? name = network.Name(piece.Edge);
            double share = Math.Abs(piece.ToFraction - piece.FromFraction);
            double length = share * network.Length(piece.Edge);
            double minutes = double.IsNaN(network.Minutes(piece.Edge)) ? 0 : share * network.Minutes(piece.Edge);
            // A stop on a junction snaps to one of its edges at an end, which leaves a piece of no length on a street the
            // route never drives; announcing it would tell the driver to turn onto it. Found on the fixture, 2026-12-08.
            if (length < NegligibleMeters && path.Pieces.Count > 1)
            {
                continue;
            }

            List<(double Lon, double Lat)> shape = network.Shape(piece.Edge, piece.FromFraction, piece.ToFraction);

            if (runs.Count > 0 && string.Equals(runs[^1].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                (string? n, List<(double, double)> s, double l, double m) = runs[^1];
                s.AddRange(shape.GetRange(1, shape.Count - 1));
                runs[^1] = (n, s, l + length, m + minutes);
            }
            else
            {
                runs.Add((name, shape, length, minutes));
            }
        }

        (double Lon, double Lat) first = runs.Count > 0 ? runs[0].Shape[0] : (0, 0);
        steps.Add(new NetworkManeuver(tr ? $"Başlangıç: {start}" : $"Start at {start}", "esriDMTDepart", 0, 0, [first, first]));

        for (int i = 0; i < runs.Count; i++)
        {
            (string? name, List<(double Lon, double Lat)> shape, double length, double minutes) = runs[i];
            string street = name ?? (tr ? "yol" : "the road");
            string text, type;

            if (i == 0)
            {
                string toward = Compass(Bearing(network, shape, atStart: true), tr);
                text = tr ? $"{street} üzerinde {toward} yönünde ilerleyin" : $"Go {toward} on {street}";
                type = "esriDMTStraight";
            }
            else
            {
                double change = Normalize(Bearing(network, shape, atStart: true) - Bearing(network, runs[i - 1].Shape, atStart: false));
                (type, text) = Turn(change, street, tr);
            }

            steps.Add(new NetworkManeuver(text, type, length, minutes, shape));
        }

        (double Lon, double Lat) last = runs.Count > 0 ? runs[^1].Shape[^1] : first;
        steps.Add(new NetworkManeuver(tr ? $"Varış: {finish}" : $"Finish at {finish}", "esriDMTStop", 0, 0, [last, last]));
        return steps;
    }

    /// <summary>The manoeuvre for a change of bearing, positive to the right.</summary>
    /// <param name="change">Degrees, positive to the right.</param>
    /// <param name="street">The street turned onto.</param>
    /// <param name="tr">Whether in Turkish.</param>
    /// <returns>Its type and its sentence.</returns>
    public static (string Type, string Text) Turn(double change, string street, bool tr)
    {
        double a = Math.Abs(change);
        bool right = change > 0;

        if (a >= 175)
        {
            return ("esriDMTUTurn", tr ? $"U dönüşü yapın: {street}" : $"Make a U-turn on {street}");
        }

        if (a < 20)
        {
            return ("esriDMTStraight", tr ? $"{street} üzerinde devam edin" : $"Continue on {street}");
        }

        if (a < 45)
        {
            return right
                ? ("esriDMTBearRight", tr ? $"Hafif sağa: {street}" : $"Bear right on {street}")
                : ("esriDMTBearLeft", tr ? $"Hafif sola: {street}" : $"Bear left on {street}");
        }

        if (a <= 135)
        {
            return right
                ? ("esriDMTTurnRight", tr ? $"Sağa dönün: {street}" : $"Turn right on {street}")
                : ("esriDMTTurnLeft", tr ? $"Sola dönün: {street}" : $"Turn left on {street}");
        }

        return right
            ? ("esriDMTSharpRight", tr ? $"Keskin sağa dönün: {street}" : $"Make a sharp right on {street}")
            : ("esriDMTSharpLeft", tr ? $"Keskin sola dönün: {street}" : $"Make a sharp left on {street}");
    }

    /// <summary>The bearing, degrees clockwise from north, of a line's first or last non-zero segment.</summary>
    private static double Bearing(RoadNetwork network, List<(double Lon, double Lat)> shape, bool atStart)
    {
        int n = shape.Count;

        for (int k = 0; k + 1 < n; k++)
        {
            (double Lon, double Lat) p = atStart ? shape[k] : shape[n - 2 - k];
            (double Lon, double Lat) q = atStart ? shape[k + 1] : shape[n - 1 - k];
            (double px, double py) = network.ToLocal(p.Lon, p.Lat);
            (double qx, double qy) = network.ToLocal(q.Lon, q.Lat);

            if (Math.Abs(qx - px) + Math.Abs(qy - py) > 1e-6)
            {
                return Math.Atan2(qx - px, qy - py) * 180 / Math.PI;
            }
        }

        return 0;
    }

    private static double Normalize(double degrees)
    {
        double d = degrees % 360;

        if (d > 180)
        {
            d -= 360;
        }
        else if (d <= -180)
        {
            d += 360;
        }

        return d;
    }

    private static string Compass(double bearing, bool tr)
    {
        string[] en = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];
        string[] turkish = ["kuzey", "kuzeydoğu", "doğu", "güneydoğu", "güney", "güneybatı", "batı", "kuzeybatı"];
        int index = (int)Math.Round(((bearing % 360) + 360) % 360 / 45, MidpointRounding.AwayFromZero) % 8;
        return (tr ? turkish : en)[index];
    }

    /// <summary>A length in ArcGIS's units, <c>esriNAU…</c>.</summary>
    /// <param name="meters">The length.</param>
    /// <param name="units">The unit's name.</param>
    /// <returns>The length in it; null for a unit not known.</returns>
    public static double? Convert(double meters, string units) => units switch
    {
        "esriNAUMeters" => meters,
        "esriNAUKilometers" => meters / 1000,
        "esriNAUMiles" => meters / 1609.344,
        "esriNAUFeet" => meters / 0.3048,
        "esriNAUYards" => meters / 0.9144,
        "esriNAUNauticalMiles" => meters / 1852,
        _ => null,
    };
}
