using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Graticula.Catalog;
using Graticula.Features;

namespace Graticula.Host.Streams;

/// <summary>
/// Computes a value from one observation in memory — ADR-381 §5.4: the grammar a feature layer's where clause and calculate have
/// (ADR-083), without a database to run it in.
/// </summary>
/// <remarks>
/// As SQL does it: anything with a null in it is null, whole numbers divide into whole numbers, and what cannot be computed — a
/// division by zero, the logarithm of a negative — is null rather than the end of the batch.
/// </remarks>
internal static class StreamExpression
{
    /// <summary>Reads an expression over a stream's fields.</summary>
    /// <param name="text">The expression: <c>speed * 1.852</c>, <c>UPPER(name)</c>, <c>CASE WHEN … END</c>, a number or quoted text.</param>
    /// <param name="definition">The stream.</param>
    /// <param name="expression">What was read.</param>
    /// <returns>Why it cannot be read, or null.</returns>
    public static string? Read(string? text, StreamDefinition definition, out ScalarExpression? expression)
    {
        expression = null;
        string written = (text ?? string.Empty).Trim();

        if (written.Length == 0)
        {
            return "An expression is empty.";
        }

        if (long.TryParse(written, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
        {
            expression = new ScalarExpression.Constant(whole);
            return null;
        }

        if (double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) && double.IsFinite(real))
        {
            expression = new ScalarExpression.Constant(real);
            return null;
        }

        if (written.Length >= 2 && written[0] == '\'' && written[^1] == '\''
            && !written[1..^1].Replace("''", string.Empty, StringComparison.Ordinal).Contains('\'', StringComparison.Ordinal))
        {
            expression = new ScalarExpression.Constant(written[1..^1].Replace("''", "'", StringComparison.Ordinal));
            return null;
        }

        IReadOnlyDictionary<string, FieldType> types = definition.ParserTypes();

        // The where grammar has every expression in it, so an expression is the operand of a test that every value passes.
        if (!WhereClause.TryParse($"({written}) IS NOT NULL", types.Keys.ToList(), LayerDefinition.Quote, out ParsedWhere parsed, out string? error, types))
        {
            return $"'{written}' cannot be read: {OfStream(error ?? string.Empty, definition)}";
        }

        expression = parsed.Predicate switch
        {
            AttributePredicate.IsNull { Negated: true } column => new ScalarExpression.ColumnValue(column.Column, KindOf(types, column.Column)),
            AttributePredicate.ExpressionIsNull { Negated: true } computed => computed.Operand,
            _ => null,
        };

        return expression is null ? $"'{written}' is a condition, not a value." : null;
    }

    /// <summary>The where grammar's refusal said of a stream: it speaks of a layer and its document, and a stream has neither.</summary>
    public static string OfStream(string error, StreamDefinition definition)
    {
        const string Layer = " is not a field of this layer.";
        int at = error.IndexOf(Layer, StringComparison.Ordinal);
        return at < 0 ? error : $"{error[..at]} is not a field of this stream. Its fields are: {string.Join(", ", definition.Fields.Select(f => f.Name))}.";
    }

    private static ExpressionKind KindOf(IReadOnlyDictionary<string, FieldType> types, string column) =>
        types.GetValueOrDefault(column, FieldType.Text) switch
        {
            FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger => ExpressionKind.Integer,
            FieldType.Single or FieldType.Double => ExpressionKind.Real,
            FieldType.Date => ExpressionKind.Date,
            _ => ExpressionKind.Text,
        };

    /// <summary>The value an expression has for one observation.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="feature">The observation.</param>
    /// <returns>A <see cref="long"/>, <see cref="double"/>, <see cref="string"/>, <see cref="bool"/>, <see cref="DateTimeOffset"/> or null.</returns>
    public static object? Value(ScalarExpression expression, StreamFeature feature)
    {
        object? value = Compute(expression, feature);
        return value is double number && !double.IsFinite(number) ? null : value;
    }

    private static object? Compute(ScalarExpression expression, StreamFeature feature)
    {
        switch (expression)
        {
            case ScalarExpression.ColumnValue column:
                object? held = StreamWhere.Value(feature, column.Column);
                return column.ColumnKind == ExpressionKind.Date && held is long milliseconds ? Moment(milliseconds) : held;

            case ScalarExpression.Constant constant:
                return constant.Value is int small ? (long)small : constant.Value is decimal exact ? (double)exact : constant.Value;

            case ScalarExpression.Arithmetic sum:
                return Arithmetic(sum, Value(sum.Left, feature), Value(sum.Right, feature));

            case ScalarExpression.DaysBetween days:
                return Date(Value(days.Later, feature)) is { } later && Date(Value(days.Earlier, feature)) is { } earlier
                    ? (later - earlier).TotalDays : null;

            case ScalarExpression.Choice choice:
                foreach (ScalarExpression.CaseBranch branch in choice.Branches)
                {
                    if (StreamWhere.Holds(branch.When, feature))
                    {
                        return Value(branch.Then, feature);
                    }
                }

                return choice.Else is null ? null : Value(choice.Else, feature);

            case ScalarExpression.Negated negated:
                return Value(negated.Operand, feature) switch { long l => -l, double d => -d, _ => null };

            case ScalarExpression.FunctionCall call:
                return Call(call.Function, [.. call.Arguments.Select(a => Value(a, feature))]);

            case ScalarExpression.Cast cast:
                return Cast(Value(cast.Operand, feature), cast.Target, cast.Length);

            case ScalarExpression.Extract extract:
                return Date(Value(extract.Operand, feature)) is not { } when ? null : extract.Part switch
                {
                    DatePart.Year => (long)when.Year,
                    DatePart.Month => (long)when.Month,
                    DatePart.Day => (long)when.Day,
                    DatePart.Hour => (long)when.Hour,
                    DatePart.Minute => (long)when.Minute,
                    _ => when.Second + (when.Millisecond / 1000.0),
                };

            case ScalarExpression.Trim trim:
                return Text(Value(trim.Operand, feature)) is not { } words ? null : trim.Side switch
                {
                    TrimSide.Leading => words.TrimStart(' '),
                    TrimSide.Trailing => words.TrimEnd(' '),
                    _ => words.Trim(' '),
                };

            default:
                return null;
        }
    }

    private static object? Arithmetic(ScalarExpression.Arithmetic sum, object? left, object? right)
    {
        // A date and a number of days, as the grammar allows.
        if (Date(left) is { } from && left is DateTimeOffset && Number(right) is { } days && right is not DateTimeOffset)
        {
            return Math.Abs(days) > 3_000_000 ? null : sum.Operator switch
            {
                ArithmeticOperator.Add => from.AddDays(days),
                ArithmeticOperator.Subtract => from.AddDays(-days),
                _ => null,
            };
        }

        if (sum.Integral && left is long a && right is long b)
        {
            try
            {
                return sum.Operator switch
                {
                    ArithmeticOperator.Add => checked(a + b),
                    ArithmeticOperator.Subtract => checked(a - b),
                    ArithmeticOperator.Multiply => checked(a * b),
                    _ => b == 0 ? null : checked(a / b),
                };
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        return Number(left) is not { } x || Number(right) is not { } y ? null : sum.Operator switch
        {
            ArithmeticOperator.Add => x + y,
            ArithmeticOperator.Subtract => x - y,
            ArithmeticOperator.Multiply => x * y,
            _ => y == 0 ? null : x / y,
        };
    }

    private static object? Call(ScalarFunction function, object?[] given)
    {
        switch (function)
        {
            case ScalarFunction.Coalesce:
                return given.FirstOrDefault(v => v is not null);
            case ScalarFunction.NullIf:
                return StreamWhere.Compare(given[0], given[1], false) == 0 ? null : given[0];
            case ScalarFunction.Concat:
                return given.Any(v => v is null) ? null : string.Concat(given.Select(Text));
        }

        if (given.Any(v => v is null))
        {
            return null;
        }

        switch (function)
        {
            case ScalarFunction.CharLength:
                return (long)Text(given[0])!.Length;
            case ScalarFunction.Position:
                return (long)Text(given[1])!.IndexOf(Text(given[0])!, StringComparison.Ordinal) + 1;
            case ScalarFunction.Upper:
                return Text(given[0])!.ToUpperInvariant();
            case ScalarFunction.Lower:
                return Text(given[0])!.ToLowerInvariant();
            case ScalarFunction.Substring:
                return Substring(Text(given[0])!, Number(given[1]), given.Length > 2 ? Number(given[2]) : null);
        }

        if (given[0] is long whole)
        {
            switch (function)
            {
                case ScalarFunction.Abs:
                    return whole == long.MinValue ? null : Math.Abs(whole);
                case ScalarFunction.Ceiling or ScalarFunction.Floor:
                    return whole;
                case ScalarFunction.Mod when given[1] is long by:
                    return by is 0 or -1 ? by == 0 ? null : 0L : whole % by;
            }
        }

        if (Number(given[0]) is not { } n)
        {
            return null;
        }

        double second = given.Length > 1 ? Number(given[1]) ?? 0 : 0;

        return function switch
        {
            ScalarFunction.Abs => Math.Abs(n),
            ScalarFunction.Ceiling => Math.Ceiling(n),
            ScalarFunction.Floor => Math.Floor(n),
            ScalarFunction.Cos => Math.Cos(n),
            ScalarFunction.Sin => Math.Sin(n),
            ScalarFunction.Tan => Math.Tan(n),
            ScalarFunction.Log => n > 0 ? Math.Log(n) : null,
            ScalarFunction.Log10 => n > 0 ? Math.Log10(n) : null,
            ScalarFunction.Power => Math.Pow(n, second),
            ScalarFunction.Round => Places(n, second, v => Math.Round(v, MidpointRounding.AwayFromZero)),
            ScalarFunction.Truncate => Places(n, second, Math.Truncate),
            ScalarFunction.Mod => second == 0 ? null : n % second,
            _ => null,
        };
    }

    /// <summary>To so many places. In decimal where it fits, so 2.675 rounds as it is written.</summary>
    private static double Places(double value, double places, Func<decimal, decimal> to)
    {
        int digits = (int)Math.Clamp(places, -15, 15);

        try
        {
            decimal scale = 1;

            for (int i = 0; i < Math.Abs(digits); i++)
            {
                scale *= 10;
            }

            decimal exact = (decimal)value;
            return (double)(digits >= 0 ? to(exact * scale) / scale : to(exact / scale) * scale);
        }
        catch (OverflowException)
        {
            return value;
        }
    }

    private static string? Substring(string text, double? from, double? length)
    {
        if (from is not { } start)
        {
            return null;
        }

        // SQL counts from one, and a start before the first character uses up the length.
        double end = length is { } many ? start + Math.Max(0, many) : text.Length + 1;
        int first = (int)Math.Clamp(start, 1, text.Length + 1);
        int last = (int)Math.Clamp(end, first, text.Length + 1);
        return text[(first - 1)..(last - 1)];
    }

    private static object? Cast(object? value, CastTarget target, int? length)
    {
        if (value is null)
        {
            return null;
        }

        switch (target)
        {
            case CastTarget.Text:
                string text = Text(value)!;
                return length is { } most && text.Length > most ? text[..most] : text;
            case CastTarget.Date:
                return Date(value);
            case CastTarget.Double or CastTarget.Real:
                return Parsed(value);
            default:
                return Parsed(value) is { } number && Math.Abs(number) < 9.2e18 ? (long)Math.Round(number, MidpointRounding.AwayFromZero) : null;
        }
    }

    private static double? Parsed(object value) =>
        value is string text
            ? double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : null
            : Number(value);

    private static double? Number(object? value) => value switch { long l => l, double d => d, int i => i, bool b => b ? 1 : 0, _ => null };

    /// <summary>A value as text: a number as it is written, a date as ISO 8601.</summary>
    public static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        DateTimeOffset at => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static DateTimeOffset? Date(object? value) => value switch
    {
        DateTimeOffset at => at,
        long milliseconds => Moment(milliseconds),
        string text when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset read) => read,
        _ => null,
    };

    /// <summary>Epoch milliseconds as a date, or null when no date has them.</summary>
    public static DateTimeOffset? Moment(long milliseconds) =>
        milliseconds < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? null : DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    /// <summary>A computed value as a field keeps it, or null when it is not one the field can hold.</summary>
    /// <param name="value">The value.</param>
    /// <param name="field">The field.</param>
    /// <returns>The value as an observation carries it.</returns>
    public static object? AsField(object? value, StreamField field)
    {
        if (value is null)
        {
            return null;
        }

        switch (field.Type)
        {
            case "esriFieldTypeInteger" or "esriFieldTypeSmallInteger":
                bool small = field.Type == "esriFieldTypeSmallInteger";

                if (Parsed(value) is not { } whole)
                {
                    return null;
                }

                double rounded = Math.Round(whole, MidpointRounding.AwayFromZero);
                return rounded >= (small ? short.MinValue : int.MinValue) && rounded <= (small ? short.MaxValue : int.MaxValue) ? (long)rounded : null;
            case "esriFieldTypeDouble" or "esriFieldTypeSingle":
                return Parsed(value) is { } number && double.IsFinite(number) ? number : null;
            case "esriFieldTypeDate":
                return Date(value)?.ToUnixTimeMilliseconds();
            case "esriFieldTypeGUID":
                return Guid.TryParse(Text(value)!.Trim('{', '}'), out Guid id) ? "{" + id.ToString("D").ToUpperInvariant() + "}" : null;
            default:
                string text = Text(value)!;
                return text.Length > 256 ? text[..256] : text;
        }
    }

    /// <summary>The field type an expression's values are kept in when its field is made for it.</summary>
    /// <param name="expression">The expression.</param>
    /// <returns>An Esri field type.</returns>
    public static string FieldTypeOf(ScalarExpression expression) => expression.Kind switch
    {
        ExpressionKind.Integer or ExpressionKind.Real => "esriFieldTypeDouble",
        ExpressionKind.Date => "esriFieldTypeDate",
        _ => "esriFieldTypeString",
    };
}
