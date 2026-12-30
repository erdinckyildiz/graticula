using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Catalog;

namespace Graticula.Providers.PostGis;

/// <summary>
/// What a join view reads, in the importer's words — ADR-368: two hosted tables and how their rows meet.
/// </summary>
/// <remarks>
/// <b>No name here is trusted.</b> Every column was checked against the tables' own columns by the caller and is quoted
/// again here, and there are no values: a join holds columns equal and nothing else.
/// </remarks>
/// <param name="Table">The joined table, in the hosted schema.</param>
/// <param name="JoinIdentity">Its integer identity.</param>
/// <param name="Inner">Whether a feature without a match is left out.</param>
/// <param name="Mode"><c>first</c>, <c>statistics</c> or <c>all</c>.</param>
/// <param name="On">Target column and joined column, held equal.</param>
/// <param name="TargetColumns">The target's columns to show, its identity and geometry among them.</param>
/// <param name="Columns">The joined columns to show, and the name each has in the view.</param>
/// <param name="Order">For <c>first</c>: joined columns, and whether each is largest first.</param>
/// <param name="Statistics">
/// For <c>statistics</c>: the number of matches first (<see cref="CountOfRows"/>), then a function from
/// <see cref="Functions"/>, a joined column and a name for each figure.
/// </param>
public sealed record PostGisJoin(
    string Table,
    string JoinIdentity,
    bool Inner,
    string Mode,
    IReadOnlyList<(string Target, string Join)> On,
    IReadOnlyList<string> TargetColumns,
    IReadOnlyList<(string Name, string As)> Columns,
    IReadOnlyList<(string Column, bool Descending)> Order,
    IReadOnlyList<(string Function, string Column, string As)> Statistics)
{
    /// <summary>The figure that counts the matching rows, which names no column.</summary>
    public const string CountOfRows = "rows";

    /// <summary>The figures a joined column can be summarised by.</summary>
    public static readonly IReadOnlyDictionary<string, string> Functions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sum"] = "sum", ["avg"] = "avg", ["min"] = "min", ["max"] = "max", ["stddev"] = "stddev_samp", ["count"] = "count",
    };

    /// <summary>The largest identity on either side of an <c>all</c> join whose row numbers a JavaScript client reads exactly.</summary>
    public const long LargestPaired = 94_906_264;

    /// <summary>The query the view is made of, its columns and <c>xmin</c>.</summary>
    /// <param name="targetTable">The target's table, qualified and quoted.</param>
    /// <param name="joinTable">The joined table, qualified and quoted.</param>
    /// <param name="identityColumn">The target's integer identity.</param>
    /// <returns>A select without a trailing semicolon.</returns>
    /// <remarks>
    /// <para>
    /// <b><c>first</c> and <c>statistics</c> are laterals over an index</b>, not a join that is then thinned: the target's
    /// rows stay one each by construction, so its identity stays unique whatever is added to the joined table tomorrow, and
    /// a box or an identity asked of the view reaches the target's own index before any match is looked for.
    /// </para>
    /// <para>
    /// <b><c>all</c> repeats a feature, so the feature's own identity cannot name a row.</b> A row number over the whole
    /// join would, at the price of computing the whole join for every tile and of every number moving when a row is added.
    /// The two identities paired (Szudzik's pairing: unique, and no larger than the square of the larger one) name the same
    /// row for as long as both rows are there; a feature without a match pairs with zero, which no identity is.
    /// </para>
    /// </remarks>
    public string Sql(string targetTable, string joinTable, string identityColumn)
    {
        static string Q(string name) => LayerDefinition.Quote(name);
        string on = string.Join(" and ", On.Select(p => $"j.{Q(p.Join)} = t.{Q(p.Target)}"));
        string id = Q(identityColumn);

        IEnumerable<string> own = TargetColumns.Select(c =>
            Mode == "all" && string.Equals(c, identityColumn, StringComparison.Ordinal) ? $"{Paired(id, Q(JoinIdentity))} as {id}" : $"t.{Q(c)}");

        if (Mode == "all")
        {
            return $"select {string.Join(", ", own.Concat(Columns.Select(c => $"j.{Q(c.Name)} as {Q(c.As)}")))}, t.xmin as xmin "
                + $"from {targetTable} t {(Inner ? "join" : "left join")} {joinTable} j on {on}";
        }

        if (Mode == "statistics")
        {
            // A figure reads as a number a client knows: PostgreSQL's own sum of integers and avg are numeric, whose digits
            // no field type here carries.
            IEnumerable<string> figures = Statistics.Select(s => s.Function switch
            {
                CountOfRows => $"count(*)::integer as {Q(s.As)}",
                "count" => $"count(j.{Q(s.Column)})::integer as {Q(s.As)}",
                "sum" or "avg" or "stddev" => $"{Functions[s.Function]}(j.{Q(s.Column)})::double precision as {Q(s.As)}",
                _ => $"{Functions[s.Function]}(j.{Q(s.Column)}) as {Q(s.As)}",
            });
            IEnumerable<string> shown = Statistics.Select(s => $"m.{Q(s.As)}");
            string counted = Statistics.First(s => s.Function == CountOfRows).As;

            return $"select {string.Join(", ", own.Concat(shown))}, t.xmin as xmin from {targetTable} t "
                + $"cross join lateral (select {string.Join(", ", figures)} from {joinTable} j where {on}) m"
                + (Inner ? $" where m.{Q(counted)} > 0" : string.Empty);
        }

        string order = string.Join(", ", Order.Select(o => $"j.{Q(o.Column)} {(o.Descending ? "desc nulls last" : "asc nulls last")}")
            .Append($"j.{Q(JoinIdentity)}"));
        string columns = Columns.Count == 0 ? "1 as matched" : string.Join(", ", Columns.Select(c => $"j.{Q(c.Name)} as {Q(c.As)}"));

        return $"select {string.Join(", ", own.Concat(Columns.Select(c => $"m.{Q(c.As)}")))}, t.xmin as xmin from {targetTable} t "
            + $"{(Inner ? "join" : "left join")} lateral (select {columns} from {joinTable} j where {on} order by {order} limit 1) m on true";
    }

    /// <summary>Whether any row of one table meets one of the other.</summary>
    /// <param name="targetTable">The view's own table, quoted.</param>
    /// <param name="joinTable">The joined one, quoted.</param>
    /// <returns>The question.</returns>
    public string MatchesSql(string targetTable, string joinTable) =>
        $"select exists (select 1 from {targetTable} t join {joinTable} j on "
        + string.Join(" and ", On.Select(p => $"j.{LayerDefinition.Quote(p.Join)} = t.{LayerDefinition.Quote(p.Target)}")) + ")";

    private static string Paired(string target, string join)
    {
        string a = $"t.{target}::bigint", b = $"coalesce(j.{join}, 0)::bigint";
        return $"case when {a} >= {b} then {a} * {a} + {a} + {b} else {b} * {b} + {a} end";
    }
}
