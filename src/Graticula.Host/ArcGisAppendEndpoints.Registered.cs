using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// The append of a file into a registered layer — ADR-310, the half of ADR-105 that said <i>hosted only</i>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Through <c>applyEdits</c>, not through the importer.</b> The importer writes the datastore's own tables, with the
/// columns and the geometry column it made; a registered table is somebody else's, with whatever columns, key and
/// geometry column its owner gave it, in an engine this server may not even share with the datastore. What every engine
/// already has is the layer's edit writer, so the file's features become the <c>adds</c> of one batch and go through
/// <see cref="Program.PrepareEditAsync"/> — the privileges, the capability ceiling, the domains, editor tracking, the edit
/// ceiling — and the layer's writer, and the batch is all or nothing as an <c>applyEdits</c> with
/// <c>rollbackOnFailure</c> is.
/// </para>
/// <para>
/// <b>What follows from that is what is refused.</b> <c>truncateExisting</c> is not offered on a registered layer (the
/// table is the database owner's to empty); <c>upsert</c> is, since 2026-12-10 (D-465), its matches found through the
/// layer's own query and written as the updates of the same batch; a layer
/// over a file or a source that is read only is refused by the writer's own refusal; and a file with more features than
/// the service accepts in one edit is refused rather than cut, as an <c>applyEdits</c> is.
/// </para>
/// </remarks>
internal static partial class ArcGisAppendEndpoints
{
    private static async Task<Written?> AppendRegisteredAsync(
        HttpContext context, Target target, ImportedDataset dataset, ServiceContexts contexts, LayerConnections connections,
        IAuditLog audit, CancellationToken cancellation, Upsert? upsert = null)
    {
        PublishedLayer layer = target.Layer;
        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        if (described.Writable == false)
        {
            await RefuseAsync(context, 400,
                $"'{layer.Definition.Name}' is a registered layer whose source this server only reads, so nothing can be appended "
                + "to it. Nothing was written.").ConfigureAwait(false);
            return null;
        }

        // Which of the file's columns go into which of the layer's, by name unless fieldMappings says otherwise; the
        // identity column and the ones this server fills in (editor tracking, GlobalID) are never the file's to write.
        Dictionary<string, FieldDescription> fields = new(StringComparer.OrdinalIgnoreCase);
        string? globalId = GlobalIds.FieldOf(described.Fields);

        foreach (FieldDescription field in described.Fields)
        {
            if (!field.Maintained
                && !string.Equals(field.Name, layer.Definition.IntegerIdentityColumn, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(field.Name, globalId, StringComparison.OrdinalIgnoreCase))
            {
                fields[field.Name] = field;
            }
        }

        List<(string Source, string Target)> columns = [];

        foreach (InferredColumn column in dataset.Columns)
        {
            string? name = target.Mappings is not null && target.Mappings.TryGetValue(column.Name, out string? mapped)
                ? mapped
                : fields.ContainsKey(column.Name) ? column.Name
                : fields.ContainsKey(PostGisImporter.ColumnNameFor(column.Name)) ? PostGisImporter.ColumnNameFor(column.Name)
                : null;

            if (name is not null && fields.TryGetValue(name, out FieldDescription field)
                && (target.Only is null || target.Only.Contains(field.Name, StringComparer.OrdinalIgnoreCase)))
            {
                columns.Add((column.Name, field.Name));
            }
        }

        // D-465: an upsert finds the features its keys match through the layer's own query, and they become updates.
        IReadOnlyDictionary<string, string>? matched = null;
        string? keyColumn = null;

        if (upsert is not null)
        {
            if (await UpsertMatchesAsync(context, layer, described, dataset, columns, upsert, connections, cancellation)
                    .ConfigureAwait(false) is not { } found)
            {
                return null;
            }

            (matched, keyColumn) = found;
        }

        List<ImportedFeature> added = [];
        List<(ImportedFeature Feature, string ObjectId)> updated = [];

        foreach (ImportedFeature feature in dataset.Features)
        {
            if (matched is not null && keyColumn is not null && KeyOf(feature, keyColumn) is { } key
                && matched.TryGetValue(key, out string? objectId))
            {
                if (!upsert!.SkipUpdates)
                {
                    updated.Add((feature, objectId));
                }
            }
            else if (upsert is not { SkipInserts: true })
            {
                added.Add(feature);
            }
        }

        string? adds = added.Count == 0 && upsert is not null ? null : EditsJson(added.Select(f => (f, (string?)null)), columns, dataset.Srid, layer, geometry: true);
        string? updates = updated.Count == 0 ? null
            : EditsJson(updated.Select(u => (u.Feature, (string?)u.ObjectId)), columns, dataset.Srid, layer, geometry: upsert!.UpdateGeometry);

        if (adds is null && updates is null)
        {
            return new Written(layer, 0);
        }

        if (await Program.PrepareEditAsync(context, layer, adds, updates, null, rollbackOnFailure: true, contexts, cancellation)
                .ConfigureAwait(false) is not { } prepared)
        {
            return null;
        }

        if (!await Program.RoutesFollowAsync(context, layer, prepared.Batch, cancellation).ConfigureAwait(false))
        {
            return null;
        }

        EditOutcome outcome = await connections
            .WriterFor(layer, prepared.Description.Fields, prepared.Description.Tracking, prepared.Description.Subtypes)
            .ApplyAsync(prepared.Batch, cancellation)
            .ConfigureAwait(false);

        await Program.AuditEditsAsync(context, audit, layer.Definition.Name, prepared.Parsed, outcome, cancellation)
            .ConfigureAwait(false);

        if (outcome.RolledBack || !outcome.AllSucceeded)
        {
            string why = outcome.Adds.Concat(outcome.Updates).Where(r => !r.Succeeded).Select(r => r.Error)
                .FirstOrDefault(e => e is { Length: > 0 }) ?? "The features were not written.";
            int row = outcome.Adds.ToList().FindIndex(r => !r.Succeeded) + 1;
            string which = row > 0 ? $"added feature {row} of the file" : "an update of a matched feature";

            await RefuseAsync(context, 400,
                $"'{layer.Definition.Name}' was not changed: {which} was refused — {why}")
                .ConfigureAwait(false);
            return null;
        }

        return new Written(layer, outcome.Adds.Count + outcome.Updates.Count);
    }

    /// <summary>A file row's key, as text, or null when it has none.</summary>
    private static string? KeyOf(ImportedFeature feature, string column) =>
        feature.Values.TryGetValue(column, out JsonElement value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text.Trim() : null,
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    /// <summary>The file rows as applyEdits features — with the object id of the feature each updates, when it does.</summary>
    private static string EditsJson(
        IEnumerable<(ImportedFeature Feature, string? ObjectId)> rows, List<(string Source, string Target)> columns, int srid,
        PublishedLayer layer, bool geometry)
    {
        using MemoryStream body = new();

        using (Utf8JsonWriter json = new(body))
        {
            json.WriteStartArray();

            foreach ((ImportedFeature feature, string? objectId) in rows)
            {
                json.WriteStartObject();
                json.WriteStartObject("attributes");

                if (objectId is not null)
                {
                    json.WriteNumber(layer.Definition.IntegerIdentityColumn!, long.Parse(objectId, System.Globalization.CultureInfo.InvariantCulture));
                }

                foreach ((string source, string name) in columns)
                {
                    if (feature.Values.TryGetValue(source, out JsonElement value))
                    {
                        json.WritePropertyName(name);
                        value.WriteTo(json);
                    }
                }

                json.WriteEndObject();

                if (geometry && feature.Geometry is { } shape)
                {
                    json.WritePropertyName("geometry");
                    ArcGisGeometryWriter.Write(json, shape, srid);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    /// <summary>How many keys one lookup asks for, so the clause stays well inside <see cref="WhereClause.MaximumLength"/>.</summary>
    private const int KeysPerLookup = 100;

    /// <summary>
    /// The features of a registered layer the file's keys match, key to object id, and the file column the key is read
    /// from — or null with the refusal written. ADR-116's rules: a key twice in the file, or held by more than one feature,
    /// is refused and nothing is written; a row with no key, or a key nothing holds, is added.
    /// </summary>
    /// <remarks>
    /// <b>Through the layer's own query</b> (<see cref="LayerConnections.SourceFor"/>), with the keys as an <c>IN</c> list the
    /// where clause parser rebuilds — so every engine a registered layer can be in finds them in its own dialect, and no
    /// key reaches SQL as text. Matched on a whole-number or text field the file writes; a GlobalID is not matched here,
    /// since the file's GlobalID is never written to a registered layer and whose an unmatched row's should be is not
    /// settled (D-465).
    /// </remarks>
    private static async Task<(IReadOnlyDictionary<string, string> Matched, string KeyColumn)?> UpsertMatchesAsync(
        HttpContext context, PublishedLayer layer, LayerDescription described, ImportedDataset dataset,
        List<(string Source, string Target)> columns, Upsert upsert, LayerConnections connections, CancellationToken cancellation)
    {
        string name = layer.Definition.Name;

        if (layer.Definition.IntegerIdentityColumn is null)
        {
            await RefuseAsync(context, 400,
                $"'{name}' has no object id column, so a matched feature cannot be updated: 'upsert' is not offered on it. "
                + "Nothing was written.").ConfigureAwait(false);
            return null;
        }

        FieldDescription? field = described.Fields.Where(f => string.Equals(f.Name, upsert.MatchOn, StringComparison.OrdinalIgnoreCase))
            .Select(f => (FieldDescription?)f).FirstOrDefault();

        if (field is not { } key || key.Type is not (FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Text))
        {
            await RefuseAsync(context, 400,
                $"'upsertMatchingField' {upsert.MatchOn} is not a whole-number or text field of '{name}': a registered layer is "
                + "matched on one of those. Nothing was written.").ConfigureAwait(false);
            return null;
        }

        if (columns.FirstOrDefault(c => string.Equals(c.Target, key.Name, StringComparison.OrdinalIgnoreCase)) is not { Source: { } source })
        {
            await RefuseAsync(context, 400,
                $"The file has no column for '{key.Name}', the field the upsert matches on. Nothing was written.").ConfigureAwait(false);
            return null;
        }

        HashSet<string> keys = new(StringComparer.Ordinal);

        foreach (ImportedFeature feature in dataset.Features)
        {
            if (KeyOf(feature, source) is { } value && !keys.Add(value))
            {
                await RefuseAsync(context, 400,
                    $"'{value}' is in the file's {source} column more than once, so which row updates its feature is not "
                    + "known. Nothing was written.").ConfigureAwait(false);
                return null;
            }
        }

        bool numeric = key.Type is not FieldType.Text;
        Dictionary<string, string> matched = new(StringComparer.Ordinal);
        IFeatureSource reader = connections.SourceFor(layer);
        string[] names = [.. described.Fields.Select(f => f.Name)];
        Dictionary<string, FieldType> types = described.Fields.ToDictionary(f => f.Name, f => f.Type, StringComparer.OrdinalIgnoreCase);

        foreach (string[] chunk in keys.Where(k => !numeric || long.TryParse(k, out _)).Chunk(KeysPerLookup))
        {
            string list = string.Join(", ", chunk.Select(k => numeric ? k : "'" + k.Replace("'", "''", StringComparison.Ordinal) + "'"));

            if (!WhereClause.TryParse($"{key.Name} IN ({list})", names, Graticula.Catalog.LayerDefinition.Quote, out ParsedWhere where, out string? bad, types))
            {
                await RefuseAsync(context, 400, $"The file's keys could not be looked up in '{name}': {bad} Nothing was written.")
                    .ConfigureAwait(false);
                return null;
            }

            FeatureQuery query = new(chunk.Length + 1, fields: [key.Name], includeGeometry: false, where: where);

            await foreach (Feature feature in reader.ReadAsync(query, cancellation).ConfigureAwait(false))
            {
                string held = Convert.ToString(feature[key.Name], System.Globalization.CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;

                if (!matched.TryAdd(held, feature.Id))
                {
                    await RefuseAsync(context, 400,
                        $"'{held}' is held by more than one feature of '{name}' in {key.Name}, so which one it updates is not "
                        + "known. Nothing was written.").ConfigureAwait(false);
                    return null;
                }
            }
        }

        return (matched, source);
    }
}
