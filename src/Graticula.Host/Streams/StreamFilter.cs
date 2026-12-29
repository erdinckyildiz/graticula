using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Host.Streams;

/// <summary>
/// What one subscriber asked to see: a where clause, an envelope and a list of fields — ArcGIS's <c>subscribe</c>
/// filter, ADR-324 §5.5.
/// </summary>
/// <remarks>
/// <para>
/// <b>The where clause is the server's one parser</b> (<see cref="WhereClause"/>) checked against the stream's fields,
/// and evaluated here on each observation. What the reference names — <c>AND OR NOT</c>, the six comparisons,
/// <c>IS [NOT] NULL</c>, <c>IN</c>, <c>LIKE</c>, field against field — is evaluated, and since ADR-381 the functions, arithmetic,
/// casts and <c>CASE</c> that a feature layer's clause may have (<see cref="StreamExpression"/>).
/// </para>
/// <para>
/// <b>The envelope is kept in the stream's reference</b>, so an observation is tested as it arrives, before it is
/// projected for anybody.
/// </para>
/// </remarks>
internal sealed class StreamFilter
{
    /// <summary>The filter that lets everything through.</summary>
    public static StreamFilter All { get; } = new(null, null, null, null, null, null);

    private StreamFilter(
        string? whereText, AttributePredicate? where, JsonNode? geometryJson, Envelope? envelope, string? outFieldsText,
        IReadOnlySet<string>? outFields)
    {
        WhereText = whereText;
        Where = where;
        GeometryJson = geometryJson;
        Envelope = envelope;
        OutFieldsText = outFieldsText;
        OutFields = outFields;
    }

    /// <summary>The where clause as the subscriber wrote it, or null.</summary>
    public string? WhereText { get; }

    /// <summary>The parsed clause, or null for none.</summary>
    public AttributePredicate? Where { get; }

    /// <summary>The envelope as the subscriber sent it, or null.</summary>
    public JsonNode? GeometryJson { get; }

    /// <summary>The envelope in the stream's reference, or null.</summary>
    public Envelope? Envelope { get; }

    /// <summary>The field list as the subscriber wrote it, or null.</summary>
    public string? OutFieldsText { get; }

    /// <summary>The fields to send, by the stream's own names; null for all.</summary>
    public IReadOnlySet<string>? OutFields { get; }

    /// <summary>Whether an observation passes.</summary>
    /// <param name="feature">The observation, in the stream's reference.</param>
    /// <returns>True when the subscriber is to receive it.</returns>
    public bool Passes(StreamFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (Envelope is { } envelope && !feature.Geometry.Envelope.Intersects(envelope))
        {
            return false;
        }

        if (Envelope is { } box && feature.Geometry is not Point
            && !GeometryPredicates.Intersects(feature.Geometry, Box(box)))
        {
            return false;
        }

        return Where is null || StreamWhere.Holds(Where, feature);
    }

    private static Polygon Box(Envelope e) => new(new LinearRing(XySequence.Wrap(
        [e.MinX, e.MinY, e.MaxX, e.MinY, e.MaxX, e.MaxY, e.MinX, e.MaxY, e.MinX, e.MinY])));

    /// <summary>The filter as the reference's answer to a filter message carries it.</summary>
    public JsonObject ToJson()
    {
        JsonObject filter = [];
        if (GeometryJson is not null)
        {
            filter["geometry"] = GeometryJson.DeepClone();
        }

        if (WhereText is not null)
        {
            filter["where"] = WhereText;
        }

        if (OutFieldsText is not null)
        {
            filter["outFields"] = OutFieldsText;
        }

        return filter;
    }

