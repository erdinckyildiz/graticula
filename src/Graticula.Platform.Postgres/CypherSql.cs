using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graticula.Platform.Catalog.Knowledge;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>
/// Writes a question to a graph as one statement over <c>knowledge_entity</c> and <c>knowledge_relation</c> — ADR-388 §5.4.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing the asker wrote becomes SQL.</b> Every value, type and property's name is a parameter, and the names the query gives
/// things are kept here and never written: columns are called by number.
/// </para>
/// <para>
/// <b>Every value is <c>jsonb</c></b>, and Cypher's null is SQL's, so that the three-valued logic of both is the same. An entity is
/// carried with its id, type and properties beside it, so that a later clause reaches the indexes with them.
/// </para>
/// </remarks>
internal sealed class CypherSql
{
    private static readonly HashSet<string> Aggregates = ["count", "sum", "avg", "min", "max", "collect"];

    /// <summary>What a name stands for. <c>Kind</c>: <c>n</c> an entity, <c>r</c> a relationship, <c>v</c> a value.</summary>
    private sealed record Held(char Kind, string Json, string? Id = null, string? Type = null, string? Properties = null);

    /// <summary>An expression written: a value, or a condition.</summary>
    private readonly record struct Said(string Sql, bool Condition = false)
    {
        public string Json => Condition ? $"to_jsonb({Sql})" : Sql;

        public string Holds => Condition ? Sql : $"(case jsonb_typeof({Sql}) when 'boolean' then ({Sql})::boolean end)";
    }

    private readonly NpgsqlCommand _command;
    private readonly Dictionary<string, string> _written = [];
    private readonly IReadOnlyDictionary<string, JsonNode?> _given;
    private readonly int _most;
    private Dictionary<string, Held> _scope = [];
    private const int Deepest = 400;
    private int _nested;
    private int _number;

    private CypherSql(NpgsqlCommand command, string item, IReadOnlyDictionary<string, JsonNode?> given, int most)
    {
        _command = command;
        _given = given;
        _most = most;
        command.Parameters.AddWithValue("item", Guid.Parse(item));
    }

    /// <summary>Writes a query into a command and gives the names of its columns, each of which is the text of a JSON value.</summary>
    /// <param name="command">Where it is written.</param>
    /// <param name="item">The graph.</param>
    /// <param name="query">The query.</param>
    /// <param name="given">The values of its parameters.</param>
    /// <param name="most">The most rows wanted. One more is asked for, by which it is known that there are more.</param>
    /// <returns>The names.</returns>
    public static IReadOnlyList<string> Write(NpgsqlCommand command, string item, CypherQuery query, IReadOnlyDictionary<string, JsonNode?> given, int most)
    {
        CypherSql writer = new(command, item, given, most);
        string from = "(select 1) q0";
        IReadOnlyList<string> names = [];

        foreach (CypherClause clause in query.Clauses)
        {
            switch (clause)
            {
                case CypherMatch match:
                    from += writer.Match(match);
                    break;
                case CypherUnwind unwind:
                    string list = writer.Value(unwind.List).Json, each = writer.Next("u");
                    from += $" cross join lateral jsonb_array_elements(case jsonb_typeof({list}) when 'array' then {list} else jsonb_build_array({list}) end) {each}(x)";
                    writer.Hold(unwind.Name, new Held('v', $"nullif({each}.x, 'null'::jsonb)"));
                    break;
                case CypherProjection projection:
                    (from, names) = writer.Project(projection, from);
                    break;
                default:
                    throw new CypherException("The query has a part that is not answered here.");
            }
        }

        command.CommandText = from;
        return names;
    }

    private string Next(string letter) => letter + (++_number).ToString(CultureInfo.InvariantCulture);

    private void Hold(string name, Held what)
    {
        if (!_scope.TryAdd(name, what))
        {
            throw new CypherException($"“{name}” is the name of something already.");
        }
    }

    // ------------------------------------------------------------------ parameters

