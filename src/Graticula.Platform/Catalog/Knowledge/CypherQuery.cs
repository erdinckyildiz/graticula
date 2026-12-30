using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Graticula.Platform.Catalog.Knowledge;

/// <summary>A query that is not one, or that asks for what is not answered here. Its message is for the person who wrote it.</summary>
public sealed class CypherException : System.Exception
{
    /// <summary>With no words.</summary>
    public CypherException()
    {
    }

    /// <summary>With what is wrong.</summary>
    /// <param name="message">What is wrong.</param>
    public CypherException(string message)
        : base(message)
    {
    }

    /// <summary>With what is wrong and what led to it.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="innerException">What led to it.</param>
    public CypherException(string message, System.Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>An expression of a query.</summary>
public abstract record CypherExpression;

/// <summary>A value written in the query.</summary>
/// <param name="Value">It, or null.</param>
public sealed record CypherLiteral(JsonNode? Value) : CypherExpression;

/// <summary><c>$name</c>, given beside the query.</summary>
/// <param name="Name">Its name.</param>
public sealed record CypherParameter(string Name) : CypherExpression;

/// <summary>A name the query gave something.</summary>
/// <param name="Name">The name.</param>
public sealed record CypherVariable(string Name) : CypherExpression;

/// <summary><c>of.key</c>.</summary>
/// <param name="Of">Whose.</param>
/// <param name="Key">Which.</param>
public sealed record CypherProperty(CypherExpression Of, string Key) : CypherExpression;

/// <summary><c>of[at]</c> or <c>of[from..to]</c>.</summary>
/// <param name="Of">The list or map.</param>
/// <param name="From">The place, or where the part begins.</param>
/// <param name="To">Where the part ends.</param>
/// <param name="Slice">Whether it is a part.</param>
public sealed record CypherIndex(CypherExpression Of, CypherExpression? From, CypherExpression? To, bool Slice) : CypherExpression;

/// <summary><c>[a, b]</c>.</summary>
/// <param name="Items">What is in it.</param>
public sealed record CypherList(IReadOnlyList<CypherExpression> Items) : CypherExpression;

/// <summary><c>{a: 1}</c>.</summary>
/// <param name="Entries">What is in it.</param>
public sealed record CypherMap(IReadOnlyList<KeyValuePair<string, CypherExpression>> Entries) : CypherExpression;

/// <summary>A function.</summary>
/// <param name="Name">Its name, in small letters.</param>
/// <param name="Distinct">Whether each value is taken once.</param>
/// <param name="Star">Whether it is <c>count(*)</c>.</param>
/// <param name="Arguments">What it is given.</param>
public sealed record CypherCall(string Name, bool Distinct, bool Star, IReadOnlyList<CypherExpression> Arguments) : CypherExpression;

/// <summary><c>NOT x</c>, <c>-x</c>, <c>x IS NULL</c>, <c>x IS NOT NULL</c>.</summary>
/// <param name="Operator">Which.</param>
/// <param name="Of">Of what.</param>
public sealed record CypherUnary(string Operator, CypherExpression Of) : CypherExpression;

/// <summary>Two expressions and what stands between them.</summary>
/// <param name="Operator">What stands between them, in capitals.</param>
/// <param name="Left">The first.</param>
/// <param name="Right">The second.</param>
public sealed record CypherBinary(string Operator, CypherExpression Left, CypherExpression Right) : CypherExpression;

/// <summary><c>CASE … END</c>.</summary>
/// <param name="Of">What is compared, or null.</param>
/// <param name="Whens">Each case and its value.</param>
/// <param name="Otherwise">The value of no case.</param>
public sealed record CypherCase(CypherExpression? Of, IReadOnlyList<KeyValuePair<CypherExpression, CypherExpression>> Whens, CypherExpression? Otherwise) : CypherExpression;

/// <summary>Whether a pattern is found.</summary>
/// <param name="Pattern">The pattern.</param>
public sealed record CypherExists(CypherPattern Pattern) : CypherExpression;

/// <summary><c>(name:Type {key: value})</c>.</summary>
/// <param name="Name">What the query calls it, or null.</param>
/// <param name="Types">Its types; one of them is enough.</param>
/// <param name="Properties">The values it has.</param>
public sealed record CypherNode(string? Name, IReadOnlyList<string> Types, IReadOnlyList<KeyValuePair<string, CypherExpression>> Properties);

/// <summary><c>-[name:TYPE*1..3 {key: value}]-&gt;</c>.</summary>
/// <param name="Name">What the query calls it, or null.</param>
/// <param name="Types">Its types; one of them is enough.</param>
/// <param name="Properties">The values it has.</param>
/// <param name="Direction">1 to the right, -1 to the left, 0 either way.</param>
/// <param name="Steps">Fewest and most relationships, or null for one.</param>
public sealed record CypherRelation(
    string? Name, IReadOnlyList<string> Types, IReadOnlyList<KeyValuePair<string, CypherExpression>> Properties, int Direction, (int Fewest, int Most)? Steps);

/// <summary>Entities and the relationships between them.</summary>
/// <param name="Name">What the query calls the whole path, or null.</param>
/// <param name="Nodes">The entities.</param>
/// <param name="Relations">The relationships, one fewer.</param>
public sealed record CypherPattern(string? Name, IReadOnlyList<CypherNode> Nodes, IReadOnlyList<CypherRelation> Relations);

/// <summary>A clause.</summary>
public abstract record CypherClause;

/// <summary><c>MATCH</c> and <c>OPTIONAL MATCH</c>.</summary>
/// <param name="Optional">Whether the row stays when nothing is found.</param>
/// <param name="Patterns">What is looked for.</param>
/// <param name="Where">What must hold.</param>
public sealed record CypherMatch(bool Optional, IReadOnlyList<CypherPattern> Patterns, CypherExpression? Where) : CypherClause;

/// <summary><c>UNWIND list AS name</c>.</summary>
/// <param name="List">The list.</param>
/// <param name="Name">What each of it is called.</param>
public sealed record CypherUnwind(CypherExpression List, string Name) : CypherClause;

/// <summary>One thing a query gives.</summary>
/// <param name="Value">The thing.</param>
/// <param name="Name">What it is called.</param>
public sealed record CypherItem(CypherExpression Value, string Name);

/// <summary><c>WITH</c> and <c>RETURN</c>.</summary>
/// <param name="Final">Whether it is <c>RETURN</c>.</param>
/// <param name="Distinct">Whether each row is given once.</param>
/// <param name="Everything">Whether every name is given, before the items.</param>
/// <param name="Items">What is given.</param>
/// <param name="Order">In which order, and whether downwards.</param>
/// <param name="Skip">How many are left out first.</param>
/// <param name="Limit">How many are given.</param>
/// <param name="Where">What must hold of a row that goes on.</param>
public sealed record CypherProjection(
    bool Final, bool Distinct, bool Everything, IReadOnlyList<CypherItem> Items, IReadOnlyList<(CypherExpression By, bool Down)> Order,
    CypherExpression? Skip, CypherExpression? Limit, CypherExpression? Where) : CypherClause;

/// <summary>A query that reads, in the part of openCypher that is answered here — ADR-388 §5.4.</summary>
/// <param name="Clauses">Its clauses, the last of which is <c>RETURN</c>.</param>
/// <param name="Types">The types of entity and relationship it names.</param>
/// <param name="Properties">The properties it names.</param>
public sealed record CypherQuery(IReadOnlyList<CypherClause> Clauses, IReadOnlyCollection<string> Types, IReadOnlyCollection<string> Properties)
{
    /// <summary>The most relationships one pattern may follow in a row.</summary>
    public const int Farthest = 10;

    /// <summary>The longest query, in characters.</summary>
    public const int Longest = 20000;

    /// <summary>Reads a query.</summary>
    /// <param name="text">What somebody wrote.</param>
    /// <returns>It.</returns>
    /// <exception cref="CypherException">It is not a query that is answered here.</exception>
    public static CypherQuery Parse(string text) => new CypherParser(text).Query();
}