    /// <summary>
    /// A filter built from parts: each part not given (<see cref="Keep"/>) is this filter's, each given as null is
    /// cleared, each given as text replaces this filter's.
    /// </summary>
    /// <param name="definition">The stream.</param>
    /// <param name="where">The where clause, null to clear, or <see cref="Keep"/>.</param>
    /// <param name="geometry">The envelope as JSON or four numbers, null to clear, or <see cref="KeepNode"/>.</param>
    /// <param name="outFields">The field list, null to clear, or <see cref="Keep"/>.</param>
    /// <param name="envelopeInStream">The envelope in the stream's reference, given when <paramref name="geometry"/> names one.</param>
    /// <param name="errors">Every reason a part was refused.</param>
    /// <returns>The filter, or null when a part was refused.</returns>
    public StreamFilter? With(
        StreamDefinition definition, string? where, JsonNode? geometry, string? outFields, Envelope? envelopeInStream,
        List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(errors);

        string? whereText = ReferenceEquals(where, Keep) ? WhereText : Blank(where);
        AttributePredicate? predicate = ReferenceEquals(where, Keep) ? Where : null;
        if (!ReferenceEquals(where, Keep) && whereText is not null)
        {
            predicate = StreamWhere.Parse(definition, whereText, errors);
        }

        JsonNode? geometryJson = ReferenceEquals(geometry, KeepNode) ? GeometryJson : geometry;
        Envelope? envelope = ReferenceEquals(geometry, KeepNode) ? Envelope : envelopeInStream;

        string? fieldsText = ReferenceEquals(outFields, Keep) ? OutFieldsText : Blank(outFields);
        IReadOnlySet<string>? fields = ReferenceEquals(outFields, Keep) ? OutFields : null;
        if (!ReferenceEquals(outFields, Keep) && fieldsText is not null)
        {
            fields = ParseOutFields(definition, fieldsText, errors);
        }

        return errors.Count > 0 ? null : new StreamFilter(whereText, predicate, geometryJson, envelope, fieldsText, fields);
    }

    /// <summary>The marker for a text part left as it was.</summary>
    public static readonly string Keep = new(['\u0000', 'k']);

    /// <summary>The marker for a geometry left as it was.</summary>
    public static readonly JsonNode KeepNode = JsonValue.Create("\u0000keep")!;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static HashSet<string>? ParseOutFields(StreamDefinition definition, string text, List<string> errors)
    {
        if (text.Trim() == "*")
        {
            return null;
        }

        HashSet<string> fields = new(StringComparer.Ordinal);
        foreach (string asked in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (asked == "*")
            {
                return null;
            }

            if (string.Equals(asked, StreamDefinition.ObjectIdField, StringComparison.OrdinalIgnoreCase))
            {
                fields.Add(StreamDefinition.ObjectIdField);
            }
            else if (definition.Field(asked) is { } field)
            {
                fields.Add(field.Name);
            }
            else
            {
                errors.Add($"The field \"{asked}\" does not exist in this Stream Service's schema.");
            }
        }

        // The object id and the track always go: a client keys its features on the one and draws tracks by the other.
        fields.Add(StreamDefinition.ObjectIdField);
        fields.Add(definition.Field(definition.TrackIdField)!.Name);
        return fields;
    }