    /// <summary>A value of the query as a parameter; the same value is the same parameter, by which SQL sees that two expressions are one.</summary>
    private string Json(JsonNode? value)
    {
        if (value is null || value.GetValueKind() == JsonValueKind.Null)
        {
            return "null::jsonb";
        }

        string text = value.ToJsonString();
        return Given("j" + text, NpgsqlDbType.Jsonb, text);
    }

    private string Text(string value) => Given("t" + value, NpgsqlDbType.Text, value);

    private string Texts(IReadOnlyList<string> values) => Given("a" + JsonSerializer.Serialize(values), NpgsqlDbType.Array | NpgsqlDbType.Text, values.ToArray());

    private string Given(string key, NpgsqlDbType type, object value)
    {
        if (!_written.TryGetValue(key, out string? name))
        {
            _written[key] = name = Next("@p");
            _command.Parameters.Add(new NpgsqlParameter(name[1..], type) { Value = value });
        }

        return name;
    }

    // ------------------------------------------------------------------ what is looked for

    private const string EitherWay =
        "(select id, item_id, type, properties, origin_id, destination_id, origin_id a, destination_id b from knowledge_relation "
        + "union all select id, item_id, type, properties, origin_id, destination_id, destination_id, origin_id from knowledge_relation where origin_id <> destination_id)";

    private static string Entity(string e) => $"jsonb_build_object('object', 'entity', 'id', {e}.id, 'type', {e}.type, 'properties', {e}.properties)";

    private static string Relation(string r) =>
        $"jsonb_build_object('object', 'relationship', 'id', {r}.id, 'type', {r}.type, 'from', {r}.origin_id, 'to', {r}.destination_id, 'properties', {r}.properties)";

    private sealed class Search
    {
        public List<string> From { get; } = [];

        public List<string> Where { get; } = [];

        /// <summary>The relationships found, each an id or an array of ids: one is not taken twice in a clause.</summary>
        public List<(string Sql, bool Many)> Taken { get; } = [];

        public Dictionary<string, Held> Found { get; } = [];

        public List<string> Columns { get; } = [];
    }

    private string Match(CypherMatch match)
    {
        Dictionary<string, Held> outer = _scope;
        _scope = new(outer);
        Search search = new();

        foreach (CypherPattern pattern in match.Patterns)
        {
            Look(pattern, search);
        }

        Once(search);

        if (match.Where is { } where)
        {
            search.Where.Add(Value(where).Holds);
            Contained(where, search);
        }

        string name = Next("m");
        Dictionary<string, Held> now = new(outer);

        foreach ((string called, Held held) in search.Found)
        {
            string Column(string sql)
            {
                string column = Next("c");
                search.Columns.Add($"{sql} {column}");
                return $"{name}.{column}";
            }

            now[called] = held.Kind == 'v' ? new Held('v', Column(held.Json))
                : new Held(held.Kind, Column(held.Json), Column(held.Id!), Column(held.Type!), Column(held.Properties!));
        }

        _scope = now;
        string body = $"select {(search.Columns.Count == 0 ? "1" : string.Join(", ", search.Columns))}"
            + (search.From.Count == 0 ? string.Empty : $" from {string.Join(" cross join ", search.From)}")
            + (search.Where.Count == 0 ? string.Empty : $" where {string.Join(" and ", search.Where)}");
        return match.Optional ? $" left join lateral ({body}) {name} on true" : $" cross join lateral ({body}) {name}";
    }

    private static void Once(Search search)
    {
        for (int i = 0; i < search.Taken.Count; i++)
        {
            for (int k = i + 1; k < search.Taken.Count; k++)
            {
                ((string a, bool many), (string b, bool more)) = (search.Taken[i], search.Taken[k]);
                search.Where.Add((many, more) switch
                {
                    (false, false) => $"{a} <> {b}",
                    (false, true) => $"{a} <> all({b})",
                    (true, false) => $"{b} <> all({a})",
                    _ => $"not ({a} && {b})",
                });
            }
        }
    }

