using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Catalog;

namespace Graticula.Api.ArcGis.Pbf;

/// <summary>
/// A layer's contingent values as the protobuf answer of <c>contingentValues?f=pbf</c> and
/// <c>queryContingentValues?f=pbf</c> — ADR-314 §5.2.
/// </summary>
/// <remarks>
/// <para>
/// <b>The encoding is observed, not published.</b> Esri publishes no schema for this answer; every field number below was
/// read off answers ArcGIS Online wrote for public layers and paired, value by value, with the same layers' JSON
/// (owner decision of 2026-11-23, <i>"Gözleyerek türet"</i>; <c>docs/research/contingent-values-pbf.md</c> §2–3). No file
/// Esri wrote is used here.
/// </para>
/// <code>
/// Answer      1 Layer (repeated)
/// Layer       1 layerID varint · 2 Definition
/// Definition  1 FieldGroup (repeated) · 2 string table (repeated, first-use order)
/// FieldGroup  1 name · 2 Values
/// Values      1 Value (repeated)
/// Value       1 id · 2 subtype sint32 · 3 retired · 4 Entry (repeated, one per group field)
/// Entry       none = Any · 1 Null (empty) · 2 integer range {1,2 sint} · 3 date range {1,2 double ms}
///             4 SmallInteger code sint32 · 5 Integer code sint32 · 7 Double code double (D-484, 2026-12-10)
///             8 date code double (OLE days)
///             10 text code: string-table index · 12 Double range {1,2 sint}, whole-number bounds only observed
/// </code>
/// <para>
/// <b>Proto3 rules:</b> a field at its default is not written — a layer id, subtype code or range bound of 0, retired
/// false — except an entry's member, which is a one-of member and is written even when 0, as observed.
/// </para>
/// <para>
/// <b>What was not observed is written as <c>Any</c></b> (ADR-314 §5.3, D-484): a code on a Single, BigInteger or other
/// field, a range on a Single or text-typed field, and a Double range with a fractional bound. An entry with no member
/// widens a client's list; a guessed field number could narrow it.
/// </para>
/// </remarks>
public static class ContingentValuesPbf
{
    /// <summary>The content type ArcGIS answers with.</summary>
    public const string ContentType = "application/x-protobuf";

    /// <summary>Days from the OLE Automation epoch (1899-12-30) to 1970-01-01.</summary>
    private const double OleEpochDays = 25569d;

    private const double MillisecondsPerDay = 86_400_000d;

    /// <summary>The answer for one or several layers. A layer with no group writes nothing, so its answer is empty.</summary>
    /// <param name="definitions">What each layer serves.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Write(IEnumerable<ContingentValuesDocument.ServedDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ProtoBuffer answer = new();

        foreach (ContingentValuesDocument.ServedDefinition definition in definitions)
        {
            if (definition.Groups.Count == 0)
            {
                continue;
            }

            ProtoBuffer layer = new();

            if (definition.LayerId != 0)
            {
                layer.UInt(1, (ulong)definition.LayerId);
            }

            layer.Message(2, Definition(definition, file: false));
            answer.Message(1, layer);
        }

