using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Parcels;

/// <summary>Where a place of the plane is on the earth.</summary>
/// <param name="Longitude">Its longitude, in degrees.</param>
/// <param name="Latitude">Its latitude, in degrees.</param>
/// <param name="Scale">How much longer a metre of the earth is in the plane there.</param>
/// <param name="Convergence">How far the plane's north lies clockwise from true north there, in degrees.</param>
public sealed record ParcelGround(double Longitude, double Latitude, double Scale, double Convergence)
{
    /// <summary>A plane that is the earth itself.</summary>
    public static ParcelGround Flat { get; } = new(0, 0, 1, 0);
}

/// <summary>What was measured.</summary>
public enum ParcelMeasurement
{
    /// <summary>A direction, as the angle from the first direction at its point.</summary>
    Direction = 1,

    /// <summary>A distance.</summary>
    Distance = 2,

    /// <summary>The latitude of a point whose accuracy is known.</summary>
    Latitude = 3,

    /// <summary>Its longitude.</summary>
    Longitude = 4,
}

/// <summary>A point of a network that is adjusted. Lengths are metres.</summary>
/// <param name="row">The point.</param>
/// <param name="x">Where it is.</param>
/// <param name="y">Where it is.</param>
/// <param name="isFixed">Whether it may not move.</param>
/// <param name="accuracy">How well its place is known, when it is.</param>
/// <param name="ground">Where that is on the earth.</param>
public sealed class ParcelStation(ParcelRow row, double x, double y, bool isFixed, double? accuracy, ParcelGround ground)
{
    /// <summary>The point.</summary>
    public ParcelRow Row => row;

    /// <summary>Where it was.</summary>
    public (double X, double Y) Was { get; } = (x, y);

    /// <summary>Where it is, and after the adjustment where it is most likely to be.</summary>
    public (double X, double Y) Now { get; internal set; } = (x, y);

    /// <summary>Whether it may not move.</summary>
    public bool IsFixed => isFixed;

    /// <summary>How well its place is known, when it is.</summary>
    public double? Accuracy => accuracy;

    /// <summary>Where that is on the earth.</summary>
    public ParcelGround Ground => ground;

    /// <summary>The standard deviation of its place to the east.</summary>
    public double East { get; internal set; }

    /// <summary>The standard deviation of its place to the north.</summary>
    public double North { get; internal set; }

    /// <summary>Half the long axis of the ellipse it is in, in 95 cases of 100.</summary>
    public double Major { get; internal set; }

    /// <summary>Half the short axis.</summary>
    public double Minor { get; internal set; }

    /// <summary>The bearing of the long axis.</summary>
    public double Bearing { get; internal set; }

    /// <summary>The radius of the circle it is in, in 95 cases of 100.</summary>
    public double Uncertainty { get; internal set; }
}

/// <summary>One measurement and what the adjustment made of it. Distances are metres on the ground, angles degrees and their deviations seconds.</summary>
/// <param name="Kind">What was measured.</param>
/// <param name="Line">The line; null for a coordinate.</param>
/// <param name="From">The point it was measured from.</param>
/// <param name="To">The point it was measured to.</param>
/// <param name="Measured">What was measured.</param>
/// <param name="Deviation">Its standard deviation.</param>
public sealed record ParcelObservation(ParcelMeasurement Kind, ParcelRow? Line, int From, int To, double Measured, double Deviation)
{
    /// <summary>For a direction, the point the first direction goes to; the first itself has none.</summary>
    public int? Back { get; init; }

    /// <summary>What was adjusted.</summary>
    public double? Adjusted { get; internal set; }

    /// <summary>What was added.</summary>
    public double? Correction { get; internal set; }

    /// <summary>The standard deviation of what was adjusted.</summary>
    public double? AdjustedDeviation { get; internal set; }

    /// <summary>The standard deviation of the correction.</summary>
    public double? CorrectionDeviation { get; internal set; }

    /// <summary>The correction in its own deviations.</summary>
    public double? Normal { get; internal set; }

    /// <summary>The same, scaled by how well the whole network fits.</summary>
    public double? Student { get; internal set; }

    /// <summary>How little others control it: 1 is well controlled, and large is hardly at all.</summary>
    public double? Reliability { get; internal set; }

    /// <summary>Whether it does not belong: fewer than 5 in 100 corrections are this large by chance.</summary>
    public bool IsOutlier => Normal is { } n && Math.Abs(n) > 1.96;
}

