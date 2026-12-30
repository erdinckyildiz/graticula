using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog.Knowledge;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>The entities and relationships of graphs, in the platform store — ADR-388 §5.2, migration 173.</summary>
/// <remarks>
/// <b>A question is asked in a transaction that only reads</b>, with a time after which it is stopped, and only a few of them at once on
/// a node: a member writes it, and what it costs is not known before.
/// </remarks>
public sealed partial class PostgresKnowledgeStore : IKnowledgeStore
{
    private const int Together = 4;
    private const int LongestSeconds = 30;
    private const int MostLookedThrough = 300000;

    private const string EntityColumns = "e.id, e.type, e.properties::text, e.version, e.created_by, e.created_at, e.changed_by, e.changed_at";
    private const string RelationColumns = "r.id, r.type, r.origin_id, r.destination_id, r.properties::text, r.version, r.created_by, r.created_at, r.changed_by, r.changed_at";

    private static readonly SemaphoreSlim Asking = new(Together, Together);

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresKnowledgeStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    // ------------------------------------------------------------------ reading

    /// <inheritdoc/>
    public async Task<(IReadOnlyDictionary<string, long> Entities, IReadOnlyDictionary<string, long> Relations)> CountsAsync(string item, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            select false, type, count(*) from knowledge_entity where item_id = @item::uuid group by type
            union all select true, type, count(*) from knowledge_relation where item_id = @item::uuid group by type
            """);
        command.Parameters.AddWithValue("item", item);
        Dictionary<string, long> entities = [], relations = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            (reader.GetBoolean(0) ? relations : entities)[reader.GetString(1)] = reader.GetInt64(2);
        }

        return (entities, relations);
    }

    /// <inheritdoc/>
    public async Task<KnowledgeAnswer> AskAsync(string item, CypherQuery query, IReadOnlyDictionary<string, JsonNode?> given, int most, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(given);

        using NpgsqlCommand command = new();
        IReadOnlyList<string> names = CypherSql.Write(command, item, query, given, most);
        List<IReadOnlyList<JsonNode?>> rows = [];

        await ReadingAsync(async (connection, transaction) =>
        {
            command.Connection = connection;
            command.Transaction = transaction;
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            long read = 0;

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                JsonNode?[] row = new JsonNode?[names.Count];

                for (int i = 0; i < row.Length; i++)
                {
                    string? text = await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(i);
                    read += text?.Length ?? 0;
                    row[i] = text is null ? null : JsonNode.Parse(text);
                }

                if (read > 50_000_000)
                {
                    throw new CypherException("The answer is too large. Return less, or fewer rows with LIMIT.");
                }

                rows.Add(row);
            }
        }, cancellationToken).ConfigureAwait(false);

        bool more = rows.Count > most;
        return new KnowledgeAnswer(names, more ? rows[..most] : rows, more);
    }

    /// <summary>Does what a member asked for in a transaction that cannot write, within its time and its turn.</summary>
    private async Task ReadingAsync(Func<NpgsqlConnection, NpgsqlTransaction, Task> read, CancellationToken cancellationToken)
    {
        if (!await Asking.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false))
        {
            throw new CypherException("Too many questions are being answered at this moment. Ask again shortly.");
        }

        try
        {
            await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (NpgsqlCommand limits = new($"set transaction read only; set local statement_timeout = '{LongestSeconds.ToString(CultureInfo.InvariantCulture)}s'; set local jit = off", connection, transaction))
            {
                await limits.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await read(connection, transaction).ConfigureAwait(false);
        }
        catch (PostgresException wrong) when (Said(wrong) is not null)
        {
            throw new CypherException(Said(wrong)!);
        }
        finally
        {
            Asking.Release();
        }
    }

    /// <summary>What a fault of the database's means to somebody who wrote a question, or null when it is not theirs.</summary>
    private static string? Said(PostgresException wrong) => wrong.SqlState switch
    {
        "57014" => $"The question takes longer than {LongestSeconds} seconds. Say more of what is looked for, or follow fewer relationships.",
        "42803" => "What is returned beside a count, a sum or a list has to be returned by itself too.",
        "42P10" => "With DISTINCT, only what is returned can order the answer.",
        "2201B" => "The pattern after =~ is not a regular expression.",
        "53400" or "53200" or "53100" => "The question needs more room than there is. Say more of what is looked for.",
        "54001" or "54000" or "54023" => "The question is too long.",
        { } state when state.StartsWith("22", StringComparison.Ordinal) => "The question reckons with a value that it cannot be reckoned with.",
        _ => null,
    };

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Between();

    /// <summary>
    /// Words as they are indexed and looked for alike: letters and digits, small and without their marks, so that "ozturk" finds
    /// Öztürk and "istanbul" İSTANBUL. It is done here because what the database makes small depends on how it was set up.
    /// </summary>
    private static string Plain(string words) =>
        Between().Replace(Marks().Replace(words.Normalize(System.Text.NormalizationForm.FormKD), string.Empty).ToLowerInvariant().Replace('ı', 'i'), " ").Trim();

    [GeneratedRegex(@"\p{M}+")]
    private static partial Regex Marks();

    /// <inheritdoc/>
    public async Task<KnowledgePart> ListAsync(string item, string? type, string? words, string? order, bool down, int skip, int take, IReadOnlyDictionary<string, string>? titles, CancellationToken cancellationToken)
    {
        if (Listing(item, type, words, order, down, skip, take + 1, titles) is not { } listing)
        {
            return new KnowledgePart([], []);
        }

        await using NpgsqlCommand command = listing;
        List<KnowledgeEntity> found = await EntitiesAsync(command, cancellationToken).ConfigureAwait(false);
        return new KnowledgePart(found.Count > take ? found[..take] : found, [], found.Count > take);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<KnowledgeEntity> AllAsync(
        string item, string type, string? words, string? order, bool down, IReadOnlyDictionary<string, string>? titles, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Listing(item, type, words, order, down, 0, null, titles) is not { } listing)
        {
            yield break;
        }

        await using NpgsqlCommand command = listing;
        // The first row waits for all of them to be put in order.
        command.CommandTimeout = 120;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return Entity(reader);
        }
    }

    /// <summary>The statement that lists entities, or null when the words have nothing in them to look for.</summary>
    private NpgsqlCommand? Listing(string item, string? type, string? words, string? order, bool down, int skip, int? take, IReadOnlyDictionary<string, string>? titles)
    {
        string[] looked = words is null ? [] : [.. Plain(words).Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(12)];

        if (words is not null && looked.Length == 0)
        {
            return null;
        }

        // Of what has the words: what is called just that, what begins so, what has them in its name, what has them side by side.
        const string Nearest =
            """
            (select case when t = @said then 0 when starts_with(t, @said) then 1 when position(@said in t) > 0 then 2 else 3 end from lower(e.properties ->> (@titles::jsonb ->> e.type)) t) nulls last,
            e.words @@ to_tsquery('simple', @phrase) desc, lower(e.properties ->> (@titles::jsonb ->> e.type)) nulls last,
            """;

        NpgsqlCommand command = _dataSource.CreateCommand(
            $"""
            select {EntityColumns} from knowledge_entity e
            where e.item_id = @item::uuid {(type is null ? string.Empty : "and e.type = @type")} {(looked.Length == 0 ? string.Empty : "and e.words @@ to_tsquery('simple', @words)")}
            order by {(order is null ? (looked.Length == 0 ? string.Empty : Nearest) : $"e.properties -> @order {(down ? "desc nulls last" : "nulls last")}, ")}e.id {(take is null ? string.Empty : "limit @take offset @skip")}
            """);
        command.Parameters.AddWithValue("item", item);

        if (take is { } most)
        {
            command.Parameters.AddWithValue("take", most);
            command.Parameters.AddWithValue("skip", skip);
        }

        if (type is not null)
        {
            command.Parameters.AddWithValue("type", type);
        }

        if (order is not null)
        {
            command.Parameters.AddWithValue("order", order);
        }

        if (looked.Length > 0)
        {
            command.Parameters.AddWithValue("words", string.Join(" & ", looked.Select(w => $"'{w}':*")));

            if (order is null)
            {
                command.Parameters.AddWithValue("phrase", string.Join(" <-> ", looked.Select((w, i) => i == looked.Length - 1 ? $"'{w}':*" : $"'{w}'")));
                command.Parameters.AddWithValue("said", words!.Trim().ToLowerInvariant());
                command.Parameters.AddWithValue("titles", new JsonObject((titles ?? new Dictionary<string, string>()).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value))).ToJsonString());
            }
        }

        return command;
    }

    /// <inheritdoc/>
    public async Task<KnowledgePart> FindAsync(string item, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        List<KnowledgeEntity> entities = await ByIdAsync(connection, null, item, ids, false, cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand between = new(
            $"select {RelationColumns} from knowledge_relation r where r.item_id = @item::uuid and r.origin_id = any(@ids) and r.destination_id = any(@ids) order by r.id limit 20000", connection);
        between.Parameters.AddWithValue("item", item);
        between.Parameters.AddWithValue("ids", ids.ToArray());
        return new KnowledgePart(entities, await RelationsAsync(between, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc/>
    public async Task<KnowledgePart> AroundAsync(string item, IReadOnlyList<Guid> ids, string? relation, int take, CancellationToken cancellationToken, IReadOnlyList<Guid>? without = null)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        List<KnowledgeRelation> relations;

        await using (NpgsqlCommand command = new(
            $"""
            select {RelationColumns} from knowledge_relation r
            where r.item_id = @item::uuid and (r.origin_id = any(@ids) or r.destination_id = any(@ids)) {(relation is null ? string.Empty : "and r.type = @type")}
              {(without is null ? string.Empty : "and not (r.origin_id = any(@without) and r.destination_id = any(@without))")} order by r.id limit @take
            """, connection))
        {
            command.Parameters.AddWithValue("item", item);
            command.Parameters.AddWithValue("ids", ids.ToArray());
            command.Parameters.AddWithValue("take", take + 1);

            if (without is not null)
            {
                command.Parameters.AddWithValue("without", without.ToArray());
            }

            if (relation is not null)
            {
                command.Parameters.AddWithValue("type", relation);
            }

            relations = await RelationsAsync(command, cancellationToken).ConfigureAwait(false);
        }

        bool more = relations.Count > take;
        relations = more ? relations[..take] : relations;
        List<KnowledgeEntity> entities = await ByIdAsync(
            connection, null, item, [.. relations.SelectMany(r => new[] { r.From, r.To }).Concat(ids).Distinct()], false, cancellationToken).ConfigureAwait(false);
        return new KnowledgePart(entities, relations, more);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<KnowledgeTies>> TiesAsync(string item, Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            select type, true, count(*) from knowledge_relation where item_id = @item::uuid and origin_id = @id group by type
            union all select type, false, count(*) from knowledge_relation where item_id = @item::uuid and destination_id = @id and origin_id <> @id group by type
            """);
        command.Parameters.AddWithValue("item", item);
        command.Parameters.AddWithValue("id", id);
        List<KnowledgeTies> all = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(new KnowledgeTies(reader.GetString(0), reader.GetBoolean(1), reader.GetInt64(2)));
        }

        return all;
    }

    /// <inheritdoc/>
    public async Task<KnowledgePart?> WayAsync(string item, Guid origin, Guid destination, int most, CancellationToken cancellationToken)
    {
        if (origin == destination)
        {
            return await FindAsync(item, [origin], cancellationToken).ConfigureAwait(false);
        }

        // From both ends, whichever has fewer to go on from: what is looked through grows with every step.
        (Dictionary<Guid, (Guid Before, Guid By, int Far)> Seen, List<Guid> Edge)[] sides =
            [(new() { [origin] = (Guid.Empty, Guid.Empty, 0) }, [origin]), (new() { [destination] = (Guid.Empty, Guid.Empty, 0) }, [destination])];
        Guid? met = null;
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        for (int step = 1, read = 0; step <= most && met is null; step++)
        {
            int side = sides[0].Edge.Count <= sides[1].Edge.Count ? 0 : 1;
            (Dictionary<Guid, (Guid, Guid, int Far)> seen, List<Guid> edge) = sides[side];
            Dictionary<Guid, (Guid, Guid, int Far)> other = sides[1 - side].Seen;

            if (edge.Count == 0)
            {
                return null;
            }

            int far = seen[edge[0]].Far + 1;
            List<Guid> next = [];
            await using NpgsqlCommand command = new(
                """
                select id, origin_id, destination_id from knowledge_relation where item_id = @item::uuid and origin_id = any(@edge)
                union all select id, destination_id, origin_id from knowledge_relation where item_id = @item::uuid and destination_id = any(@edge) limit @most
                """, connection);
            command.Parameters.AddWithValue("item", item);
            command.Parameters.AddWithValue("edge", edge.ToArray());
            command.Parameters.AddWithValue("most", MostLookedThrough - read + 1);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (++read > MostLookedThrough)
                {
                    throw new CypherException("The two are among too many relationships for a way to be looked for between them.");
                }

                (Guid by, Guid from, Guid to) = (reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2));

                if (seen.TryAdd(to, (from, by, far)))
                {
                    next.Add(to);

                    if (other.TryGetValue(to, out (Guid, Guid, int Far) there) && (met is null || there.Far < other[met.Value].Far))
                    {
                        met = to;
                    }
                }
            }

            sides[side].Edge = next;
        }

        if (met is not { } middle)
        {
            return null;
        }

        List<Guid> entities = [middle], relations = [];

        for (Guid at = middle; sides[0].Seen[at].Far > 0; at = sides[0].Seen[at].Before)
        {
            relations.Insert(0, sides[0].Seen[at].By);
            entities.Insert(0, sides[0].Seen[at].Before);
        }

        for (Guid at = middle; sides[1].Seen[at].Far > 0; at = sides[1].Seen[at].Before)
        {
            relations.Add(sides[1].Seen[at].By);
            entities.Add(sides[1].Seen[at].Before);
        }

        await using NpgsqlCommand along = new($"select {RelationColumns} from knowledge_relation r where r.item_id = @item::uuid and r.id = any(@ids)", connection);
        along.Parameters.AddWithValue("item", item);
        along.Parameters.AddWithValue("ids", relations.ToArray());
        List<KnowledgeRelation> found = await RelationsAsync(along, cancellationToken).ConfigureAwait(false);
        List<KnowledgeEntity> on = await ByIdAsync(connection, null, item, entities, false, cancellationToken).ConfigureAwait(false);
        return new KnowledgePart([.. on.OrderBy(e => entities.IndexOf(e.Id))], [.. found.OrderBy(r => relations.IndexOf(r.Id))]);
    }

    private static async Task<List<KnowledgeEntity>> ByIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string item, IReadOnlyList<Guid> ids, bool held, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(
            $"select {EntityColumns} from knowledge_entity e where e.item_id = @item::uuid and e.id = any(@ids) order by e.id{(held ? " for update" : string.Empty)}", connection, transaction);
        command.Parameters.AddWithValue("item", item);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        return await EntitiesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<KnowledgeEntity>> EntitiesAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        List<KnowledgeEntity> all = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(Entity(reader));
        }

        return all;
    }

    private static KnowledgeEntity Entity(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), JsonNode.Parse(reader.GetString(2))!.AsObject(), reader.GetInt64(3), reader.GetString(4),
        reader.GetFieldValue<DateTimeOffset>(5), reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7));

    private static async Task<List<KnowledgeRelation>> RelationsAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        List<KnowledgeRelation> all = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(new KnowledgeRelation(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3), JsonNode.Parse(reader.GetString(4))!.AsObject(), reader.GetInt64(5),
                reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7), reader.GetString(8), reader.GetFieldValue<DateTimeOffset>(9)));
        }

        return all;
    }

    // ------------------------------------------------------------------ writing

    /// <summary>An entity or a relationship as it will be written.</summary>
    private sealed class Row
    {
        public required Guid Id { get; init; }

        public required string Type { get; init; }

        public required JsonObject Properties { get; set; }

        public bool New { get; init; }

        public Guid From { get; init; }

        public Guid To { get; init; }
    }

    /// <inheritdoc/>
    public async Task<KnowledgeEdited> EditAsync(string item, KnowledgeModel model, KnowledgeEdits edits, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(edits);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        int removed = await RemoveAsync(connection, transaction, item, edits, cancellationToken).ConfigureAwait(false);

        // ---- entities
        Dictionary<Guid, Row> entities = [];
        Dictionary<(string Type, string Key), Row> keyed = [];
        (string Type, string Key)[] sought =
        [
            .. edits.Match ? edits.AddEntities.Select(e => (e.Type, Key: model.Entity(e.Type) is { } t ? KnowledgeModel.Key(t, KnowledgeModel.Values(Some(t), e.Properties)) : null)).Where(k => k.Key is not null).Select(k => (k.Type, k.Key!)) : [],
            .. edits.AddRelations.SelectMany(r => new[] { r.From, r.To }).Where(e => e is { Type: not null, Key: not null }).Select(e => (e.Type!, e.Key!)),
        ];

        if (sought.Length > 0)
        {
            await using NpgsqlCommand command = new(
                $"select {EntityColumns} from knowledge_entity e join unnest(@types, @keys) k(type, key_value) on e.type = k.type and e.key_value = k.key_value where e.item_id = @item::uuid order by e.id for update of e",
                connection, transaction);
            command.Parameters.AddWithValue("item", item);
            (string Type, string Key)[] once = [.. sought.Distinct()];
            command.Parameters.AddWithValue("types", once.Select(k => k.Type).ToArray());
            command.Parameters.AddWithValue("keys", once.Select(k => k.Key).ToArray());

            foreach (KnowledgeEntity e in await EntitiesAsync(command, cancellationToken).ConfigureAwait(false))
            {
                Row row = new() { Id = e.Id, Type = e.Type, Properties = e.Properties };
                keyed[(e.Type, KnowledgeModel.Key(TypeOf(model, e.Type), e.Properties)!)] = row;
            }
        }

        Dictionary<string, Guid> called = new(StringComparer.Ordinal);
        List<Guid> made = [];

        foreach (KnowledgeNewEntity add in edits.AddEntities)
        {
            KnowledgeEntityType type = TypeOf(model, add.Type);
            string? key = KnowledgeModel.Key(type, KnowledgeModel.Values(Some(type), add.Properties));
            Row row;

            if (edits.Match && key is not null && keyed.TryGetValue((type.Name, key), out Row? there))
            {
                row = there;
                row.Properties = KnowledgeModel.Values(type.Properties, add.Properties, row.Properties);
            }
            else
            {
                row = new Row { Id = Guid.NewGuid(), Type = type.Name, Properties = KnowledgeModel.Values(type.Properties, add.Properties), New = true };

                if (key is not null && !keyed.TryAdd((type.Name, key), row))
                {
                    throw Twice(type, key);
                }
            }

            entities[row.Id] = row;
            made.Add(row.Id);

            if (add.Name is { } name && !called.TryAdd(name, row.Id))
            {
                throw new CypherException($"Two of the entities to be added are called “{name}”.");
            }
        }

        if (edits.ChangeEntities.Count > 0)
        {
            Dictionary<Guid, KnowledgeEntity> was = (await ByIdAsync(connection, transaction, item, [.. edits.ChangeEntities.Select(c => c.Id).Distinct()], true, cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);

            foreach (KnowledgeChange change in edits.ChangeEntities)
            {
                KnowledgeEntity e = was.GetValueOrDefault(change.Id) ?? throw new KnowledgeConflictException("An entity to be changed is not here any more.");
                Agrees(change, e.Version);
                Row row = entities.TryGetValue(e.Id, out Row? touched) ? touched : new Row { Id = e.Id, Type = e.Type, Properties = e.Properties };
                row.Properties = KnowledgeModel.Values(TypeOf(model, e.Type).Properties, change.Properties, row.Properties);
                entities[e.Id] = row;
            }
        }

        await EntitiesWrittenAsync(connection, transaction, item, model, entities.Values, who, cancellationToken).ConfigureAwait(false);

        // ---- relationships
        Dictionary<Guid, string> types = entities.Values.Concat(keyed.Values).DistinctBy(r => r.Id).ToDictionary(r => r.Id, r => r.Type);
        Guid[] unknown = [.. edits.AddRelations.SelectMany(r => new[] { r.From, r.To }).Where(e => e.Type is null && e.Id is not null && !called.ContainsKey(e.Id)).Select(e => Guid.TryParse(e.Id, out Guid id) ? id : throw NoEnd(e)).Where(id => !types.ContainsKey(id)).Distinct()];

        foreach (KnowledgeEntity e in unknown.Length == 0 ? [] : await ByIdAsync(connection, transaction, item, unknown, false, cancellationToken).ConfigureAwait(false))
        {
            types[e.Id] = e.Type;
        }

        Guid End(KnowledgeEnd end)
        {
            Guid id = end is { Type: { } type, Key: { } key } ? keyed.TryGetValue((type, key), out Row? row) ? row.Id : throw NoEnd(end)
                : end.Id is { } given && called.TryGetValue(given, out Guid beside) ? beside : Guid.TryParse(end.Id, out Guid one) ? one : throw NoEnd(end);
            return types.ContainsKey(id) ? id : throw NoEnd(end);
        }

        List<(KnowledgeRelationType Type, Guid From, Guid To, JsonObject Properties)> adds = [];

        foreach (KnowledgeNewRelation add in edits.AddRelations)
        {
            KnowledgeRelationType type = model.Relation(add.Type) ?? throw new CypherException($"There is no type of relationship “{add.Type}”.");
            (Guid from, Guid to) = (End(add.From), End(add.To));
            Between(model, type, types[from], types[to]);
            adds.Add((type, from, to, add.Properties));
        }

        Dictionary<Guid, Row> relations = [];
        Dictionary<(string, Guid, Guid), Row> same = [];

        if (edits.Match && adds.Count > 0)
        {
            await using NpgsqlCommand command = new(
                $"""
                select {RelationColumns} from knowledge_relation r join (select distinct * from unnest(@types, @from, @to) x(type, a, b)) k on r.type = k.type and r.origin_id = k.a and r.destination_id = k.b
                where r.item_id = @item::uuid order by r.id for update of r
                """, connection, transaction);
            command.Parameters.AddWithValue("item", item);
            command.Parameters.AddWithValue("types", adds.Select(a => a.Type.Name).ToArray());
            command.Parameters.AddWithValue("from", adds.Select(a => a.From).ToArray());
            command.Parameters.AddWithValue("to", adds.Select(a => a.To).ToArray());

            foreach (KnowledgeRelation r in await RelationsAsync(command, cancellationToken).ConfigureAwait(false))
            {
                same.TryAdd((r.Type, r.From, r.To), new Row { Id = r.Id, Type = r.Type, From = r.From, To = r.To, Properties = r.Properties });
            }
        }

        List<Guid> tied = [];

        foreach ((KnowledgeRelationType type, Guid from, Guid to, JsonObject properties) in adds)
        {
            if (!edits.Match || !same.TryGetValue((type.Name, from, to), out Row? row))
            {
                row = new Row { Id = Guid.NewGuid(), Type = type.Name, From = from, To = to, Properties = [], New = true };
                same.TryAdd((type.Name, from, to), row);
            }

            row.Properties = KnowledgeModel.Values(type.Properties, properties, row.Properties);
            relations[row.Id] = row;
            tied.Add(row.Id);
        }

        if (edits.ChangeRelations.Count > 0)
        {
            await using NpgsqlCommand command = new($"select {RelationColumns} from knowledge_relation r where r.item_id = @item::uuid and r.id = any(@ids) order by r.id for update", connection, transaction);
            command.Parameters.AddWithValue("item", item);
            command.Parameters.AddWithValue("ids", edits.ChangeRelations.Select(c => c.Id).Distinct().ToArray());
            Dictionary<Guid, KnowledgeRelation> was = (await RelationsAsync(command, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.Id);

            foreach (KnowledgeChange change in edits.ChangeRelations)
            {
                KnowledgeRelation r = was.GetValueOrDefault(change.Id) ?? throw new KnowledgeConflictException("A relationship to be changed is not here any more.");
                Agrees(change, r.Version);
                Row row = relations.TryGetValue(r.Id, out Row? touched) ? touched : new Row { Id = r.Id, Type = r.Type, From = r.From, To = r.To, Properties = r.Properties };
                row.Properties = KnowledgeModel.Values((model.Relation(r.Type) ?? throw new CypherException($"There is no type of relationship “{r.Type}”.")).Properties, change.Properties, row.Properties);
                relations[r.Id] = row;
            }
        }

        await RelationsWrittenAsync(connection, transaction, item, relations.Values, who, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        Row[] all = [.. entities.Values, .. relations.Values];
        return new KnowledgeEdited(made, tied, all.Count(r => r.New), all.Count(r => !r.New), removed);
    }

    /// <summary>The properties with none that has to be there, by which the key of new values is known before it is known whether they are whole.</summary>
    private static KnowledgeProperty[] Some(KnowledgeEntityType type) => [.. type.Properties.Select(p => p with { Required = false })];

    private static KnowledgeEntityType TypeOf(KnowledgeModel model, string type) => model.Entity(type) ?? throw new CypherException($"There is no type of entity “{type}”.");

    private static CypherException Twice(KnowledgeEntityType type, string key) => new($"There is a “{type.Label}” with the “{type.Properties.First(p => p.Name == type.Key).Label}” “{key}” already.");

    private static CypherException NoEnd(KnowledgeEnd end) => new(end.Key is { } key ? $"There is no “{end.Type}” with the key “{key}”." : $"There is no entity “{end.Id}” for the relationship.");

    private static void Agrees(KnowledgeChange change, long version)
    {
        if (change.Version is { } read && read != version)
        {
            throw new KnowledgeConflictException("Somebody else changed it after you opened it.");
        }
    }

    private static void Between(KnowledgeModel model, KnowledgeRelationType type, string from, string to)
    {
        string Labels(IReadOnlyList<string> names) => string.Join(", ", names.Select(n => $"“{model.Entity(n)?.Label ?? n}”"));

        if (type.From.Count > 0 && !type.From.Contains(from))
        {
            throw new CypherException($"“{type.Label}” begins at {Labels(type.From)}, not at “{model.Entity(from)?.Label ?? from}”.");
        }

        if (type.To.Count > 0 && !type.To.Contains(to))
        {
            throw new CypherException($"“{type.Label}” ends at {Labels(type.To)}, not at “{model.Entity(to)?.Label ?? to}”.");
        }
    }

    private static async Task<int> RemoveAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string item, KnowledgeEdits edits, CancellationToken cancellationToken)
    {
        if (edits.RemoveEntities.Count + edits.RemoveRelations.Count == 0)
        {
            return 0;
        }

        int gone = 0;

        foreach (string sql in new[]
        {
            "delete from knowledge_relation where item_id = @item::uuid and (id = any(@relations) or origin_id = any(@entities) or destination_id = any(@entities))",
            "delete from knowledge_entity where item_id = @item::uuid and id = any(@entities)",
        })
        {
            await using NpgsqlCommand command = new(sql, connection, transaction);
            command.Parameters.AddWithValue("item", item);
            command.Parameters.AddWithValue("entities", edits.RemoveEntities.ToArray());

            if (sql.Contains("@relations", StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue("relations", edits.RemoveRelations.ToArray());
            }

            gone += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return gone;
    }

    private static async Task EntitiesWrittenAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string item, KnowledgeModel model, IReadOnlyCollection<Row> rows, string who, CancellationToken cancellationToken)
    {
        // What is changed first: a key it gives up may be taken by what is added.
        foreach (bool fresh in new[] { false, true })
        {
            Row[] some = [.. rows.Where(r => r.New == fresh)];

            if (some.Length == 0)
            {
                continue;
            }

            await using NpgsqlCommand command = new(
                fresh
                    ? """
                      insert into knowledge_entity (id, item_id, type, properties, key_value, words, created_by, changed_by)
                      select id, @item::uuid, type, properties::jsonb, key_value, to_tsvector('simple', words), @who, @who from unnest(@ids, @types, @properties, @keys, @words) x(id, type, properties, key_value, words)
                      """
                    : """
                      update knowledge_entity e set properties = x.properties::jsonb, key_value = x.key_value, words = to_tsvector('simple', x.words), changed_by = @who, changed_at = now(), version = version + 1
                      from unnest(@ids, @types, @properties, @keys, @words) x(id, type, properties, key_value, words) where e.id = x.id and e.item_id = @item::uuid
                      """, connection, transaction);
            string?[] keys = [.. some.Select(r => KnowledgeModel.Key(TypeOf(model, r.Type), r.Properties))];
            Bind(command, item, some, who);
            command.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = keys });
            command.Parameters.AddWithValue("words", some.Select(r => Plain(KnowledgeModel.Words(r.Properties))).ToArray());

            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                HashSet<(string, string)> once = [];
                int at = Array.FindIndex(some, r => KnowledgeModel.Key(TypeOf(model, r.Type), r.Properties) is { } key && !once.Add((r.Type, key)));
                throw at >= 0 || some.Length == 1 ? Twice(TypeOf(model, some[Math.Max(at, 0)].Type), keys[Math.Max(at, 0)]!)
                    : new CypherException("One of them has the same key as an entity that is here already.");
            }
        }
    }

    private static async Task RelationsWrittenAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string item, IReadOnlyCollection<Row> rows, string who, CancellationToken cancellationToken)
    {
        foreach (bool fresh in new[] { false, true })
        {
            Row[] some = [.. rows.Where(r => r.New == fresh)];

            if (some.Length == 0)
            {
                continue;
            }

            await using NpgsqlCommand command = new(
                fresh
                    ? """
                      insert into knowledge_relation (id, item_id, type, origin_id, destination_id, properties, created_by, changed_by)
                      select id, @item::uuid, type, a, b, properties::jsonb, @who, @who from unnest(@ids, @types, @properties, @from, @to) x(id, type, properties, a, b)
                      """
                    : """
                      update knowledge_relation r set properties = x.properties::jsonb, changed_by = @who, changed_at = now(), version = version + 1
                      from unnest(@ids, @types, @properties, @from, @to) x(id, type, properties, a, b) where r.id = x.id and r.item_id = @item::uuid
                      """, connection, transaction);
            Bind(command, item, some, who);
            command.Parameters.AddWithValue("from", some.Select(r => r.From).ToArray());
            command.Parameters.AddWithValue("to", some.Select(r => r.To).ToArray());

            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException gone) when (gone.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                throw new KnowledgeConflictException("An entity one of the relationships is at was taken away meanwhile.");
            }
        }
    }

    private static void Bind(NpgsqlCommand command, string item, Row[] rows, string who)
    {
        command.Parameters.AddWithValue("item", item);
        command.Parameters.AddWithValue("who", who);
        command.Parameters.AddWithValue("ids", rows.Select(r => r.Id).ToArray());
        command.Parameters.AddWithValue("types", rows.Select(r => r.Type).ToArray());
        command.Parameters.AddWithValue("properties", rows.Select(r => r.Properties.ToJsonString()).ToArray());
    }

    /// <inheritdoc/>
    public async Task FitAsync(string item, KnowledgeModel was, KnowledgeModel wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(was);
        ArgumentNullException.ThrowIfNull(wanted);
        (IReadOnlyDictionary<string, long> entities, IReadOnlyDictionary<string, long> relations) = await CountsAsync(item, cancellationToken).ConfigureAwait(false);

        if (entities.Count == 0)
        {
            return;
        }

        foreach ((string type, long count) in entities.Where(e => wanted.Entity(e.Key) is null).Concat(relations.Where(r => wanted.Relation(r.Key) is null)))
        {
            throw new CypherException($"“{type}” still has {count.ToString("N0", CultureInfo.InvariantCulture)} in the graph. Remove them first, or keep the type.");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        async Task<object?> Run(string sql, params (string Name, object Value)[] given)
        {
            await using NpgsqlCommand command = new(sql, connection, transaction);
            command.Parameters.AddWithValue("item", item);

            foreach ((string name, object value) in given)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        async Task Properties(string table, string type, string label, IReadOnlyList<KnowledgeProperty> before, IReadOnlyList<KnowledgeProperty> after)
        {
            string[] gone = [.. before.Where(p => after.All(n => n.Name != p.Name)).Select(p => p.Name)];

            if (gone.Length > 0)
            {
                await Run($"update {table} set properties = properties - @gone, version = version + 1 where item_id = @item::uuid and type = @type and properties ?| @gone", ("type", type), ("gone", gone)).ConfigureAwait(false);
            }

            // What was a text is not a number because its type says so now. A text may become a longer one.
            foreach (KnowledgeProperty changed in after.Where(n => before.Any(p => p.Name == n.Name && p.Type != n.Type && !(n.Type is "long" or "text" && p.Type is "choice" or "link") && (p.Type, n.Type) != ("text", "long"))))
            {
                if (await Run($"select 1 from {table} where item_id = @item::uuid and type = @type and properties ? @name limit 1", ("type", type), ("name", changed.Name)).ConfigureAwait(false) is not null)
                {
                    throw new CypherException($"“{changed.Label}” of “{label}” has values already, and they would not be of its new type. Add another property instead.");
                }
            }
        }

        foreach (KnowledgeEntityType type in wanted.Entities.Where(t => entities.ContainsKey(t.Name)))
        {
            await Properties("knowledge_entity", type.Name, type.Label, was.Entity(type.Name)?.Properties ?? [], type.Properties).ConfigureAwait(false);

            if (was.Entity(type.Name)?.Key != type.Key)
            {
                try
                {
                    // No two rows meet on the way: the old keys go before the new ones come.
                    await Run("update knowledge_entity set key_value = null where item_id = @item::uuid and type = @type", ("type", type.Name)).ConfigureAwait(false);

                    if (type.Key is { } key)
                    {
                        await Run("update knowledge_entity set key_value = properties ->> @key where item_id = @item::uuid and type = @type", ("type", type.Name), ("key", key)).ConfigureAwait(false);
                    }
                }
                catch (PostgresException twice) when (twice.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    throw new CypherException($"Some of “{type.Label}” have the same “{type.Key}”, so it cannot tell them apart.");
                }
            }
        }

        foreach (KnowledgeRelationType type in wanted.Relations.Where(t => relations.ContainsKey(t.Name)))
        {
            await Properties("knowledge_relation", type.Name, type.Label, was.Relation(type.Name)?.Properties ?? [], type.Properties).ConfigureAwait(false);

            foreach ((IReadOnlyList<string> allowed, string end) in new[] { (type.From, "origin_id"), (type.To, "destination_id") })
            {
                if (allowed.Count > 0 && await Run(
                    $"select e.type from knowledge_relation r join knowledge_entity e on e.id = r.{end} where r.item_id = @item::uuid and r.type = @type and e.type <> all(@allowed) limit 1",
                    ("type", type.Name), ("allowed", allowed.ToArray())).ConfigureAwait(false) is string other)
                {
                    throw new CypherException($"“{type.Label}” has relationships with “{other}”. Remove them first, or let it be between them.");
                }
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<long> ClearAsync(string item, string type, bool relations, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"delete from {(relations ? "knowledge_relation" : "knowledge_entity")} where item_id = @item::uuid and type = @type");
        command.Parameters.AddWithValue("item", item);
        command.Parameters.AddWithValue("type", type);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
