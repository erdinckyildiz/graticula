using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>The names of a parcel fabric's fields, as ArcGIS's public schema has them.</summary>
public static class ParcelField
{
#pragma warning disable CS1591 // each is the name it holds
    public const string Name = "Name";
    public const string CreatedByRecord = "CreatedByRecord";
    public const string RetiredByRecord = "RetiredByRecord";
    public const string StatedArea = "StatedArea";
    public const string StatedAreaUnit = "StatedAreaUnit";
    public const string CalculatedArea = "CalculatedArea";
    public const string MiscloseRatio = "MiscloseRatio";
    public const string MiscloseDistance = "MiscloseDistance";
    public const string IsSeed = "IsSeed";
    public const string FloorOrder = "FloorOrder";
    public const string ParentLineId = "ParentLineID";
    public const string Direction = "Direction";
    public const string Distance = "Distance";
    public const string Radius = "Radius";
    public const string ArcLength = "ArcLength";
    public const string Radius2 = "Radius2";
    public const string CogoType = "COGOType";
    public const string IsCogoGround = "IsCOGOGround";
    public const string Rotation = "Rotation";
    public const string Scale = "Scale";
    public const string DirectionAccuracy = "DirectionAccuracy";
    public const string DistanceAccuracy = "DistanceAccuracy";
    public const string LabelPosition = "LabelPosition";
    public const string IsFixed = "IsFixed";
    public const string AdjustmentConstraint = "AdjustmentConstraint";
    public const string Preserve = "Preserve";
    public const string X = "X";
    public const string Y = "Y";
    public const string Z = "Z";
    public const string XyAccuracy = "XYAccuracy";
    public const string XyUncertainty = "XYUncertainty";
    public const string EllipseMajor = "EllipseMajor";
    public const string EllipseMinor = "EllipseMinor";
    public const string EllipseDirection = "EllipseDirection";
    public const string ParcelCount = "ParcelCount";
    public const string RetiredParcelCount = "RetiredParcelCount";
    public const string CogoAccuracy = "COGOAccuracy";
    public const string IsRetired = "IsRetired";
#pragma warning restore CS1591
}

/// <summary>One feature of a fabric, as it was read and as an operation leaves it.</summary>
public sealed class ParcelRow
{
    private readonly Dictionary<string, object?> _values;
    private readonly HashSet<string> _written = new(StringComparer.OrdinalIgnoreCase);
    private Geometry? _shape;

    /// <summary>A feature.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="objectId">Its object id; 0 for one that is not written yet.</param>
    /// <param name="id">Its global id.</param>
    /// <param name="shape">Its shape.</param>
    /// <param name="values">Its values by field.</param>
    public ParcelRow(int layerId, long objectId, Guid id, Geometry? shape, IEnumerable<KeyValuePair<string, object?>> values)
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

    /// <summary>Whether it is there now: not taken away and not retired by a record.</summary>
    public bool IsCurrent => !IsGone && IdIn(ParcelField.RetiredByRecord) is null;

    /// <summary>Whether it is the seed of a parcel and not a parcel yet.</summary>
    public bool IsSeed => Yes(ParcelField.IsSeed);
}

/// <summary>The part of a fabric an operation works on: the features read, and what becomes of them.</summary>
/// <param name="definition">The fabric.</param>
public sealed class ParcelSheet(ParcelDefinition definition)
{
    private readonly Dictionary<int, Dictionary<Guid, ParcelRow>> _rows = [];

    /// <summary>The fabric.</summary>
    public ParcelDefinition Definition => definition;

    /// <summary>Every feature, those taken away too.</summary>
    public IEnumerable<ParcelRow> All => _rows.OrderBy(l => l.Key).SelectMany(l => l.Value.Values);

    /// <summary>Puts a feature that was read.</summary>
    /// <param name="row">It.</param>
    /// <returns>It, or the one that was there already.</returns>
    public ParcelRow Put(ParcelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!_rows.TryGetValue(row.LayerId, out Dictionary<Guid, ParcelRow>? there))
        {
            _rows[row.LayerId] = there = [];
        }

        return there.TryAdd(row.Id, row) ? row : there[row.Id];
    }

    /// <summary>The features of a layer that were not taken away.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>Them.</returns>
    public IEnumerable<ParcelRow> Of(int layerId) =>
        _rows.TryGetValue(layerId, out Dictionary<Guid, ParcelRow>? there) ? there.Values.Where(r => !r.IsGone) : [];

    /// <summary>A feature by its global id.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="id">Its id.</param>
    /// <returns>It, or null.</returns>
    public ParcelRow? Find(int layerId, Guid id) =>
        _rows.TryGetValue(layerId, out Dictionary<Guid, ParcelRow>? there) && there.TryGetValue(id, out ParcelRow? row) && !row.IsGone ? row : null;

    /// <summary>Makes a feature.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="shape">Its shape.</param>
    /// <param name="values">Its values.</param>
    /// <returns>It.</returns>
    public ParcelRow Add(int layerId, Geometry? shape, IEnumerable<KeyValuePair<string, object?>>? values = null)
    {
        ParcelRow row = new(layerId, 0, Guid.NewGuid(), shape, values ?? []);
        return Put(row);
    }

    /// <summary>Takes a feature away.</summary>
    /// <param name="row">It.</param>
    public static void Remove(ParcelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.IsGone = true;
    }
}

/// <summary>An operation that cannot be done, in words for the one who asked.</summary>
/// <param name="message">Why.</param>
public sealed class ParcelException(string message) : Exception(message);