/// <summary>A line of a network: the two points and what was measured between them.</summary>
/// <param name="Line">The line.</param>
/// <param name="From">The index of its first point.</param>
/// <param name="To">The index of its last.</param>
/// <param name="Bearing">Its bearing in degrees, when it was measured.</param>
/// <param name="Distance">Its length on the ground in metres, when it was measured.</param>
/// <param name="BearingDeviation">The standard deviation of the bearing, in seconds.</param>
/// <param name="DistanceDeviation">The standard deviation of the length, in metres.</param>
/// <param name="Height">How high above the ellipsoid it was measured, in metres.</param>
public sealed record ParcelCourse(
    ParcelRow Line, int From, int To, double? Bearing, double? Distance, double BearingDeviation, double DistanceDeviation, double Height = 0);

/// <summary>
/// The most likely places of points between which more was measured than was needed — ADR-371 §5.4. The method is the textbook's:
/// Gauss's least squares with weights, repeated from the places found until they stay.
/// </summary>
/// <remarks>
/// The bearings of a survey are right among themselves and not against north, so at each point and for each record they count as the
/// angles between them, each judged as the angle from the one before it. A point nobody placed is held where it is by a deviation of ten metres, which settles a network that has no
/// control and does not bend one that has.
/// </remarks>
public sealed class ParcelNetwork
{
    /// <summary>The deviation of a point that may move, in metres.</summary>
    public const double Loose = 10;

    /// <summary>The deviation of a point that may not, in metres.</summary>
    public const double Held = 0.005;

    /// <summary>The most times the adjustment is repeated.</summary>
    public const int MostRounds = 15;

    private const double EarthRadius = 6_371_000, Seconds = 180 / Math.PI * 3600, Circle95 = 2.447746830680816, Most = 250_000_000;

    private readonly ParcelStation[] _stations;
    private readonly List<(int From, int To, double Length, double Deviation, double Scale, ParcelObservation Of)> _distances = [];
    private readonly List<(int From, (int To, double Bearing, double Deviation, ParcelObservation Of)[] Rays)> _sets = [];
    private readonly List<ParcelObservation> _observations = [];
    private readonly bool _free;

    /// <summary>A network.</summary>
    /// <param name="stations">Its points.</param>
    /// <param name="courses">What was measured between them.</param>
    /// <param name="free">Whether no point counts as known, to test the measurements against each other alone.</param>
    public ParcelNetwork(IReadOnlyList<ParcelStation> stations, IReadOnlyList<ParcelCourse> courses, bool free)
    {
        ArgumentNullException.ThrowIfNull(courses);
        _stations = [.. stations];
        _free = free;
        Dictionary<(int At, Guid Record), List<(int To, double Bearing, double Deviation, ParcelRow Line)>> rays = [];

        foreach (ParcelCourse course in courses.Where(c => c.From != c.To))
        {
            if (course.Distance is { } distance)
            {
                ParcelObservation one = new(ParcelMeasurement.Distance, course.Line, course.From, course.To, distance, course.DistanceDeviation);
                double scale = (_stations[course.From].Ground.Scale + _stations[course.To].Ground.Scale) / 2 * EarthRadius / (EarthRadius + course.Height);
                _distances.Add((course.From, course.To, distance, course.DistanceDeviation, scale, one));
                _observations.Add(one);
            }

            if (course.Bearing is { } bearing)
            {
                Guid record = course.Line.IdIn(ParcelField.CreatedByRecord) ?? Guid.Empty;
                Put(course.From, record, (course.To, ParcelMeasures.Turned(bearing), course.BearingDeviation, course.Line));
                Put(course.To, record, (course.From, ParcelMeasures.Turned(bearing + 180), course.BearingDeviation, course.Line));
            }
        }

        void Put(int at, Guid record, (int, double, double, ParcelRow) ray)
        {
            if (!rays.TryGetValue((at, record), out List<(int, double, double, ParcelRow)>? all))
            {
                rays[(at, record)] = all = [];
            }

            all.Add(ray);
        }

        // One direction alone says nothing: there is no angle to it.
        foreach (((int at, _), List<(int To, double Bearing, double Deviation, ParcelRow Line)> all) in rays.Where(r => r.Value.Count > 1))
        {
            (int To, double Bearing, double Deviation, ParcelRow Line)[] sorted = [.. all.OrderBy(r => r.Bearing)];
            (int, double, double, ParcelObservation)[] set = [.. sorted.Select((r, i) => (r.To, r.Bearing, r.Deviation, new ParcelObservation(
                ParcelMeasurement.Direction, r.Line, at, r.To, r.Bearing,
                i == 0 ? r.Deviation : Math.Sqrt((r.Deviation * r.Deviation) + (sorted[i - 1].Deviation * sorted[i - 1].Deviation))) { Back = i == 0 ? null : sorted[0].To }))];
            _sets.Add((at, set));
            _observations.AddRange(set.Select(s => s.Item4));
        }

        Measurements = _distances.Count + _sets.Sum(s => s.Rays.Length - 1);

        if (!free)
        {
            for (int i = 0; i < _stations.Length; i++)
            {
                if (_stations[i] is { IsFixed: false, Accuracy: { } accuracy } station)
                {
                    double degree = Math.PI / 180 * EarthRadius;
                    _observations.Add(new ParcelObservation(ParcelMeasurement.Latitude, null, i, i, station.Ground.Latitude, accuracy / degree * 3600));
                    _observations.Add(new ParcelObservation(
                        ParcelMeasurement.Longitude, null, i, i, station.Ground.Longitude, accuracy / degree * 3600 / Math.Cos(station.Ground.Latitude * Math.PI / 180)));
                    Measurements += 2;
                }
            }
        }

        Unknowns = 2 * _stations.Count(s => free || !s.IsFixed);
    }