        return answer.Span.ToArray();
    }

    /// <summary>
    /// One layer's <c>Definition</c> message alone, as a mobile geodatabase keeps it in its dataset item's
    /// <c>GDB_Items.ContingentValues</c> — D-472, research note <c>mobile-geodatabase-format.md</c> §7: the message of the
    /// protobuf answer, read off a sample file Esri publishes and files ArcGIS Pro 3.7 wrote, with the file's own ranges
    /// (<see cref="FileRange"/>) and three codes the answer was never seen with (field 6 a Single's as a float, 7 a
    /// Double's as a double, 11 a BigInteger's as a zigzag varint). Read back by <c>arcpy.da.ListContingentValues</c>.
    /// </summary>
    /// <param name="definition">What the layer serves.</param>
    /// <returns>The bytes, or null when the layer has no field group.</returns>
    public static byte[]? WriteDefinition(ContingentValuesDocument.ServedDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Groups.Count == 0 ? null : Definition(definition, file: true).Span.ToArray();
    }

    private static ProtoBuffer Definition(ContingentValuesDocument.ServedDefinition definition, bool file)
    {
        ProtoBuffer written = new();
        List<string> table = [];
        Dictionary<string, int> indexes = new(StringComparer.Ordinal);

        foreach (ContingentValuesDocument.ServedGroup group in definition.Groups)
        {
            ProtoBuffer values = new();

            foreach (ContingentValuesDocument.ServedKind kind in group.Kinds)
            {
                foreach (ContingentValuesDocument.ServedValue value in kind.Values)
                {
                    values.Message(1, Value(value, group, table, indexes, file));
                }
            }

            ProtoBuffer fieldGroup = new();
            fieldGroup.String(1, group.Name);
            fieldGroup.Message(2, values);
            written.Message(1, fieldGroup);
        }

        // INFERRED (ADR-314 §5.8 item 2): one entry per distinct text, whichever domain it came from.
        foreach (string text in table)
        {
            written.String(2, text);
        }

        return written;
    }

    private static ProtoBuffer Value(
        ContingentValuesDocument.ServedValue value,
        ContingentValuesDocument.ServedGroup group,
        List<string> table,
        Dictionary<string, int> indexes,
        bool file)
    {
        ProtoBuffer written = new();
        written.UInt(1, (ulong)value.Id);

        if (value.Subtype is { } subtype && subtype != 0)
        {
            written.SInt(2, subtype);
        }

        if (value.Retired)
        {
            written.UInt(3, 1);
        }

        for (int i = 0; i < group.Fields.Count; i++)
        {
            written.Message(4, Entry(value.Entries[i], group.Fields[i], table, indexes, file));
        }

        return written;
    }

    private static ProtoBuffer Entry(
        ContingentEntry entry, ContingentValuesDocument.ServedField field, List<string> table, Dictionary<string, int> indexes, bool file)
    {
        ProtoBuffer written = new();

        switch (entry.Kind)
        {
            case ContingentKind.Null:
                written.Message(1, new ProtoBuffer());
                break;

            case ContingentKind.CodedValue when entry.Code is { } code:
                Code(written, code, field, table, indexes, file);
                break;

            case ContingentKind.Range when entry.Min is { Number: { } min } && entry.Max is { Number: { } max }:
                if (file)
                {
                    FileRange(written, min, max, field);
                }
                else
                {
                    Range(written, min, max, field);
                }

                break;
        }

        // Any, and anything §5.3 does not know how to write, is an entry with no member.
        return written;
    }

    private static void Code(
        ProtoBuffer written, DomainValue code, ContingentValuesDocument.ServedField field, List<string> table, Dictionary<string, int> indexes,
        bool file)
    {
        if (ContingentValuesDocument.IsText(field))
        {
            string text = ContingentValuesDocument.TextOf(code);

            if (!indexes.TryGetValue(text, out int index))
            {
                index = table.Count;
                table.Add(text);
                indexes[text] = index;
            }

            written.UInt(10, (ulong)index);
            return;
        }

        if (code.Number is not { } number)
        {
            return;
        }

        switch (field.FieldType)
        {
            case "esriFieldTypeSmallInteger" when IsInt32(number):
                written.SInt(4, (long)number);
                break;

            case "esriFieldTypeInteger" when IsInt32(number):
                written.SInt(5, (long)number);
                break;

            case "esriFieldTypeDate":
                written.Double(8, OleDays(number));
                break;

            // D-472: observed only in a mobile geodatabase ArcGIS Pro 3.7 wrote; ArcGIS Online's answer was never seen with
            // them, so the REST answer keeps writing them as Any (ADR-314 §5.3, D-484).
            case "esriFieldTypeSingle" when file:
                written.Float(6, (float)number);
                break;

            case "esriFieldTypeDouble" when file:
                written.Double(7, (double)number);
                break;

            case "esriFieldTypeBigInteger" when file && IsInt64(number):
                written.SInt(11, (long)number);
                break;

            // D-484, observed 2026-12-10 on public ArcGIS Online layers: a code on a Double field is field 7, a fixed64
            // double, whole or fractional (0.4 and 1.1 on one layer, 10 and 5000 on another) — unlike a Double range,
            // whose bounds are zigzag integers in field 12.
            case "esriFieldTypeDouble":
                written.Double(7, (double)number);
                break;
        }
    }

    /// <summary>
    /// A geodatabase's own contingent values — the message <see cref="WriteDefinition"/> writes and ArcGIS Pro keeps in
    /// <c>GDB_Items.ContingentValues</c> — read back into values (ADR-312 §5.8, D-473).
    /// </summary>
    /// <param name="blob">The message's bytes.</param>
    /// <param name="groups">The table's field groups, already keyed by the columns the values are for.</param>
    /// <param name="fieldTypeOf">Each column's ArcGIS field type, which says how a range and a code are read.</param>
    /// <param name="hasSubtypes">Whether the layer has subtypes, so an absent code is subtype 0 and not none.</param>
    /// <returns>The values, in the order the message holds them.</returns>
    /// <exception cref="FormatException">The bytes are not such a message, or name a group the table does not have.</exception>
    /// <remarks>
    /// <b>Every member <c>docs/research/mobile-geodatabase-format.md</c> §7 observed is read</b>, and also the REST answer's
    /// Double range (12), so a message this server or ArcGIS Online wrote reads the same. A member that is none of them is
    /// refused rather than read as Any: a value read wider than its archive held is a value that lets an editor enter what
    /// its owner ruled out.
    /// </remarks>
    public static IReadOnlyList<ContingentValue> ReadDefinition(
        ReadOnlySpan<byte> blob, IReadOnlyList<FieldGroup> groups, Func<string, string?> fieldTypeOf, bool hasSubtypes)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(fieldTypeOf);

        List<string> table = [];
        List<byte[]> fieldGroups = [];
        ProtoReader definition = new(blob);

        while (!definition.AtEnd)
        {
            (int field, int wire) = definition.Tag();

            if (field == 1 && wire == 2)
            {
                fieldGroups.Add(definition.Bytes().ToArray());
            }
            else if (field == 2 && wire == 2)
            {
                table.Add(System.Text.Encoding.UTF8.GetString(definition.Bytes()));
            }
            else
            {
                definition.Skip(wire);
            }
        }

        List<ContingentValue> read = [];

        foreach (byte[] bytes in fieldGroups)
        {
            ProtoReader fieldGroup = new(bytes);
            string? name = null;
            List<byte[]> values = [];

            while (!fieldGroup.AtEnd)
            {
                (int field, int wire) = fieldGroup.Tag();

                if (field == 1 && wire == 2)
                {
                    name = System.Text.Encoding.UTF8.GetString(fieldGroup.Bytes());
                }
                else if (field == 2 && wire == 2)
                {
                    ProtoReader list = new(fieldGroup.Bytes());

                    while (!list.AtEnd)
                    {
                        (int member, int memberWire) = list.Tag();

                        if (member == 1 && memberWire == 2)
                        {
                            values.Add(list.Bytes().ToArray());
                        }
                        else
                        {
                            list.Skip(memberWire);
                        }
                    }
                }
                else
                {
                    fieldGroup.Skip(wire);
                }
            }

            FieldGroup group = groups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException($"values for the field group '{name}', which the table does not declare.");

            foreach (byte[] value in values)
            {
                read.Add(ReadValue(value, group, table, fieldTypeOf, hasSubtypes));
            }
        }

        return read;
    }

    private static ContingentValue ReadValue(
        byte[] bytes, FieldGroup group, List<string> table, Func<string, string?> fieldTypeOf, bool hasSubtypes)
    {
        ProtoReader value = new(bytes);
        int id = 0;
        long? subtype = null;
        bool retired = false;
        List<ContingentEntry> entries = [];

        while (!value.AtEnd)
        {
            (int field, int wire) = value.Tag();

            switch (field, wire)
            {
                case (1, 0):
                    id = checked((int)value.Varint());
                    break;

                case (2, 0):
                    subtype = value.SInt();
                    break;

                case (3, 0):
                    retired = value.Varint() != 0;
                    break;

                case (4, 2):
                    if (entries.Count >= group.Fields.Count)
                    {
                        throw new FormatException($"a value of '{group.Name}' has more entries than the group has fields.");
                    }

                    string column = group.Fields[entries.Count];
                    entries.Add(ReadEntry(value.Bytes(), column, fieldTypeOf(column), table));
                    break;

                default:
                    value.Skip(wire);
                    break;
            }
        }

        return new ContingentValue(id, group.Name, subtype ?? (hasSubtypes ? 0 : null), retired, entries);
    }

    private static ContingentEntry ReadEntry(ReadOnlySpan<byte> bytes, string column, string? fieldType, List<string> table)
    {
        ProtoReader entry = new(bytes);
        ContingentEntry read = new(column, ContingentKind.Any);
        bool date = fieldType == "esriFieldTypeDate";

        while (!entry.AtEnd)
        {
            (int field, int wire) = entry.Tag();

            read = (field, wire) switch
            {
                (1, 2) => Skipped(ref entry, wire, read with { Kind = ContingentKind.Null }),
                (2, 2) or (12, 2) => ReadRange(entry.Bytes(), read, date, whole: true),
                (3, 2) => ReadRange(entry.Bytes(), read, date, whole: false),
                (4, 0) or (5, 0) or (11, 0) => read with { Kind = ContingentKind.CodedValue, Code = DomainValue.Of(entry.SInt()) },
                (6, 5) => read with { Kind = ContingentKind.CodedValue, Code = DomainValue.Of((decimal)entry.Float()) },
                (7, 1) => read with { Kind = ContingentKind.CodedValue, Code = DomainValue.Of((decimal)entry.Double()) },
                (8, 1) => read with { Kind = ContingentKind.CodedValue, Code = DomainValue.Of(Milliseconds(entry.Double())) },
                (10, 0) => read with { Kind = ContingentKind.CodedValue, Code = DomainValue.Of(Text(table, entry.Varint())) },
                _ => throw new FormatException($"an entry for '{column}' with the member {field}, which this reader does not know."),
            };
        }

        return read;
    }

    private static ContingentEntry Skipped(ref ProtoReader entry, int wire, ContingentEntry read)
    {
        entry.Skip(wire);
        return read;
    }

    private static ContingentEntry ReadRange(ReadOnlySpan<byte> bytes, ContingentEntry read, bool date, bool whole)
    {
        ProtoReader bounds = new(bytes);
        double min = 0;
        double max = 0;

        while (!bounds.AtEnd)
        {
            (int field, int wire) = bounds.Tag();

            switch (field, wire, whole)
            {
                case (1, 0, true):
                    min = bounds.SInt();
                    break;

                case (2, 0, true):
                    max = bounds.SInt();
                    break;

                case (1, 1, false):
                    min = bounds.Double();
                    break;

                case (2, 1, false):
                    max = bounds.Double();
                    break;

                default:
                    bounds.Skip(wire);
                    break;
            }
        }

        return read with
        {
            Kind = ContingentKind.Range,
            Min = DomainValue.Of(date ? Milliseconds(min) : (decimal)min),
            Max = DomainValue.Of(date ? Milliseconds(max) : (decimal)max),
        };
    }

    /// <summary>OLE Automation days as epoch milliseconds, to the millisecond.</summary>
    private static decimal Milliseconds(double days) => Math.Round((decimal)((days - OleEpochDays) * MillisecondsPerDay), 0);

    private static string Text(List<string> table, ulong index) =>
        index < (ulong)table.Count
            ? table[(int)index]
            : throw new FormatException($"a text code at {index} of a string table of {table.Count}.");

    private static double OleDays(decimal milliseconds) => ((double)milliseconds / MillisecondsPerDay) + OleEpochDays;

    /// <summary>
    /// A range as a mobile geodatabase keeps it — D-472, observed in files ArcGIS Pro 3.7 wrote: a date in OLE Automation
    /// days, not milliseconds; bounds that are both whole and within 32 bits as field 2's zigzag varints, on any number or
    /// date field; anything else as field 3's two doubles. Field 12, which ArcGIS Online's answer uses for a Double range,
    /// Pro does not read as a range (a file this server wrote with it was read back as two denormal numbers).
    /// </summary>
    private static void FileRange(ProtoBuffer written, decimal min, decimal max, ContingentValuesDocument.ServedField field)
    {
        if (field.FieldType is not ("esriFieldTypeSmallInteger" or "esriFieldTypeInteger" or "esriFieldTypeBigInteger"
            or "esriFieldTypeSingle" or "esriFieldTypeDouble" or "esriFieldTypeDate"))
        {
            return;
        }

        (double low, double high) = field.FieldType == "esriFieldTypeDate"
            ? (OleDays(min), OleDays(max))
            : ((double)min, (double)max);
        ProtoBuffer bounds = new();

        // INFERRED from eleven observed ranges: 100..500, -7..0, -3..10, -5..70000 and whole-day dates went to field 2;
        // 1.5..4.25, 0.5..1, -0.25..0, half a day, and 0..1e12 (whole, past 32 bits) went to field 3.
        if (low == Math.Truncate(low) && high == Math.Truncate(high)
            && low is >= int.MinValue and <= int.MaxValue && high is >= int.MinValue and <= int.MaxValue)
        {
            Whole(bounds, (decimal)low, (decimal)high);
            written.Message(2, bounds);
            return;
        }

        if (low != 0)
        {
            bounds.Double(1, low);
        }

        if (high != 0)
        {
            bounds.Double(2, high);
        }

        written.Message(3, bounds);
    }

    private static void Range(ProtoBuffer written, decimal min, decimal max, ContingentValuesDocument.ServedField field)
    {
        ProtoBuffer bounds = new();

        switch (field.FieldType)
        {
            case "esriFieldTypeSmallInteger" or "esriFieldTypeInteger" when IsInt32(min) && IsInt32(max):
                Whole(bounds, min, max);
                written.Message(2, bounds);
                break;

            case "esriFieldTypeDate":
                if (min != 0)
                {
                    bounds.Double(1, (double)min);
                }

                if (max != 0)
                {
                    bounds.Double(2, (double)max);
                }

                written.Message(3, bounds);
                break;

            case "esriFieldTypeDouble" when IsInt64(min) && IsInt64(max):
                Whole(bounds, min, max);
                written.Message(12, bounds);
                break;
        }
    }

    private static void Whole(ProtoBuffer bounds, decimal min, decimal max)
    {
        if (min != 0)
        {
            bounds.SInt(1, (long)min);
        }

        if (max != 0)
        {
            bounds.SInt(2, (long)max);
        }
    }

    private static bool IsInt32(decimal value) => value == decimal.Truncate(value) && value is >= int.MinValue and <= int.MaxValue;

    private static bool IsInt64(decimal value) => value == decimal.Truncate(value) && value is >= long.MinValue and <= long.MaxValue;
}
