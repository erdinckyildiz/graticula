using System;
using System.Collections.Generic;
using System.Globalization;
using Graticula.Geometries;

namespace Graticula.Features;

/// <summary>One row of a layer, as it was read and as an operation leaves it.</summary>
public class SheetRow
{
    private readonly Dictionary<string, object?> _values;
    private readonly HashSet<string> _written = new(StringComparer.OrdinalIgnoreCase);
    private Geometry? _shape;

    /// <summary>A row.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="objectId">Its object id; 0 for one that is not written yet.</param>
    /// <param name="id">Its global id.</param>
    /// <param name="shape">Its shape.</param>
    /// <param name="values">Its values by field.</param>
    public SheetRow(int layerId, long objectId, Guid id, Geometry? shape, IEnumerable<KeyValuePair<string, object?>> values)
    {
        (LayerId, ObjectId, Id, _shape, Was) = (layerId, objectId, id, shape, shape);
        _values = new Dictionary<string, object?>(values, StringComparer.OrdinalIgnoreCase);
        Before = new Dictionary<string, object?>(_values, StringComparer.OrdinalIgnoreCase);
        IsNew = objectId == 0;
    }

    /// <summary>Its layer.</summary>
    public int LayerId { get; }

    /// <summary>Its object id.</summary>
    public long ObjectId { get; }

    /// <summary>Its global id.</summary>
    public Guid Id { get; }

    /// <summary>Whether an operation made it.</summary>
    public bool IsNew { get; }

    /// <summary>Whether an operation took it away.</summary>
    public bool IsGone { get; internal set; }

    /// <summary>Its shape.</summary>
    public Geometry? Shape
    {
        get => _shape;
        set => (_shape, Reshaped) = (value, true);
    }

    /// <summary>The shape it was read with.</summary>
    public Geometry? Was { get; }

    /// <summary>Whether its shape was written.</summary>
    public bool Reshaped { get; private set; }

    /// <summary>The values it was read with.</summary>
    public IReadOnlyDictionary<string, object?> Before { get; }

    /// <summary>Its values.</summary>
    public IReadOnlyDictionary<string, object?> Values => _values;

    /// <summary>The fields that were written.</summary>
    public IReadOnlyCollection<string> Written => _written;

    /// <summary>A field's value.</summary>
    /// <param name="field">The field.</param>
    /// <returns>It, or null when the feature has none.</returns>
    public object? this[string field]
    {
        get => _values.GetValueOrDefault(field);
        set
        {
            if (!Equals(_values.GetValueOrDefault(field), value) || IsNew)
            {
                _values[field] = value;
                _written.Add(field);
            }
        }
    }

    /// <summary>A field read as an id.</summary>
    /// <param name="field">The field.</param>
    /// <returns>It, or null when it is empty or no id. All zeros is empty too.</returns>
    public Guid? IdIn(string field) => this[field] switch
    {
        Guid id => id == Guid.Empty ? null : id,
        string s when Guid.TryParse(s, out Guid id) && id != Guid.Empty => id,
        _ => null,
    };

    /// <summary>A field read as a number.</summary>
    /// <param name="field">The field.</param>
    /// <returns>It, or null.</returns>
    public double? Number(string field) => this[field] switch
    {
        null or "" => null,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>Whether a yes-or-no field says yes.</summary>
    /// <param name="field">The field.</param>
    /// <returns>Whether it does.</returns>
    public bool Yes(string field) => Number(field) == 1;

    /// <summary>A field read as a moment.</summary>
    /// <param name="field">The field.</param>
    /// <returns>It in UTC, or null when it is empty or no date.</returns>
    public DateTimeOffset? Moment(string field) => this[field] switch
    {
        DateTimeOffset at => at.ToUniversalTime(),
        DateTime at => new DateTimeOffset(at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : DateTime.SpecifyKind(at, DateTimeKind.Utc)),
        DateOnly day => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at) => at,
        long ms => DateTimeOffset.FromUnixTimeMilliseconds(ms),
        _ => null,
    };

    /// <summary>A field read as text.</summary>
    /// <param name="field">The field.</param>
    /// <returns>It, or null when it is empty.</returns>
    public string? Text(string field) => this[field] switch
    {
        null or "" => null,
        Guid id => id.ToString("B").ToUpperInvariant(),
        var value => Convert.ToString(value, CultureInfo.InvariantCulture),
    };
}