    /// <summary>The points.</summary>
    public IReadOnlyList<ParcelStation> Stations => _stations;

    /// <summary>The measurements.</summary>
    public IReadOnlyList<ParcelObservation> Observations => _observations;

    /// <summary>How many measurements there are.</summary>
    public int Measurements { get; }

    /// <summary>How many numbers were looked for.</summary>
    public int Unknowns { get; }

    /// <summary>How many measurements there are more than numbers to find.</summary>
    public int Freedom => Measurements - Unknowns;

    /// <summary>How well the measurements fit for how good they are said to be: about 1 when that was said well.</summary>
    public double? Sigma { get; private set; }

    /// <summary>How many times it was repeated.</summary>
    public int Rounds { get; private set; }

    /// <summary>The largest correction of the last round, in metres.</summary>
    public double Last { get; private set; }

    /// <summary>Adjusts the network.</summary>
    /// <param name="tolerance">How small the corrections of a round must be for the adjustment to be done, in metres.</param>
    /// <exception cref="ParcelException">It does not settle, or is too large.</exception>
    public void Adjust(double tolerance)
    {
        HashSet<int>[] joined = [.. _stations.Select(_ => new HashSet<int>())];

        void Join(IReadOnlyList<int> all)
        {
            foreach (int a in all)
            {
                joined[a].UnionWith(all.Where(b => b != a));
            }
        }

        foreach ((int from, int to, _, _, _, _) in _distances)
        {
            Join([from, to]);
        }

        foreach ((int from, (int To, double, double, ParcelObservation)[] rays) in _sets)
        {
            Join([from, .. rays.Select(r => r.To).Distinct()]);
        }

        int[] place = ParcelSkyline.Order(joined);
        int[] first = new int[_stations.Length * 2];

        for (int i = 0; i < _stations.Length; i++)
        {
            int least = joined[i].Select(j => place[j]).Append(place[i]).Min() * 2;
            first[place[i] * 2] = first[(place[i] * 2) + 1] = least;
        }

        if (ParcelSkyline.Size(first) > Most)
        {
            throw new ParcelException($"A network of {_stations.Length:N0} points is too large to adjust at once. Adjust it record by record.");
        }

        ParcelSkyline normal;

        for (Rounds = 1; ; Rounds++)
        {
            (normal, double[] right) = Normal(first, place);

            if (!normal.Factor())
            {
                throw new ParcelException("The measurements do not settle where the points are.");
            }

            normal.Solve(right);
            Last = right.Max(Math.Abs);

            for (int i = 0; i < _stations.Length; i++)
            {
                (double x, double y) = _stations[i].Now;
                _stations[i].Now = (x + right[place[i] * 2], y + right[(place[i] * 2) + 1]);
            }

            if (Last < tolerance)
            {
                break;
            }

            if (Rounds == MostRounds || double.IsNaN(Last) || Last > 1e7)
            {
                throw new ParcelException(
                    $"The adjustment does not settle: after {Rounds} rounds points still move by {Last:0.###} m. Look for a wrong direction or distance, or leave lines out.");
            }
        }

        Judge(normal.Inverse(), place);
    }

    private (double X, double Y) Prior(ParcelStation station)
    {
        double deviation = !_free && station.IsFixed ? Held : Loose;
        double known = !_free && !station.IsFixed && station.Accuracy is { } a ? 1 / (a * a) : 0;
        return (1 / (deviation * deviation), known);
    }

