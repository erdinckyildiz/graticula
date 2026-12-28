using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Graticula.Network.Utility;

/// <summary>What the network keeps of one feature: enough to connect it, to weigh it and to see that it changed — ADR-370 §5.3.</summary>
public sealed class UtilityElement
{
    /// <summary>The class.</summary>
    public required int SourceId { get; init; }

    /// <summary>The feature's global id.</summary>
    public required Guid GlobalId { get; init; }

    /// <summary>The feature's object id.</summary>
    public required long ObjectId { get; init; }

    /// <summary>Its asset group.</summary>
    public int Group { get; init; }

    /// <summary>Its asset type.</summary>
    public int Type { get; init; }

    /// <summary>x, y and z of its point or of each vertex; for an area, its box's corners. Empty without a shape.</summary>
    public double[] Coordinates { get; init; } = [];

    /// <summary>The measured length of a line.</summary>
    public double Length { get; init; }

    /// <summary>The terminal path it names, or null.</summary>
    public string? Path { get; init; }

    /// <summary>The terminal it starts at, or 0.</summary>
    public int FromTerminal { get; init; }

    /// <summary>The terminal it ends at, or 0.</summary>
    public int ToTerminal { get; init; }

    /// <summary>1 with its drawing, 2 against, else unknown.</summary>
    public int Flow { get; init; }

    /// <summary>The attributes' values, in the definition's order; NaN where there is none.</summary>
    public double[] Values { get; init; } = [];

    /// <summary>
    /// The subnetwork the feature's own field names, or null. <b>Not kept in the topology and not compared</b>: the server
    /// writes it when it updates a subnetwork, which changes nothing about how the feature is connected.
    /// </summary>
    public string? Subnetwork { get; init; }

    /// <summary>How many vertices it has.</summary>
    public int Count => Coordinates.Length / 3;