    /// <summary>
    /// Reads an envelope as the reference allows it — four numbers, or a JSON object with <c>xmin</c>, <c>ymin</c>,
    /// <c>xmax</c>, <c>ymax</c> and an optional <c>spatialReference</c>.
    /// </summary>
    /// <param name="text">The parameter's text, or null.</param>
    /// <param name="node">The parameter as JSON, when it came in a filter message.</param>
    /// <param name="envelope">The envelope.</param>
    /// <param name="wkid">The reference it names, or null.</param>
    /// <param name="json">The envelope as JSON, to echo back.</param>
    /// <param name="error">Why not.</param>
    /// <returns>Whether it was read.</returns>
    public static bool TryReadEnvelope(
        string? text, JsonNode? node, out Envelope envelope, out int? wkid, out JsonNode? json, out string? error)
    {
        envelope = default;
        wkid = null;
        json = null;
        error = null;

        if (node is null && text is not null)
        {
            string trimmed = text.Trim();
            if (trimmed.StartsWith('{'))
            {
                try
                {
                    node = JsonNode.Parse(trimmed);
                }
                catch (JsonException)
                {
                    error = "The geometry filter is not valid JSON.";
                    return false;
                }
            }
            else
            {
                string[] parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
                double[] numbers = new double[4];
                if (parts.Length != 4 || parts.Where((p, i) => !double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i])).Any())
                {
                    error = "The geometry filter is an envelope: <xmin>,<ymin>,<xmax>,<ymax>, or a JSON envelope.";
                    return false;
                }

                node = new JsonObject { ["xmin"] = numbers[0], ["ymin"] = numbers[1], ["xmax"] = numbers[2], ["ymax"] = numbers[3] };
            }
        }

        if (node is not JsonObject box)
        {
            error = "The geometry filter is an envelope with xmin, ymin, xmax and ymax.";
            return false;
        }

        if (box.ContainsKey("rings") || box.ContainsKey("paths") || box.ContainsKey("points") || box.ContainsKey("x"))
        {
            error = "The geometry filter accepts only an envelope (esriGeometryEnvelope), as ArcGIS's subscribe does.";
            return false;
        }

        double? Number(string key) => box[key] is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
        if (Number("xmin") is not { } xmin || Number("ymin") is not { } ymin || Number("xmax") is not { } xmax
            || Number("ymax") is not { } ymax || xmin > xmax || ymin > ymax)
        {
            error = "The geometry filter needs numbers xmin <= xmax and ymin <= ymax.";
            return false;
        }

        JsonNode? reference = box["spatialReference"];
        if (reference?["latestWkid"] is JsonValue latest && latest.TryGetValue(out int l))
        {
            wkid = l;
        }
        else if (reference?["wkid"] is JsonValue code && code.TryGetValue(out int w))
        {
            wkid = w;
        }

        envelope = new Envelope(xmin, ymin, xmax, ymax);
        json = box.DeepClone();
        return true;
    }
}

