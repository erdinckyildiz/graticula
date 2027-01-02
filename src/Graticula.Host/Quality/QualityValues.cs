using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Graticula.Catalog;
using Graticula.Features;

namespace Graticula.Host.Quality;

/// <summary>A feature that breaks a rule.</summary>
/// <param name="Feature">Its identity.</param>
/// <param name="Value">What was found, for whoever reads it; null where there is nothing to show.</param>
/// <param name="Other">The other feature it is about, or null.</param>
/// <param name="Place">Where to look, in the layer's reference; null for the feature's own place.</param>
internal sealed record QualityFault(string Feature, string? Value = null, string? Other = null, Graticula.Geometries.Point? Place = null);

/// <summary>Looks at the values of one layer's features, one after another, for one rule — ADR-403 §5.3.</summary>
internal sealed class QualityValues
{
    private readonly QualityRule _rule;
    private readonly FieldType _type;
    private readonly Regex? _pattern;
    private readonly HashSet<string>? _allowed;
    private readonly (IComparable? Min, IComparable? Max) _between;
    private readonly IReadOnlySet<string>? _there;
    private readonly Dictionary<string, string?> _seen = new(StringComparer.Ordinal);

    /// <summary>Prepares a rule for a layer.</summary>
    /// <param name="rule">The rule, its fields spelled as the layer spells them.</param>
    /// <param name="fields">The layer's fields.</param>
    /// <param name="there">For a value that has to be in another layer, that layer's values.</param>
    /// <exception cref="QualityException">The rule does not fit the layer.</exception>
    public QualityValues(QualityRule rule, LayerDescription fields, IReadOnlySet<string>? there = null)
    {
        _rule = rule;
        _there = there;
        FieldDescription? field = rule.Field is { } name ? fields.Find(name) : null;
        _type = field?.Type ?? FieldType.Unknown;

        if (rule.Kind == "pattern")
        {
            _pattern = QualityDefinition.Expression(rule.Pattern!);
        }

        if (rule.Kind == "range")
        {
            _between = (Bound(rule.Min), Bound(rule.Max));
        }

        if (rule.Kind == "list")
        {
            // With no list of its own, the field's domain is the list; a domain may also be a range.
            FieldDomain? domain = rule.Values.Count == 0 ? field?.Domain : null;

            if (domain is { Kind: DomainKind.Range })
            {
                _between = (domain.Min?.Number, domain.Max?.Number);
            }
            else
            {
                _allowed = rule.Values.Count > 0 ? [.. rule.Values.Select(v => decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal n) && Numeric(_type) ? Said(n)! : v)]
                    : domain is not null ? [.. domain.Codes.Select(c => c.Code.Number is { } n ? Said(n)! : c.Code.Text!)]
                    : throw new QualityException($"The field '{rule.Field}' has no list of values, and the rule gives none.");
            }
        }
    }

    /// <summary>The features that shared a value with one already seen; the first of them is told when the second is met.</summary>
    public IEnumerable<QualityFault> Look(Feature feature)
    {
        object? value = _rule.Field is { } field ? Plain(feature[field]) : null;
        bool empty = value is null or "" || value is string text && string.IsNullOrWhiteSpace(text);

        switch (_rule.Kind)
        {
            case "expression":
                return [new QualityFault(feature.Id)];

            case "required":
                return empty ? [new QualityFault(feature.Id)] : [];

            case "unique":
            {
                string?[] parts = [.. _rule.Fields.Select(f => Said(Plain(feature[f])))];

                // Nothing is not a value that two features share.
                if (parts.All(string.IsNullOrEmpty))
                {
                    return [];
                }

                string key = string.Join('\u001f', parts), shown = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

                if (!_seen.TryGetValue(key, out string? first))
                {
                    if (_seen.Count >= QualityLook.MostTold)
                    {
                        throw new QualityException($"'{_rule.Layer}' has more than {QualityLook.MostTold:N0} features to compare. Say which ones the rule is about.");
                    }

                    _seen[key] = feature.Id;
                    return [];
                }

                _seen[key] = null;
                return first is null ? [new QualityFault(feature.Id, shown)] : [new QualityFault(first, shown), new QualityFault(feature.Id, shown)];
            }

            // What is empty is another rule's matter.
            case var _ when empty:
                return [];

            case "range":
            case "list" when _allowed is null:
            {
                IComparable is_ = Comparable(value!);
                bool inside = (_between.Min is null || Compare(is_, _between.Min) >= 0) && (_between.Max is null || Compare(is_, _between.Max) <= 0);
                return inside ? [] : Wrong();
            }

            case "list":
                return _allowed!.Contains(Said(value)!) ? [] : Wrong();

            case "pattern":
                return Matches(Said(value)!) ? [] : Wrong();

            case "length":
            {
                int length = new StringInfo(Said(value)!).LengthInTextElements;
                return (_rule.Min is not { } least || length >= Number(least)) && (_rule.Max is not { } most || length <= Number(most)) ? [] : Wrong();
            }

            case "compare":
            {
                object? other = Plain(feature[_rule.Other!]);

                if (other is null or "")
                {
                    return [];
                }

                int order = Compare(Comparable(value!), Comparable(other));
                bool holds = _rule.Compare switch { "=" => order == 0, "!=" => order != 0, "<" => order < 0, "<=" => order <= 0, ">" => order > 0, _ => order >= 0 };
                return holds ? [] : [new QualityFault(feature.Id, $"{Said(value)} · {Said(other)}")];
            }

            case "related":
                return _there!.Contains(Said(value)!) ? [] : Wrong();

            default:
                throw new InvalidOperationException($"'{_rule.Kind}' is not a rule about values.");
        }

        IEnumerable<QualityFault> Wrong() => [new QualityFault(feature.Id, Said(value))];
    }

    private bool Matches(string value)
    {
        try
        {
            return _pattern!.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool Numeric(FieldType type) =>
        type is FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Single or FieldType.Double;

    /// <summary>A bound as the field holds it.</summary>
    private IComparable? Bound(string? text)
    {
        if (text is null)
        {
            return null;
        }

        if (_type is FieldType.Date)
        {
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
                ? at.UtcDateTime : throw new QualityException($"'{text}' is not a date as 2027-01-31, and '{_rule.Field}' holds dates.");
        }

        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) ? number
            : throw new QualityException($"'{text}' is not a number, and '{_rule.Field}' is compared with one.");
    }

    /// <summary>A stored value as one of four kinds: a number, a moment, a text or a yes.</summary>
    public static object? Plain(object? value) => value switch
    {
        null or DBNull => null,
        bool => value,
        float f => Decimal(f),
        double d => Decimal(d),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        DateTimeOffset at => at.UtcDateTime,
        DateTime at => at,
        DateOnly day => day.ToDateTime(TimeOnly.MinValue),
        TimeOnly or TimeSpan => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static object Decimal(double value) =>
        double.IsFinite(value) && Math.Abs(value) < 7.9e27 ? Convert.ToDecimal(value) : value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A value as it is written in a finding, and as two values are the same.</summary>
    public static string? Said(object? plain) => plain switch
    {
        null => null,
        decimal number => number.ToString("0.############", CultureInfo.InvariantCulture),
        DateTime at => at.TimeOfDay == TimeSpan.Zero ? at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        _ => Convert.ToString(plain, CultureInfo.InvariantCulture)!.Trim(),
    };

    private static IComparable Comparable(object plain) =>
        plain is string text && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) ? number : (IComparable)plain;

    private static int Compare(IComparable a, IComparable b) =>
        a.GetType() == b.GetType() ? a is string s ? string.Compare(s, (string)b, StringComparison.Ordinal) : a.CompareTo(b)
            : string.Compare(Said(a), Said(b), StringComparison.Ordinal);
}

/// <summary>A rule, or a check, cannot be done: said to whoever wrote it.</summary>
internal sealed class QualityException : Runs.RunException
{
    /// <summary>Which setting of the rule it is about, by its name in the document; null where it is about none.</summary>
    public string? At { get; init; }

    public QualityException()
    {
    }

    public QualityException(string message)
        : base(message)
    {
    }

    public QualityException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