    private (ParcelSkyline Normal, double[] Right) Normal(int[] first, int[] place)
    {
        ParcelSkyline normal = new(first);
        double[] right = new double[_stations.Length * 2];

        for (int i = 0; i < _stations.Length; i++)
        {
            ParcelStation s = _stations[i];
            (double hold, double known) = Prior(s);
            int at = place[i] * 2;
            normal.Add(at, at, hold + known);
            normal.Add(at + 1, at + 1, hold + known);

            // What is loose is held where the last round left it; what is known, where it is known to be.
            double pull = known + (!_free && s.IsFixed ? hold : 0);
            right[at] += pull * (s.Was.X - s.Now.X);
            right[at + 1] += pull * (s.Was.Y - s.Now.Y);
        }

        foreach ((int from, int to, double length, double deviation, double scale, _) in _distances)
        {
            (double ex, double ey, double now) = Toward(from, to);
            Gather(normal, right, place, [from, to], [-ex / scale, -ey / scale, ex / scale, ey / scale], 1 / (deviation * deviation), length - (now / scale));
        }

        foreach ((int from, (int To, double Bearing, double Deviation, ParcelObservation Of)[] rays) in _sets)
        {
            int[] all = [from, .. rays.Select(r => r.To).Distinct()];
            double[] sum = new double[all.Length * 2];
            double weights = 0, off = 0;
            double[] misses = Misses(from, rays);

            for (int i = 0; i < rays.Length; i++)
            {
                double[] ray = Ray(from, rays[i].To, all);
                double weight = Math.Pow(Seconds / rays[i].Deviation, 2);
                Gather(normal, right, place, all, ray, weight, misses[i]);
                weights += weight;
                off += weight * misses[i];

                for (int k = 0; k < sum.Length; k++)
                {
                    sum[k] += weight * ray[k];
                }
            }

            // The direction the instrument began at is an unknown of the set's own, taken out here so that it takes no room there.
            Gather(normal, right, place, all, sum, -1 / weights, off);
        }

        return (normal, right);
    }

    private static void Gather(ParcelSkyline normal, double[] right, int[] place, int[] stations, double[] row, double weight, double miss)
    {
        for (int a = 0; a < row.Length; a++)
        {
            int i = (place[stations[a >> 1]] * 2) + (a & 1);
            right[i] += weight * row[a] * miss;

            for (int b = 0; b < row.Length; b++)
            {
                normal.Add(i, (place[stations[b >> 1]] * 2) + (b & 1), weight * row[a] * row[b]);
            }
        }
    }

    private (double East, double North, double Length) Toward(int from, int to)
    {
        ((double ax, double ay), (double bx, double by)) = (_stations[from].Now, _stations[to].Now);
        double length = Math.Max(Math.Sqrt(Math.Pow(bx - ax, 2) + Math.Pow(by - ay, 2)), 1e-6);
        return ((bx - ax) / length, (by - ay) / length, length);
    }

    private double[] Ray(int from, int to, int[] all)
    {
        (double ex, double ey, double length) = Toward(from, to);
        double[] row = new double[all.Length * 2];
        int at = Array.IndexOf(all, to) * 2;
        (row[at], row[at + 1]) = (ey / length, -ex / length);
        (row[0], row[1]) = (row[0] - (ey / length), row[1] + (ex / length));
        return row;
    }

    /// <summary>How far each bearing of a set is from where its point is, in radians, less what the first is.</summary>
    private double[] Misses(int from, (int To, double Bearing, double Deviation, ParcelObservation Of)[] rays)
    {
        double[] all = [.. rays.Select(r =>
        {
            (double ex, double ey, _) = Toward(from, r.To);
            return (r.Bearing * Math.PI / 180) - Math.Atan2(ex, ey);
        })];
        return [.. all.Select(a => Math.IEEERemainder(a - all[0], 2 * Math.PI))];
    }