    /// <summary>
    /// <c>n.name = 'x'</c> said a second time as containment, which the index of the properties answers. It adds nothing to what is
    /// found: a row that is equal contains.
    /// </summary>
    private void Contained(CypherExpression where, Search search)
    {
        Deep();

        if (where is CypherBinary { Operator: "AND" } both)
        {
            Contained(both.Left, search);
            Contained(both.Right, search);
        }
        else if (where is CypherBinary { Operator: "=" } equal)
        {
            foreach ((CypherExpression one, CypherExpression other) in new[] { (equal.Left, equal.Right), (equal.Right, equal.Left) })
            {
                if (one is CypherProperty { Of: CypherVariable v } p && search.Found.TryGetValue(v.Name, out Held? held) && held.Properties is { } properties
                    && Known(other) is { } value && value.GetValueKind() is not (JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object))
                {
                    search.Where.Add($"{properties} @> {Json(new JsonObject { [p.Key] = value.DeepClone() })}");
                }
            }
        }
    }

    private JsonNode? Known(CypherExpression value) => value switch
    {
        CypherLiteral l => l.Value,
        CypherParameter p => _given.GetValueOrDefault(p.Name),
        _ => null,
    };

    private void Look(CypherPattern pattern, Search search)
    {
        List<CypherNode> nodes = [.. pattern.Nodes];
        List<CypherRelation> relations = [.. pattern.Relations];

        // A way of several steps is walked from its beginning, so the end that is known is the one to begin at.
        bool Known(CypherNode n) => (n.Name is { } name && _scope.ContainsKey(name)) || n.Properties.Count > 0;

        bool turned = pattern.Name is null && relations.Any(r => r.Steps is not null) && !Known(nodes[0]) && Known(nodes[^1]);

        if (turned)
        {
            nodes.Reverse();
            relations.Reverse();
            relations = [.. relations.Select(r => r with { Direction = -r.Direction })];
        }

        List<string> path = [];
        string at = Node(nodes[0], search, null, path);

        for (int i = 0; i < relations.Count; i++)
        {
            CypherRelation relation = relations[i];
            at = relation.Steps is { } steps ? Way(relation, steps, at, nodes[i + 1], search, path) : One(relation, at, nodes[i + 1], search, path);
        }

        if (pattern.Name is { } whole)
        {
            Find(whole, new Held('v', $"jsonb_build_object('object', 'path', 'path', {string.Join(" || ", path)})"), search);
        }
    }

    private void Find(string name, Held held, Search search)
    {
        Hold(name, held);
        search.Found.Add(name, held);
    }

    /// <summary>An entity of a pattern, at the end of a relationship or alone; its id is given.</summary>
    private string Node(CypherNode node, Search search, string? end, List<string> path)
    {
        if (node.Name is { } name && _scope.TryGetValue(name, out Held? held))
        {
            if (held.Kind != 'n')
            {
                throw new CypherException($"“{name}” is not an entity.");
            }

            if (end is not null)
            {
                search.Where.Add($"{end} = {held.Id}");
            }

            Has(node.Types, node.Properties, held.Type!, held.Properties!, search);
            path.Add($"jsonb_build_array({held.Json})");
            return held.Id!;
        }

        string e = Next("e");
        search.From.Add($"knowledge_entity {e}");
        search.Where.Add($"{e}.item_id = @item");

        if (end is not null)
        {
            search.Where.Add($"{e}.id = {end}");
        }

        Held found = new('n', Entity(e), $"{e}.id", $"{e}.type", $"{e}.properties");

        if (node.Name is { } called)
        {
            Find(called, found, search);
        }

        Has(node.Types, node.Properties, found.Type!, found.Properties!, search);
        path.Add($"jsonb_build_array({found.Json})");
        return found.Id!;
    }

