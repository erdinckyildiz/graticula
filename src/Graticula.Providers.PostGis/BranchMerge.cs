using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Providers.PostGis;

/// <summary>What a version's reconcile found in one layer.</summary>
/// <param name="LayerIndex">The layer.</param>
/// <param name="Conflicts">The features both sides had changed.</param>
public sealed record BranchReconciled(int LayerIndex, IReadOnlyList<BranchConflict> Conflicts);

/// <summary>One feature changed both in a version and in the default version since they last agreed.</summary>
/// <param name="ObjectId">The feature.</param>
/// <param name="Kind"><c>updateUpdate</c>, <c>updateDelete</c> or <c>deleteUpdate</c>: the version's change, then the default's.</param>
/// <param name="ByAttribute">Whether it was looked for attribute by attribute.</param>
/// <param name="Inspected">Whether somebody marked it looked at.</param>
/// <param name="Note">What they wrote.</param>
public sealed record BranchConflict(long ObjectId, string Kind, bool ByAttribute, bool Inspected, string Note);

/// <summary>What was changed in one layer.</summary>
/// <param name="LayerIndex">The layer.</param>
/// <param name="Inserts">Features added.</param>
/// <param name="Updates">Features changed.</param>
/// <param name="Deletes">Features removed.</param>
public sealed record BranchDifferences(
    int LayerIndex, IReadOnlyList<long> Inserts, IReadOnlyList<long> Updates, IReadOnlyList<long> Deletes);

/// <summary>One layer of a branch-versioned service.</summary>
/// <param name="Index">Its index in the service.</param>
/// <param name="Table">The default version's table.</param>
public sealed record BranchLayer(int Index, Graticula.Catalog.LayerDefinition Table);

/// <summary>The moments a version stands on.</summary>
/// <param name="Common">The moment of the default version it is read over.</param>
/// <param name="Previous">The one before the last reconcile, which its conflicts are read against.</param>
public sealed record BranchMoments(DateTimeOffset Common, DateTimeOffset? Previous);

/// <summary>Who posts a version, and which of its rows.</summary>
/// <param name="Editor">The account, which the default version's history names.</param>
/// <param name="Rows">The features, by layer index; null for all of them.</param>
public sealed record BranchPost(string Editor, IReadOnlyDictionary<int, IReadOnlyList<long>>? Rows);

/// <summary>A version operation that cannot be done as things stand, in words the caller can act on.</summary>
public sealed class BranchVersionException : Exception
{
    /// <summary>Creates one.</summary>
    public BranchVersionException()
    {
    }

    /// <summary>Creates one that says why.</summary>
    /// <param name="message">Why.</param>
    public BranchVersionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates one that says why, over another.</summary>
    /// <param name="message">Why.</param>
    /// <param name="innerException">What it wraps.</param>
    public BranchVersionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A feature as a companion keeps it: its attributes as one document, and its shape as PostGIS prints it.</summary>
/// <param name="Attributes">The document.</param>
/// <param name="Shape">The shape, or null.</param>
public sealed record BranchRow(string Attributes, string? Shape);

/// <summary>What becomes of a feature that both a version and the default changed — ADR-369 §5.4.</summary>
/// <param name="Conflict">The conflict's kind, or null when there is none.</param>
/// <param name="ByAttribute">Whether it was looked for by attribute.</param>
/// <param name="Row">The version's row after the merge, or null to leave the version's as it is.</param>
/// <param name="Nothing">Whether the version no longer differs from the default, so there is nothing to keep.</param>
public sealed record BranchMerge(string? Conflict, bool ByAttribute, BranchRow? Row, bool Nothing)
{
    private const string ShapeName = "\0shape";

    /// <summary>Merges the two sides of one feature. A conflict is settled for the version, as ArcGIS settles it.</summary>
    /// <param name="mine">The version's, or null when it deleted the feature.</param>
    /// <param name="was">What both started from, or null when it is not known.</param>
    /// <param name="theirs">The default's, or null when it deleted the feature.</param>
    /// <param name="byAttribute">Whether changes conflict only on the same attribute.</param>
    /// <param name="stamps">Columns this server writes itself, whose difference is not an edit.</param>
    /// <returns>What to do.</returns>
    public static BranchMerge Of(BranchRow? mine, BranchRow? was, BranchRow? theirs, bool byAttribute, IReadOnlyList<string> stamps)
    {
        ArgumentNullException.ThrowIfNull(stamps);

        if (mine is null)
        {
            // Both deleted it: agreed. The default changed what the version deleted: the version's deletion stands, marked.
            return theirs is null ? new(null, false, null, true)
                : was is not null && Changed(was, theirs, stamps).Count == 0 ? new(null, false, null, false)
                : new("deleteUpdate", byAttribute, null, false);
        }

        if (theirs is null)
        {
            return new("updateDelete", byAttribute, null, false);
        }

        if (was is null)
        {
            return new("updateUpdate", byAttribute, null, false);
        }

        HashSet<string> ours = Changed(was, mine, stamps), other = Changed(was, theirs, stamps);

        if (ours.Count == 0)
        {
            return new(null, false, null, true);
        }

        if (other.Count == 0)
        {
            return new(null, false, null, false);
        }

        // Two people who made the same change disagree about nothing.
        HashSet<string> apart = Changed(mine, theirs, stamps);

        if (apart.Count == 0)
        {
            return new(null, false, null, true);
        }

        if (!byAttribute)
        {
            return new("updateUpdate", false, null, false);
        }

        bool conflict = ours.Any(name => other.Contains(name) && apart.Contains(name));
        JsonObject into = JsonNode.Parse(theirs.Attributes)!.AsObject();
        JsonObject from = JsonNode.Parse(mine.Attributes)!.AsObject();

        foreach (string name in ours.Where(n => n != ShapeName).Concat(stamps))
        {
            if (from.TryGetPropertyValue(name, out JsonNode? value))
            {
                into[name] = value?.DeepClone();
            }
        }

        return new(conflict ? "updateUpdate" : null, true,
            new BranchRow(into.ToJsonString(), ours.Contains(ShapeName) ? mine.Shape : theirs.Shape), false);
    }

    /// <summary>The attributes two rows differ in, the shape among them.</summary>
    private static HashSet<string> Changed(BranchRow before, BranchRow after, IReadOnlyList<string> stamps)
    {
        using JsonDocument a = JsonDocument.Parse(before.Attributes), b = JsonDocument.Parse(after.Attributes);
        HashSet<string> names = new(StringComparer.Ordinal);

        static string? One(JsonDocument from, string name) =>
            from.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null;

        foreach (string name in a.RootElement.EnumerateObject().Select(p => p.Name).Union(b.RootElement.EnumerateObject().Select(p => p.Name)))
        {
            if (!stamps.Contains(name, StringComparer.Ordinal) && One(a, name) != One(b, name))
            {
                names.Add(name);
            }
        }

        if (before.Shape != after.Shape)
        {
            names.Add(ShapeName);
        }

        return names;
    }
}