    /// <summary>Whether two records say the same, so that nothing the network holds has changed.</summary>
    /// <param name="other">The other.</param>
    /// <returns>True when they do.</returns>
    public bool SameAs(UtilityElement other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (SourceId != other.SourceId || GlobalId != other.GlobalId || Group != other.Group || Type != other.Type
            || FromTerminal != other.FromTerminal || ToTerminal != other.ToTerminal || Flow != other.Flow
            || (Path ?? string.Empty) != (other.Path ?? string.Empty)
            || Coordinates.Length != other.Coordinates.Length || Values.Length != other.Values.Length)
        {
            return false;
        }

        for (int i = 0; i < Coordinates.Length; i++)
        {
            if (Math.Abs(Coordinates[i] - other.Coordinates[i]) > 1e-9 * Math.Max(1, Math.Abs(Coordinates[i])))
            {
                return false;
            }
        }

        for (int i = 0; i < Values.Length; i++)
        {
            if (!Values[i].Equals(other.Values[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Its box, or null without a shape.</summary>
    /// <returns>Least x, least y, most x, most y.</returns>
    public (double XMin, double YMin, double XMax, double YMax)? Box()
    {
        if (Coordinates.Length == 0)
        {
            return null;
        }

        double a = double.PositiveInfinity, b = a, c = double.NegativeInfinity, d = c;

        for (int i = 0; i < Coordinates.Length; i += 3)
        {
            a = Math.Min(a, Coordinates[i]);
            c = Math.Max(c, Coordinates[i]);
            b = Math.Min(b, Coordinates[i + 1]);
            d = Math.Max(d, Coordinates[i + 1]);
        }

        return (a, b, c, d);
    }
}

/// <summary>What two features have to do with each other without touching.</summary>
public enum AssociationKind
{
    /// <summary>Two junctions connect.</summary>
    JunctionJunctionConnectivity = 1,

    /// <summary>One contains the other.</summary>
    Containment = 2,

    /// <summary>One carries the other.</summary>
    Attachment = 3,

    /// <summary>A junction is where an edge without a shape begins.</summary>
    JunctionEdgeFromConnectivity = 4,

    /// <summary>A junction is somewhere on an edge without a shape.</summary>
    JunctionMidspanConnectivity = 5,

    /// <summary>A junction is where an edge without a shape ends.</summary>
    JunctionEdgeToConnectivity = 6,
}

/// <summary>An association.</summary>
/// <param name="GlobalId">Its own id.</param>
/// <param name="Kind">What it says.</param>
/// <param name="FromSource">The class of the first: the container, the structure or a junction.</param>
/// <param name="FromId">The first.</param>
/// <param name="FromTerminal">Its terminal, or 0.</param>
/// <param name="ToSource">The class of the second.</param>
/// <param name="ToId">The second.</param>
/// <param name="ToTerminal">Its terminal, or 0.</param>
/// <param name="PercentAlong">Where on the edge, 0 to 1.</param>
/// <param name="ContentVisible">Whether a map shows the content.</param>
public readonly record struct UtilityAssociation(
    Guid GlobalId, AssociationKind Kind, int FromSource, Guid FromId, int FromTerminal, int ToSource, Guid ToId, int ToTerminal,
    double PercentAlong, bool ContentVisible)
{
    /// <summary>Its row in the associations table.</summary>
    public long ObjectId { get; init; }
}

/// <summary>What a network looked like when it was last validated: every feature's record and every association — ADR-370 §5.3.</summary>
public sealed class UtilitySnapshot
{
    private const int Format = 1;

    /// <summary>The features.</summary>
    public Dictionary<Guid, UtilityElement> Elements { get; init; } = [];

    /// <summary>The associations.</summary>
    public Dictionary<Guid, UtilityAssociation> Associations { get; init; } = [];

    /// <summary>It in bytes, compressed.</summary>
    /// <returns>The bytes.</returns>
    public byte[] Write()
    {
        using MemoryStream made = new();

        using (BrotliStream pressed = new(made, CompressionLevel.Fastest, leaveOpen: true))
        // Gathered first: the compressor makes a block of whatever it is handed, and a number at a time is ten times slower.
        using (BufferedStream gathered = new(pressed, 1 << 16))
        using (BinaryWriter to = new(gathered))
        {
            to.Write(Format);
            to.Write(Elements.Count);

            foreach (UtilityElement e in Elements.Values)
            {
                to.Write7BitEncodedInt(e.SourceId);
                to.Write(e.GlobalId.ToByteArray());
                to.Write(e.ObjectId);
                to.Write(e.Group);
                to.Write(e.Type);
                Write(to, e.Coordinates);
                to.Write(e.Length);
                to.Write(e.Path ?? string.Empty);
                to.Write7BitEncodedInt(e.FromTerminal);
                to.Write7BitEncodedInt(e.ToTerminal);
                to.Write7BitEncodedInt(e.Flow);
                Write(to, e.Values);
            }

            to.Write(Associations.Count);

            foreach (UtilityAssociation a in Associations.Values)
            {
                to.Write(a.GlobalId.ToByteArray());
                to.Write((byte)a.Kind);
                to.Write7BitEncodedInt(a.FromSource);
                to.Write(a.FromId.ToByteArray());
                to.Write7BitEncodedInt(a.FromTerminal);
                to.Write7BitEncodedInt(a.ToSource);
                to.Write(a.ToId.ToByteArray());
                to.Write7BitEncodedInt(a.ToTerminal);
                to.Write(a.PercentAlong);
                to.Write(a.ContentVisible);
                to.Write(a.ObjectId);
            }
        }

        return made.ToArray();
    }

    /// <summary>Reads what <see cref="Write()"/> wrote.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The snapshot.</returns>
    public static UtilitySnapshot Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using BrotliStream open = new(new MemoryStream(bytes, writable: false), CompressionMode.Decompress);
        using BinaryReader from = new(new BufferedStream(open, 1 << 16));

        if (from.ReadInt32() != Format)
        {
            throw new InvalidDataException("The network's topology was written by another version of the server. Enable it again.");
        }

        int count = from.ReadInt32();
        Dictionary<Guid, UtilityElement> elements = new(count);

        for (int i = 0; i < count; i++)
        {
            UtilityElement e = new()
            {
                SourceId = from.Read7BitEncodedInt(),
                GlobalId = new Guid(from.ReadBytes(16)),
                ObjectId = from.ReadInt64(),
                Group = from.ReadInt32(),
                Type = from.ReadInt32(),
                Coordinates = Numbers(from),
                Length = from.ReadDouble(),
                Path = from.ReadString() is { Length: > 0 } path ? path : null,
                FromTerminal = from.Read7BitEncodedInt(),
                ToTerminal = from.Read7BitEncodedInt(),
                Flow = from.Read7BitEncodedInt(),
                Values = Numbers(from),
            };
            elements[e.GlobalId] = e;
        }

        count = from.ReadInt32();
        Dictionary<Guid, UtilityAssociation> associations = new(count);

        for (int i = 0; i < count; i++)
        {
            Guid id = new(from.ReadBytes(16));
            associations[id] = new UtilityAssociation(
                id, (AssociationKind)from.ReadByte(), from.Read7BitEncodedInt(), new Guid(from.ReadBytes(16)), from.Read7BitEncodedInt(),
                from.Read7BitEncodedInt(), new Guid(from.ReadBytes(16)), from.Read7BitEncodedInt(), from.ReadDouble(), from.ReadBoolean())
            {
                ObjectId = from.ReadInt64(),
            };
        }

        return new UtilitySnapshot { Elements = elements, Associations = associations };
    }

    /// <summary>What changed between this and what the layers hold now.</summary>
    /// <param name="now">What they hold.</param>
    /// <param name="also">Another snapshot a feature may agree with instead, as after a reconcile, or null.</param>
    /// <returns>Each feature that was added, changed or removed, and each whose associations were.</returns>
    public IReadOnlyList<DirtyElement> Changed(UtilitySnapshot now, UtilitySnapshot? also = null)
    {
        ArgumentNullException.ThrowIfNull(now);
        Dictionary<Guid, DirtyElement> found = [];

        void Add(int source, Guid id, int bit, UtilityElement? before, UtilityElement? after) =>
            found[id] = found.TryGetValue(id, out DirtyElement? there)
                ? there with { Status = there.Status | bit }
                : new DirtyElement(source, id, bit, before, after);

        foreach (UtilityElement e in now.Elements.Values)
        {
            if (also is not null && also.Elements.TryGetValue(e.GlobalId, out UtilityElement? theirs) && theirs.SameAs(e))
            {
                continue;
            }

            if (!Elements.TryGetValue(e.GlobalId, out UtilityElement? before))
            {
                Add(e.SourceId, e.GlobalId, DirtyElement.Inserted, null, e);
            }
            else if (!before.SameAs(e))
            {
                Add(e.SourceId, e.GlobalId, DirtyElement.Updated, before, e);
            }
        }

        foreach (UtilityElement e in Elements.Values)
        {
            if (!now.Elements.ContainsKey(e.GlobalId) && (also is null || also.Elements.ContainsKey(e.GlobalId)))
            {
                Add(e.SourceId, e.GlobalId, DirtyElement.Deleted, e, null);
            }
        }

        void Of(in UtilityAssociation a)
        {
            foreach ((int source, Guid id) in ((int, Guid)[])[(a.FromSource, a.FromId), (a.ToSource, a.ToId)])
            {
                UtilityElement? before = Elements.GetValueOrDefault(id), after = now.Elements.GetValueOrDefault(id);

                if (before is not null || after is not null)
                {
                    Add(source, id, DirtyElement.Associated, before, after);
                }
            }
        }

        foreach (UtilityAssociation a in now.Associations.Values)
        {
            if ((!Associations.TryGetValue(a.GlobalId, out UtilityAssociation before) || before != a)
                && !(also is not null && also.Associations.TryGetValue(a.GlobalId, out UtilityAssociation theirs) && theirs == a))
            {
                Of(a);
            }
        }

        foreach (UtilityAssociation a in Associations.Values)
        {
            if (!now.Associations.ContainsKey(a.GlobalId) && (also is null || also.Associations.ContainsKey(a.GlobalId)))
            {
                Of(a);
            }
        }

        return [.. found.Values];
    }

    /// <summary>This, with what is validated taken from what the layers hold now.</summary>
    /// <param name="now">What they hold.</param>
    /// <param name="validated">The features to take, or null for all.</param>
    /// <returns>The new snapshot.</returns>
    public UtilitySnapshot With(UtilitySnapshot now, IReadOnlySet<Guid>? validated)
    {
        ArgumentNullException.ThrowIfNull(now);

        if (validated is null)
        {
            return now;
        }

        Dictionary<Guid, UtilityElement> elements = new(Elements);
        Dictionary<Guid, UtilityAssociation> associations = Associations.Where(a => !validated.Contains(a.Value.FromId) && !validated.Contains(a.Value.ToId))
            .ToDictionary(a => a.Key, a => a.Value);

        foreach (Guid id in validated)
        {
            if (now.Elements.TryGetValue(id, out UtilityElement? e))
            {
                elements[id] = e;
            }
            else
            {
                elements.Remove(id);
            }
        }

        foreach (UtilityAssociation a in now.Associations.Values)
        {
            if (validated.Contains(a.FromId) || validated.Contains(a.ToId))
            {
                associations[a.GlobalId] = a;
            }
        }

        return new UtilitySnapshot { Elements = elements, Associations = associations };
    }

    private static void Write(BinaryWriter to, double[] numbers)
    {
        to.Write7BitEncodedInt(numbers.Length);

        foreach (double number in numbers)
        {
            to.Write(number);
        }
    }

    private static double[] Numbers(BinaryReader from)
    {
        double[] numbers = new double[from.Read7BitEncodedInt()];

        for (int i = 0; i < numbers.Length; i++)
        {
            numbers[i] = from.ReadDouble();
        }

        return numbers;
    }
}

/// <summary>A feature the network has not taken in yet.</summary>
/// <param name="SourceId">Its class.</param>
/// <param name="GlobalId">It.</param>
/// <param name="Status">What was done to it: 1 added, 2 changed, 4 removed, 32 its associations.</param>
/// <param name="Before">Its record as last validated, or null.</param>
/// <param name="After">Its record now, or null.</param>
public sealed record DirtyElement(int SourceId, Guid GlobalId, int Status, UtilityElement? Before, UtilityElement? After)
{
    /// <summary>It was added.</summary>
    public const int Inserted = 1;

    /// <summary>It was changed.</summary>
    public const int Updated = 2;

    /// <summary>It was removed.</summary>
    public const int Deleted = 4;

    /// <summary>Its associations were changed.</summary>
    public const int Associated = 32;
}