    private void Has(IReadOnlyList<string> types, IReadOnlyList<KeyValuePair<string, CypherExpression>> values, string type, string properties, Search search)
    {
        if (types.Count > 0)
        {
            search.Where.Add($"{type} = any({Texts(types)})");
        }

        foreach ((string key, CypherExpression value) in values)
        {
            search.Where.Add(Known(value) is { } known && known.GetValueKind() is not (JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object)
                ? $"{properties} @> {Json(new JsonObject { [key] = known.DeepClone() })}"
                : $"{Property(properties, key)} = {Value(value).Json}");
        }
    }

    private string One(CypherRelation relation, string at, CypherNode to, Search search, List<string> path)
    {
        if (relation.Name is { } name && _scope.TryGetValue(name, out Held? _))
        {
            throw new CypherException($"“{name}” is the name of something already.");
        }

        string r = Next("r");
        search.From.Add((relation.Direction == 0 ? EitherWay : "knowledge_relation") + " " + r);
        search.Where.Add($"{r}.item_id = @item");
        (string near, string far) = relation.Direction switch { 0 => ("a", "b"), 1 => ("origin_id", "destination_id"), _ => ("destination_id", "origin_id") };
        search.Where.Add($"{r}.{near} = {at}");
        search.Taken.Add(($"{r}.id", false));
        Held found = new('r', Relation(r), $"{r}.id", $"{r}.type", $"{r}.properties");

        if (relation.Name is { } called)
        {
            Find(called, found, search);
        }

        Has(relation.Types, relation.Properties, found.Type!, found.Properties!, search);
        path.Add($"jsonb_build_array({found.Json})");
        return Node(to, search, $"{r}.{far}", path);
    }

    private string Way(CypherRelation relation, (int Fewest, int Most) steps, string at, CypherNode to, Search search, List<string> path)
    {
        string w = Next("w");
        (string near, string far) = relation.Direction switch { 0 => ("a", "b"), 1 => ("origin_id", "destination_id"), _ => ("destination_id", "origin_id") };
        Search each = new();
        Has(relation.Types, relation.Properties, "r.type", "r.properties", each);
        search.From.Add(
            $"lateral (with recursive g(n, at, taken, way) as (select 0, {at}, '{{}}'::uuid[], '[]'::jsonb "
            + $"union all select g.n + 1, r.{far}, g.taken || r.id, g.way || jsonb_build_array({Relation("r")}, {Entity("e")}) "
            + $"from g join {(relation.Direction == 0 ? EitherWay : "knowledge_relation")} r on r.{near} = g.at and r.item_id = @item join knowledge_entity e on e.id = r.{far} "
            + $"where g.n < {steps.Most.ToString(CultureInfo.InvariantCulture)} and r.id <> all(g.taken){string.Concat(each.Where.Select(c => " and " + c))}) "
            + $"select at, taken, way from g where n >= {steps.Fewest.ToString(CultureInfo.InvariantCulture)}) {w}");
        search.Taken.Add(($"{w}.taken", true));

        if (relation.Name is { } called)
        {
            Find(called, new Held('v', $"jsonb_path_query_array({w}.way, '$[*] ? (@.object == \"relationship\")')"), search);
        }

        // The last entity of the way is the one the pattern goes on from, and stands in the path once.
        path.Add($"case when jsonb_array_length({w}.way) = 0 then '[]'::jsonb else {w}.way - (jsonb_array_length({w}.way) - 1) end");
        List<string> rest = [];
        string end = Node(to, search, $"{w}.at", rest);
        path.Add($"case when jsonb_array_length({w}.way) = 0 then '[]'::jsonb else {rest[0]} end");
        return end;
    }

    // ------------------------------------------------------------------ what is given

    private (string From, IReadOnlyList<string> Names) Project(CypherProjection projection, string from)
    {
        List<CypherItem> items = [.. projection.Everything ? _scope.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => new CypherItem(new CypherVariable(k), k)) : [], .. projection.Items];

        if (items.Count == 0)
        {
            throw new CypherException("There is nothing to return.");
        }

