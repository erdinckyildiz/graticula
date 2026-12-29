using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>What becomes of the calibration points of a line that is drawn better.</summary>
public enum CartoPoints
{
    /// <summary>They go to the same part of the new line.</summary>
    ProportionalSnap,

    /// <summary>Those that are not on the new line go.</summary>
    Delete,

    /// <summary>They stay where they are.</summary>
    Ignore,
}

public sealed partial class LrsEditor
{
    /// <summary>Whether events leave the changes of single calibration points alone.</summary>
    public bool CalibratesSilently { get; set; }

    /// <summary>Draws centerlines better: the road did not move, the line of it did.</summary>
    /// <param name="lines">The lines and their new shapes.</param>
    /// <param name="points">What becomes of the calibration points on them.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many route records changed.</returns>
    public async Task<int> RedrawAsync(IReadOnlyList<(SheetRow Line, Geometry Shape)> lines, CartoPoints points, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(lines);
        (RouteLine Old, RouteLine New, string Id)[] drawn = [.. lines.Select(l => (RouteLine.Of(l.Line.Shape), RouteLine.Of(l.Shape), l.Line.Text(LrsField.CenterlineId) ?? string.Empty))];

        if (drawn.Any(d => d.New.IsEmpty))
        {
            throw new LrsException("A centerline needs a line for its shape. To take one away from a route, retire or realign the route.");
        }

        IReadOnlyList<SheetRow> uses = await sheet.UsesAsync([.. drawn.Select(d => d.Id).Where(i => i.Length > 0)], cancellation).ConfigureAwait(false);
        List<(LrsNetwork Network, string Id, SheetRow Row, RouteLine Before)> records = [];

        foreach (IGrouping<(int Network, string Route), SheetRow> use in uses.Where(u => u.Text(LrsField.RouteId) is not null)
                     .GroupBy(u => ((int)(u.Number(LrsField.NetworkId) ?? -1), u.Text(LrsField.RouteId)!.ToUpperInvariant())))
        {
            if (Definition.Network(use.Key.Network) is not { DerivedFrom: null } network)
            {
                continue;
            }

            string id = use.First().Text(LrsField.RouteId)!;
            records.AddRange((await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false))
                .Where(r => use.Any(u => LrsSheet.Overlaps(r, LrsSheet.From(u), LrsSheet.To(u)))).Select(r => (network, id, r, RouteLine.Of(r.Shape))));

            // A line that changed under a route changes what lies beyond it too, where the network counts so.
            foreach (SheetRow point in await sheet.CalibrationsAsync(network, [id], cancellation).ConfigureAwait(false))
            {
                if (point.Shape is not Point { IsEmpty: false } at)
                {
                    continue;
                }

                if (network.RemeasuresOnCartoRealign && point.Number(LrsField.Measure) is { } measure)
                {
                    double moved = 0;

                    foreach ((RouteLine old, RouteLine now, _) in drawn.Where(d => use.Any(u => Same(u.Text(LrsField.CenterlineId), d.Id))))
                    {
                        RouteLine route = records.Where(r => r.Id == id && r.Network == network && LrsSheet.Overlaps(r.Row, LrsSheet.From(point), LrsSheet.To(point)))
                            .Select(r => r.Before).FirstOrDefault() ?? RouteLine.Empty;

                        foreach (Stretch on in route.Locate(old, Tolerance).Where(s => s.Length > 0 && measure > s.From + 1e-9))
                        {
                            moved += Math.Min(1, (measure - on.From) / on.Length) * (now.Length - old.Length) * Definition.Scale(network);
                        }
                    }

                    if (Math.Abs(moved) > 1e-9)
                    {
                        point[LrsField.Measure] = measure + moved;
                    }
                }

                if (points == CartoPoints.Ignore || drawn.Where(d => use.Any(u => Same(u.Text(LrsField.CenterlineId), d.Id)))
                        .Select(d => (d.New, d.Old, Place: d.Old.Nearest(at.X, at.Y, Tolerance))).FirstOrDefault(d => d.Place is not null) is not { Place: { } place } line)
                {
                    continue;
                }

                if (points == CartoPoints.Delete)
                {
                    if (line.New.Nearest(at.X, at.Y, Tolerance) is null)
                    {
                        LrsSheet.Remove(point);
                    }

                    continue;
                }

                double along = line.Old.Length > 0 ? place.Along / line.Old.Length * line.New.Length : 0;
                RouteVertex there = along <= 0 ? line.New.Start : along >= line.New.Length ? line.New.End : line.New.Along(0, along).End;
                point.Shape = Point.Create(there.X, there.Y, at.Z is null ? null : there.Z, null);
            }
        }

        for (int i = 0; i < lines.Count; i++)
        {
            lines[i].Line.Shape = lines[i].Shape;
        }

        int changed = 0;

        foreach ((LrsNetwork network, string id, SheetRow row, RouteLine before) in records)
        {
            (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(row), LrsSheet.To(row));
            (RouteLine after, _, _) = await BuildAsync(network, id, from ?? to?.AddTicks(-1), cancellation).ConfigureAwait(false);

            if (!after.IsEmpty && Differs(before, after))
            {
                row.Shape = after.ToShape();
                Log(network, RouteActivity.CartoRealign, id, id, from, to, before, after, row);
                changed++;
            }
        }

        return changed;
    }
}
