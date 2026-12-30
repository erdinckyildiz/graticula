using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Graticula.Features;

namespace Graticula.Linear;

/// <summary>
/// The rows that say what was done to routes, for the events to follow later. ArcGIS publishes the outline of what a row holds; where the
/// route lay before and after is an element of ours in it — ADR-378 §5.5.
/// </summary>
public static class LrsEditLog
{
    private static readonly XNamespace Ours = "urn:graticula:linear-referencing";
    private static readonly XNamespace Instance = "https://www.w3.org/2001/XMLSchema-instance";

    /// <summary>ArcGIS's word for what was done.</summary>
    /// <param name="activity">It.</param>
    /// <returns>The word.</returns>
    public static string Word(RouteActivity activity) => activity switch
    {
        RouteActivity.Calibrate => "CalibrateRoute",
        RouteActivity.CartoRealign => "CartoRealignRoute",
        RouteActivity.RealignOverlapping => "RealignOverlappingRoute",
        _ => activity + "Route",
    };

    /// <summary>A row for the log.</summary>
    /// <param name="edit">What was done.</param>
    /// <param name="definition">The system.</param>
    /// <param name="transaction">The id of the operation it was done in.</param>
    /// <param name="user">Who did it.</param>
    /// <param name="now">When.</param>
    /// <returns>The row's values.</returns>
    public static Dictionary<string, object?> Row(RouteEdit edit, LrsDefinition definition, string transaction, string user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(definition);
        return new Dictionary<string, object?>
        {
            [LrsField.TransactionId] = transaction,
            [LrsField.TransactionDate] = now,
            [LrsField.UserName] = user,
            [LrsField.ActivityType] = (long)edit.Activity,
            [LrsField.LrsId] = LrsSheet.Written(definition.Id),
            [LrsField.NetworkId] = (long)edit.Network.Id,
            [LrsField.RouteId] = edit.RouteId,
            [LrsField.ToRouteId] = edit.ToRouteId,
            [LrsField.FromDate] = edit.From,
            [LrsField.ToDate] = edit.To,
            [LrsField.EditData] = Write(edit, now),
            [LrsField.Processed] = 0L,
        };
    }

    /// <summary>What was done, as a row holds it.</summary>
    /// <param name="edit">It.</param>
    /// <param name="now">When.</param>
    /// <returns>The words.</returns>
    public static string Write(RouteEdit edit, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(edit);
        RouteLine shown = edit.After.IsEmpty ? edit.Before : edit.After;
        XElement activity = new(
            "RouteEditActivity", new XAttribute(Instance + "type", Word(edit.Activity) + "Info"), new XAttribute("RouteId", edit.RouteId),
            new XAttribute("ToRouteId", edit.ToRouteId), new XAttribute("OperationTime", now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
            new XAttribute("DoNotApplyEventBehaviors", edit.Silent ? "true" : "false"),
            new XElement("RouteStates", new XElement(
                "RouteState", new XAttribute("RouteId", edit.RouteId), new XAttribute("FirstM", Number(shown.Range?.From)), new XAttribute("LastM", Number(shown.Range?.To)),
                new XAttribute("LineOrder", 0), new XAttribute("IsReversed", edit.Activity == RouteActivity.Reverse ? "true" : "false"))),
            new XElement(Ours + "Shapes", new XElement(Ours + "Before", Pack(edit.Before)), new XElement(Ours + "After", Pack(edit.After))));
        return "<?xml version=\"1.0\"?>\r\n"
            + new XElement("RouteEditModel", new XAttribute(XNamespace.Xmlns + "xsi", Instance.NamespaceName), new XAttribute("SchemaVersion", 3), activity)
                .ToString(SaveOptions.DisableFormatting) + "\r\n";

        static string Number(double? value) => value is { } v ? v.ToString("R", CultureInfo.InvariantCulture) : "NaN";
    }

    /// <summary>What a row says was done.</summary>
    /// <param name="definition">The system.</param>
    /// <param name="row">The row.</param>
    /// <returns>It, or null when the row says nothing that can be followed.</returns>
    public static RouteEdit? Read(LrsDefinition definition, SheetRow row)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(row);

        if (definition.Network((int)(row.Number(LrsField.NetworkId) ?? -1)) is not { } network || row.Text(LrsField.RouteId) is not { } id
            || row.Number(LrsField.ActivityType) is not { } activity || !Enum.IsDefined((RouteActivity)(int)activity) || row.Text(LrsField.EditData) is not { } said)
        {
            return null;
        }

        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(said), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XElement root = XElement.Load(reader);
            XElement? shapes = root.Descendants(Ours + "Shapes").FirstOrDefault();
            return new RouteEdit(
                network, (RouteActivity)(int)activity, id, row.Text(LrsField.ToRouteId) ?? id, LrsSheet.From(row), LrsSheet.To(row),
                Unpack(shapes?.Element(Ours + "Before")?.Value), Unpack(shapes?.Element(Ours + "After")?.Value),
                root.Element("RouteEditActivity")?.Attribute("DoNotApplyEventBehaviors")?.Value == "true");
        }
        catch (Exception wrong) when (wrong is XmlException or FormatException or InvalidDataException)
        {
            return null;
        }
    }

    private static string Pack(RouteLine line)
    {
        List<double> numbers = [];

        foreach (IReadOnlyList<RouteVertex> part in line.Parts)
        {
            numbers.Add(part.Count);
            numbers.AddRange(part.SelectMany(v => new[] { v.X, v.Y, v.Z, v.M }));
        }

        byte[] bytes = new byte[numbers.Count * 8];

        for (int i = 0; i < numbers.Count; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), numbers[i]);
        }

        using MemoryStream packed = new();

        using (DeflateStream deflate = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(bytes);
        }

        return Convert.ToBase64String(packed.ToArray());
    }

    private static RouteLine Unpack(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return RouteLine.Empty;
        }

        using MemoryStream open = new();

        using (DeflateStream deflate = new(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress))
        {
            deflate.CopyTo(open);
        }

        byte[] bytes = open.ToArray();
        int at = 0;
        List<IReadOnlyList<RouteVertex>> parts = [];

        while (at + 8 <= bytes.Length)
        {
            double count = Next();
            RouteVertex[] part = count >= 0 && count <= (bytes.Length - at) / 32 ? new RouteVertex[(int)count] : throw new InvalidDataException("The shape ends early.");

            for (int i = 0; i < part.Length; i++)
            {
                part[i] = new RouteVertex(Next(), Next(), Next(), Next());
            }

            parts.Add(part);
        }

        return new RouteLine(parts);

        double Next()
        {
            at += 8;
            return at <= bytes.Length ? BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(at - 8)) : throw new InvalidDataException("The shape ends early.");
        }
    }
}