        if (items.GroupBy(i => i.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new CypherException($"Two things are called “{twice.Key}”.");
        }

        bool aggregated = items.Any(i => Counts(i.Value)) || projection.Order.Any(o => Counts(o.By));
        List<string> columns = [], groups = [];
        Dictionary<string, Held> next = [], order = new(_scope);
        string name = Next("q");

        foreach (CypherItem item in items)
        {
            Said said = Value(item.Value);
            Held held = item.Value is CypherVariable v && _scope[v.Name].Kind != 'v' ? _scope[v.Name] : new Held('v', said.Json);
            List<string> made = [];

            foreach (string? part in projection.Final ? [held.Json] : new[] { held.Json, held.Id, held.Type, held.Properties })
            {
                if (part is null)
                {
                    continue;
                }

                string column = Next("c");
                made.Add($"{name}.{column}");
                columns.Add($"{part} {column}");

                if (aggregated && !Counts(item.Value))
                {
                    groups.Add(part);
                }
            }

            if (aggregated && held.Id is not null && projection.Final)
            {
                groups.AddRange([held.Id, held.Type!, held.Properties!]);
            }

            next[item.Name] = held.Kind == 'v' || projection.Final ? new Held('v', made[0]) : new Held(held.Kind, made[0], made[1], made[2], made[3]);
            order[item.Name] = held;
        }

        Dictionary<string, Held> before = _scope;
        _scope = order;
        string orders = string.Join(", ", projection.Order.Select(o => Value(o.By).Json + (o.Down ? " desc" : string.Empty)));
        _scope = [];
        string skip = projection.Skip is { } s ? $" offset {Whole(s, "SKIP")}" : string.Empty;
        string most = (_most + 1).ToString(CultureInfo.InvariantCulture);
        string limit = projection.Limit is { } l ? $" limit {(projection.Final ? $"least({Whole(l, "LIMIT")}, {most})" : Whole(l, "LIMIT"))}" : projection.Final ? $" limit {most}" : string.Empty;
        string text = $"select {(projection.Distinct ? "distinct " : string.Empty)}{string.Join(", ", columns)} from {from}"
            + (groups.Count == 0 ? string.Empty : $" group by {string.Join(", ", groups.Distinct())}")
            + (orders.Length == 0 ? string.Empty : $" order by {orders}") + limit + skip;

        if (projection.Final)
        {
            _scope = before;
            return ($"select {string.Join(", ", next.Values.Select(h => h.Json + "::text"))} from ({text}) {name}", [.. items.Select(i => i.Name)]);
        }

        _scope = next;
        string made2 = $"({text}) {name}";

        if (projection.Where is { } where)
        {
            made2 = $"(select * from {made2} where {Value(where).Holds}) {name}";
        }

        return (made2, []);
    }

    private string Whole(CypherExpression number, string word) =>
        Known(number) is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.Deserialize<decimal>() is >= 0 and <= 1000000000 and var n && n == decimal.Truncate(n)
            ? n.ToString("0", CultureInfo.InvariantCulture) : throw new CypherException($"{word} takes a whole number.");

    private static bool Counts(CypherExpression? e)
    {
        Deep();
        return Counted(e);
    }

    private static bool Counted(CypherExpression? e) => e switch
    {
        CypherCall c => Aggregates.Contains(c.Name) || c.Arguments.Any(Counts),
        CypherUnary u => Counts(u.Of),
        CypherBinary b => Counts(b.Left) || Counts(b.Right),
        CypherProperty p => Counts(p.Of),
        CypherIndex i => Counts(i.Of) || Counts(i.From) || Counts(i.To),
        CypherList l => l.Items.Any(Counts),
        CypherMap m => m.Entries.Any(x => Counts(x.Value)),
        CypherCase c => Counts(c.Of) || Counts(c.Otherwise) || c.Whens.Any(w => Counts(w.Key) || Counts(w.Value)),
        _ => false,
    };

    // ------------------------------------------------------------------ expressions

    private string Property(string properties, string key) => $"nullif({properties} -> {Text(key)}, 'null'::jsonb)";