    private void Judge(ParcelSkyline inverse, int[] place)
    {
        double Spread(int[] stations, double[] row)
        {
            double sum = 0;

            for (int a = 0; a < row.Length; a++)
            {
                for (int b = 0; b < row.Length; b++)
                {
                    sum += row[a] * row[b] * inverse[(place[stations[a >> 1]] * 2) + (a & 1), (place[stations[b >> 1]] * 2) + (b & 1)];
                }
            }

            return sum;
        }

        double squares = 0;

        void Say(ParcelObservation one, double correction, double spread, double adjusted)
        {
            double left = Math.Max((one.Deviation * one.Deviation) - spread, 0), deviation = Math.Sqrt(left);
            (one.Correction, one.Adjusted, one.AdjustedDeviation, one.CorrectionDeviation) = (correction, adjusted, Math.Sqrt(Math.Max(spread, 0)), deviation);
            bool controlled = deviation > one.Deviation * 1e-4;
            double own = one.Kind == ParcelMeasurement.Distance ? correction : correction * 3600;
            one.Normal = controlled ? own / deviation : 0;
            one.Reliability = controlled ? one.Deviation / deviation : null;
        }

        foreach ((int from, int to, double length, double deviation, double scale, ParcelObservation of) in _distances)
        {
            (double ex, double ey, double now) = Toward(from, to);
            double correction = (now / scale) - length;
            squares += Math.Pow(correction / deviation, 2);
            Say(of, correction, Spread([from, to], [-ex / scale, -ey / scale, ex / scale, ey / scale]), now / scale);
        }

        foreach ((int from, (int To, double Bearing, double Deviation, ParcelObservation Of)[] rays) in _sets)
        {
            int[] all = [from, .. rays.Select(r => r.To).Distinct()];
            double[] misses = Misses(from, rays), last = Ray(from, rays[0].To, all);

            for (int i = 1; i < rays.Length; i++)
            {
                double[] next = Ray(from, rays[i].To, all), turn = new double[next.Length];

                for (int k = 0; k < next.Length; k++)
                {
                    turn[k] = (next[k] - last[k]) * Seconds;
                }

                last = next;
                double correction = (misses[i - 1] - misses[i]) * 180 / Math.PI;
                Say(rays[i].Of, correction, Spread(all, turn), ParcelMeasures.Turned(rays[i].Bearing + correction));

                // The angles of a set are not independent, and ArcGIS counts them as if they were. So does this, for its number to be the same.
                squares += Math.Pow(correction * 3600 / rays[i].Of.Deviation, 2);
            }
        }

        foreach (ParcelObservation one in _observations.Where(o => o.Kind >= ParcelMeasurement.Latitude))
        {
            ParcelStation s = _stations[one.From];
            (double sin, double cos) = Math.SinCos(-s.Ground.Convergence * Math.PI / 180);
            double dx = s.Now.X - s.Was.X, dy = s.Now.Y - s.Was.Y;

            // The way true north goes, and true east, in the plane.
            (double ux, double uy) = one.Kind == ParcelMeasurement.Latitude ? (sin, cos) : (cos, -sin);
            double seconds = one.Deviation / s.Accuracy!.Value, moved = ((dx * ux) + (dy * uy)) / s.Ground.Scale;
            squares += Math.Pow(moved / s.Accuracy.Value, 2);
            Say(one, moved * seconds / 3600, Spread([one.From], [ux * seconds, uy * seconds]), one.Measured + (moved * seconds / 3600));
        }

        Sigma = Freedom > 0 ? Math.Sqrt(squares / Freedom) : null;

        foreach (ParcelObservation one in _observations)
        {
            one.Student = Sigma is > 1e-9 and { } sigma ? one.Normal / sigma : one.Normal is null ? null : 0;
        }

        for (int i = 0; i < _stations.Length; i++)
        {
            int at = place[i] * 2;

            // The deviations are to true east and north, which the plane's are turned from.
            (double sin, double cos) = Math.SinCos(-_stations[i].Ground.Convergence * Math.PI / 180);
            (double gx, double gy, double gxy) = (inverse[at, at], inverse[at + 1, at + 1], inverse[at + 1, at]);
            double xx = (cos * cos * gx) - (2 * sin * cos * gxy) + (sin * sin * gy), yy = (sin * sin * gx) + (2 * sin * cos * gxy) + (cos * cos * gy);
            double xy = (sin * cos * (gx - gy)) + (((cos * cos) - (sin * sin)) * gxy);
            double middle = (xx + yy) / 2, half = Math.Sqrt(Math.Pow((xx - yy) / 2, 2) + (xy * xy));
            double major = Math.Sqrt(middle + half), minor = Math.Sqrt(Math.Max(middle - half, 0)), flat = major > 0 ? minor / major : 0;
            ParcelStation s = _stations[i];
            (s.East, s.North) = (Math.Sqrt(xx), Math.Sqrt(yy));
            (s.Major, s.Minor) = (major * Circle95, minor * Circle95);
            s.Bearing = ((Math.Atan2(2 * xy, yy - xx) * 90 / Math.PI) + 180) % 180;

            // The radius of the circle that holds as much as the ellipse, by the usual polynomial.
            s.Uncertainty = major * (1.96079 + (0.004071 * flat) + (0.114276 * flat * flat) + (0.371625 * flat * flat * flat));
        }
    }
}