/// <summary>Evaluates a parsed where clause on one observation — ADR-324 §5.5.</summary>
internal static class StreamWhere
{
    /// <summary>Reads a clause over a stream's fields; null when it is empty, or when it cannot be read and <paramref name="errors"/> says why.</summary>
    public static AttributePredicate? Parse(StreamDefinition definition, string? text, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "1=1", StringComparison.Ordinal))
        {
            return null;
        }

        IReadOnlyDictionary<string, FieldType> types = definition.ParserTypes();
        if (!WhereClause.TryParse(text, types.Keys.ToList(), name => "\"" + name + "\"", out ParsedWhere parsed, out string? error, types))
        {
            errors.Add($"The where clause cannot be read: {error}");
            return null;
        }

        if (parsed.Predicate is { } predicate && Unsupported(predicate) is { } refused)
        {
            errors.Add(refused);
            return null;
        }

        return parsed.Predicate;
    }

    /// <summary>Whether a clause has a test no stream can answer; the grammar has none today, and a new one is refused, not ignored.</summary>
    /// <param name="predicate">The parsed clause.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Unsupported(AttributePredicate predicate) => predicate switch
    {
        AttributePredicate.Conjunction c => Unsupported(c.Left) ?? Unsupported(c.Right),
        AttributePredicate.Disjunction d => Unsupported(d.Left) ?? Unsupported(d.Right),
        AttributePredicate.Negation n => Unsupported(n.Operand),
        AttributePredicate.Comparison or AttributePredicate.IsNull or AttributePredicate.Matches or AttributePredicate.Between
            or AttributePredicate.OneOf or AttributePredicate.MatchesNothing or AttributePredicate.ExpressionComparison
            or AttributePredicate.ExpressionIsNull or AttributePredicate.ExpressionMatches or AttributePredicate.ExpressionBetween
            or AttributePredicate.ExpressionOneOf => null,
        _ => "A stream's where clause has a test that is not evaluated on a stream.",
    };

    /// <summary>Whether an observation satisfies a clause <see cref="Unsupported"/> accepted.</summary>
    /// <param name="predicate">The clause.</param>
    /// <param name="feature">The observation.</param>
    /// <returns>True when it holds. A comparison with null is false, as in SQL.</returns>
    public static bool Holds(AttributePredicate predicate, StreamFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return predicate switch
        {
            AttributePredicate.Conjunction c => Holds(c.Left, feature) && Holds(c.Right, feature),
            AttributePredicate.Disjunction d => Holds(d.Left, feature) || Holds(d.Right, feature),
            AttributePredicate.Negation n => !Holds(n.Operand, feature),
            AttributePredicate.Comparison c => Compare(Value(feature, c.Column), c.Value, c.IgnoreCase) is { } order && Is(c.Operator, order),
            AttributePredicate.IsNull n => (Value(feature, n.Column) is null) != n.Negated,
            AttributePredicate.Matches m => Value(feature, m.Column) is { } v
                && Like(Convert.ToString(v, CultureInfo.InvariantCulture)!, m.Pattern, m.IgnoreCase) != m.Negated,
            AttributePredicate.Between b => Value(feature, b.Column) is { } v
                && (Compare(v, b.Low, false) is >= 0 && Compare(v, b.High, false) is <= 0) != b.Negated,
            AttributePredicate.OneOf o => Value(feature, o.Column) is { } v
                && o.Values.Any(candidate => Compare(v, candidate, false) == 0) != o.Negated,
            AttributePredicate.MatchesNothing => false,
            AttributePredicate.ExpressionComparison e =>
                Compare(StreamExpression.Value(e.Left, feature), StreamExpression.Value(e.Right, feature), false) is { } order && Is(e.Operator, order),
            AttributePredicate.ExpressionIsNull n => (StreamExpression.Value(n.Operand, feature) is null) != n.Negated,
            AttributePredicate.ExpressionMatches m => StreamExpression.Text(StreamExpression.Value(m.Operand, feature)) is { } text
                && Like(text, m.Pattern, false) != m.Negated,
            AttributePredicate.ExpressionBetween b => StreamExpression.Value(b.Operand, feature) is { } v
                && StreamExpression.Value(b.Low, feature) is { } low && StreamExpression.Value(b.High, feature) is { } high
                && (Compare(v, low, false) is >= 0 && Compare(v, high, false) is <= 0) != b.Negated,
            AttributePredicate.ExpressionOneOf o => StreamExpression.Value(o.Operand, feature) is { } v
                && o.Values.Any(candidate => Compare(v, candidate, false) == 0) != o.Negated,
            _ => false,
        };
    }

    /// <summary>An observation's value for a field, whatever case its name is written in.</summary>
    internal static object? Value(StreamFeature feature, string column)
    {
        if (string.Equals(column, StreamDefinition.ObjectIdField, StringComparison.OrdinalIgnoreCase))
        {
            return feature.ObjectId;
        }

        foreach ((string name, object? value) in feature.Attributes)
        {
            if (string.Equals(name, column, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    private static bool Is(ComparisonOperator op, int order) => op switch
    {
        ComparisonOperator.Equal => order == 0,
        ComparisonOperator.NotEqual => order != 0,
        ComparisonOperator.LessThan => order < 0,
        ComparisonOperator.LessThanOrEqual => order <= 0,
        ComparisonOperator.GreaterThan => order > 0,
        ComparisonOperator.GreaterThanOrEqual => order >= 0,
        _ => false,
    };

    /// <summary>Orders two values, or null when either is null or they cannot be compared.</summary>
    internal static int? Compare(object? left, object? right, bool ignoreCase)
    {
        if (left is null || right is null)
        {
            return null;
        }

        if (Number(left) is { } a && Number(right) is { } b)
        {
            return a.CompareTo(b);
        }

        // Text is compared case-sensitively, as the reference says, unless the clause folded case (UPPER, LOWER).
        return string.Compare(
            Convert.ToString(left, CultureInfo.InvariantCulture), Convert.ToString(right, CultureInfo.InvariantCulture),
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static double? Number(object value) => value switch
    {
        long l => l,
        int i => i,
        short s => s,
        double d => d,
        float f => f,
        decimal m => (double)m,
        DateTimeOffset moment => moment.ToUnixTimeMilliseconds(),
        DateTime date => new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
        _ => null,
    };

    private static bool Like(string text, string pattern, bool ignoreCase)
    {
        string expression = "^" + Regex.Escape(pattern).Replace("%", ".*", StringComparison.Ordinal).Replace("_", ".", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(text, expression, (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }
}