    /// <summary>An expression as SQL. Some are written twice into what is around them, so how long they become is watched.</summary>
    private Said Value(CypherExpression e)
    {
        Deep();

        // The same bound on every machine: how much stack there is differs between them, and with it what was refused.
        if (++_nested > Deepest)
        {
            throw new CypherException("The query is too long. Reckon a part of it first, in a WITH.");
        }

        Said said = Written(e);
        _nested--;
        return said.Sql.Length > 100000 ? throw new CypherException("The query reckons too much in one place. Reckon a part of it first, in a WITH.") : said;
    }

    /// <summary>
    /// Refuses what is nested further than the stack goes. A stack that overflows takes the server with it, and no
    /// <c>catch</c> stands between.
    /// </summary>
    private static void Deep()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new CypherException("The query is too long. Reckon a part of it first, in a WITH.");
        }
    }

    private Said Written(CypherExpression e)
    {
        switch (e)
        {
            case CypherLiteral l:
                return new(Json(l.Value));
            case CypherParameter p:
                return new(_given.TryGetValue(p.Name, out JsonNode? given) ? Json(given) : throw new CypherException($"${p.Name} has no value: give it one beside the query."));
            case CypherVariable v:
                return new(_scope.TryGetValue(v.Name, out Held? held) ? held.Json : throw Unknown(v.Name));
            case CypherProperty { Of: CypherVariable v } p when _scope.TryGetValue(v.Name, out Held? thing) && thing.Properties is { } properties:
                return new(Property(properties, p.Key));
            case CypherProperty p:
                return new($"kg_property({Value(p.Of).Json}, {Text(p.Key)})");
            case CypherIndex { Slice: true } i:
                return new($"kg_slice({Value(i.Of).Json}, {(i.From is null ? "null" : Number(i.From))}, {(i.To is null ? "null" : Number(i.To))})");
            case CypherIndex i:
                return new($"kg_at({Value(i.Of).Json}, {Value(i.From!).Json})");
            case CypherList l:
                return new($"jsonb_build_array({string.Join(", ", l.Items.Select(x => Value(x).Json))})");
            case CypherMap m:
                return new($"jsonb_build_object({string.Join(", ", m.Entries.Select(x => $"{Text(x.Key)}, {Value(x.Value).Json}"))})");
            case CypherExists x:
                return new(Exists(x.Pattern), true);
            case CypherCase c:
                return Case(c);
            case CypherUnary { Operator: "NOT" } u:
                return new($"(not {Value(u.Of).Holds})", true);
            case CypherUnary { Operator: "-" } u:
                return new($"to_jsonb(-{Number(u.Of)})");
            case CypherUnary u:
                return new($"({Value(u.Of).Json} {u.Operator.ToLowerInvariant()})", true);
            case CypherBinary b:
                return Binary(b);
            case CypherCall c:
                return Call(c);
            default:
                throw new CypherException("The query has an expression that is not answered here.");
        }
    }

    private CypherException Unknown(string name) => new(_scope.Count == 0 ? $"Nothing is called “{name}” here."
        : $"Nothing is called “{name}” here. The names are {string.Join(", ", _scope.Keys.Take(12))}.");

    private string Number(CypherExpression e) => $"kg_number({Value(e).Json})";

    private string Words(CypherExpression e) => $"kg_text({Value(e).Json})";

    private string Exists(CypherPattern pattern)
    {
        Dictionary<string, Held> outer = _scope;
        _scope = new(outer);
        Search search = new();
        Look(pattern, search);
        Once(search);
        _scope = outer;
        return $"exists (select 1{(search.From.Count == 0 ? string.Empty : " from " + string.Join(" cross join ", search.From))} where {string.Join(" and ", search.Where)})";
    }

    private Said Case(CypherCase c)
    {
        StringBuilder text = new("(case");
        string? of = c.Of is null ? null : Value(c.Of).Json;

        foreach ((CypherExpression when, CypherExpression then) in c.Whens)
        {
            text.Append(CultureInfo.InvariantCulture, $" when {(of is null ? Value(when).Holds : $"{of} = {Value(when).Json}")} then {Value(then).Json}");
        }

        return new(text.Append(CultureInfo.InvariantCulture, $" else {(c.Otherwise is null ? "null::jsonb" : Value(c.Otherwise).Json)} end)").ToString());
    }

    private Said Binary(CypherBinary b)
    {
        switch (b.Operator)
        {
            case "AND":
                return new($"({Value(b.Left).Holds} and {Value(b.Right).Holds})", true);
            case "OR":
                return new($"({Value(b.Left).Holds} or {Value(b.Right).Holds})", true);
            case "XOR":
                return new($"({Value(b.Left).Holds} <> {Value(b.Right).Holds})", true);
            case "=" or "<>":
                return new($"({Value(b.Left).Json} {b.Operator} {Value(b.Right).Json})", true);
            case "<" or "<=" or ">" or ">=":
                return new($"(kg_compare({Value(b.Left).Json}, {Value(b.Right).Json}) {b.Operator} 0)", true);
            case "=~":
                return new($"({Words(b.Left)} ~ ('^(?:' || {Words(b.Right)} || ')$'))", true);
            case "IN":
                return new($"kg_in({Value(b.Left).Json}, {Value(b.Right).Json})", true);
            case "CONTAINS":
                return new($"(strpos({Words(b.Left)}, {Words(b.Right)}) > 0)", true);
            case "STARTS WITH":
                return new($"starts_with({Words(b.Left)}, {Words(b.Right)})", true);
            case "ENDS WITH":
                return new($"(right({Words(b.Left)}, length({Words(b.Right)})) = {Words(b.Right)})", true);
            case "+":
                return new($"kg_add({Value(b.Left).Json}, {Value(b.Right).Json})");
            default:
                return new($"kg_reckon({Text(b.Operator)}, {Number(b.Left)}, {Number(b.Right)})");
        }
    }

    private Said Call(CypherCall c)
    {
        CypherExpression One() => c.Arguments.Count == 1 ? c.Arguments[0] : throw new CypherException($"{c.Name} takes one thing in its brackets.");

        void Take(int fewest, int most)
        {
            if (c.Arguments.Count < fewest || c.Arguments.Count > most)
            {
                throw new CypherException($"{c.Name} takes {(fewest == most ? $"{fewest}" : $"{fewest} to {most}")} things in its brackets.");
            }
        }

        Held? named = c.Arguments.Count == 1 && c.Arguments[0] is CypherVariable v && _scope.TryGetValue(v.Name, out Held? found) ? found : null;
        string distinct = c.Distinct ? "distinct " : string.Empty;

        if (c.Distinct && !Aggregates.Contains(c.Name))
        {
            throw new CypherException($"{c.Name} does not take DISTINCT.");
        }

        if (Aggregates.Contains(c.Name) && c.Arguments.Any(Counts))
        {
            throw new CypherException($"{c.Name} cannot stand around another count, sum or list.");
        }

        switch (c.Name)
        {
            case "count":
                return new(c.Star ? "to_jsonb(count(*))" : $"to_jsonb(count({distinct}{named?.Id ?? Value(One()).Json}))");
            case "sum":
                return new($"to_jsonb(coalesce(sum({distinct}{Number(One())}), 0))");
            case "avg":
                return new($"to_jsonb(kg_tidy(avg({distinct}{Number(One())})))");
            case "min" or "max":
                string of = Value(One()).Json;
                return new($"((array_agg({of} order by {of}{(c.Name == "max" ? " desc" : string.Empty)}) filter (where {of} is not null))[1])");
            case "collect":
                string each = Value(One()).Json;
                return new($"coalesce(jsonb_agg({distinct}{each}) filter (where {each} is not null), '[]'::jsonb)");
            case "id" or "elementid":
                return new(named?.Id is { } id ? $"to_jsonb({id})" : $"({Value(One()).Json} -> 'id')");
            case "type":
                return new(named is { Kind: 'r' } ? $"to_jsonb({named.Type})" : $"({Value(One()).Json} -> 'type')");
            case "labels":
                return new(named is { Kind: 'n' } ? $"case when {named.Type} is not null then jsonb_build_array({named.Type}) end" : $"jsonb_build_array({Value(One()).Json} -> 'type')");
            case "properties":
                return new(named?.Properties ?? $"kg_properties({Value(One()).Json})");
            case "keys":
                return new($"kg_keys({named?.Properties ?? $"kg_properties({Value(One()).Json})"})");
            case "exists":
                return new($"({Value(One()).Json} is not null)", true);
            case "nodes" or "relationships" or "rels":
                return new($"jsonb_path_query_array({Value(One()).Json} -> 'path', '$[*] ? (@.object == \"{(c.Name == "nodes" ? "entity" : "relationship")}\")')");
            case "length" or "size":
                return new($"kg_size({Value(One()).Json})");
            case "coalesce":
                Take(1, 50);
                return new($"coalesce({string.Join(", ", c.Arguments.Select(a => Value(a).Json))})");
            case "tolower" or "lower":
                return new($"to_jsonb(lower({Words(One())}))");
            case "toupper" or "upper":
                return new($"to_jsonb(upper({Words(One())}))");
            case "trim" or "ltrim" or "rtrim":
                return new($"to_jsonb({(c.Name == "trim" ? "btrim" : c.Name)}({Words(One())}))");
            case "left" or "right":
                Take(2, 2);
                return new($"to_jsonb({c.Name}({Words(c.Arguments[0])}, greatest({Number(c.Arguments[1])}, 0)::integer))");
            case "substring":
                Take(2, 3);
                return new($"to_jsonb(substr({Words(c.Arguments[0])}, greatest({Number(c.Arguments[1])}, 0)::integer + 1{(c.Arguments.Count == 3 ? $", greatest({Number(c.Arguments[2])}, 0)::integer" : string.Empty)}))");
            case "replace":
                Take(3, 3);
                return new($"to_jsonb(replace({Words(c.Arguments[0])}, {Words(c.Arguments[1])}, {Words(c.Arguments[2])}))");
            case "split":
                Take(2, 2);
                return new($"to_jsonb(string_to_array({Words(c.Arguments[0])}, {Words(c.Arguments[1])}))");
            case "tostring":
                return new($"to_jsonb({Value(One()).Json} #>> '{{}}')");
            case "tointeger" or "tofloat":
                return new($"kg_to_number({Value(One()).Json}, {(c.Name == "tointeger" ? "true" : "false")})");
            case "abs" or "ceil" or "floor" or "sign":
                return new($"to_jsonb({c.Name}({Number(One())}))");
            case "round":
                Take(1, 2);
                return new($"to_jsonb(round({Number(c.Arguments[0])}, {(c.Arguments.Count == 2 ? $"least(greatest({Number(c.Arguments[1])}, 0), 20)::integer" : "0")}))");
            case "sqrt":
                return new($"to_jsonb(kg_tidy(sqrt(case when {Number(One())} >= 0 then {Number(One())} end)))");
            case "head":
                return new($"kg_at({Value(One()).Json}, '0'::jsonb)");
            case "last":
                return new($"kg_at({Value(One()).Json}, '-1'::jsonb)");
            case "date" or "datetime" or "localdatetime":
                return c.Arguments.Count == 0 ? new(c.Name == "date" ? "to_jsonb(current_date)" : "to_jsonb(to_char(now() at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'))") : Value(One());
            case "inbox":
                Take(5, 5);
                return new($"kg_in_box({Value(c.Arguments[0]).Json}, {string.Join(", ", c.Arguments.Skip(1).Select(Number))})", true);
            default:
                throw new CypherException($"{c.Name}(…) is not a function that is answered here.");
        }
    }
}
