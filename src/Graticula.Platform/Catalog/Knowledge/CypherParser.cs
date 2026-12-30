using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Graticula.Platform.Catalog.Knowledge;

/// <summary>Reads the part of openCypher 9 that only asks. What changes the graph is refused by name, so that nobody looks for a mistake.</summary>
internal sealed class CypherParser
{
    private const int Deepest = 100;
    private const int MostWords = 2000;

    private static readonly HashSet<string> Clauses = new(StringComparer.OrdinalIgnoreCase) { "MATCH", "OPTIONAL", "UNWIND", "WITH", "RETURN", "WHERE", "ORDER", "SKIP", "LIMIT", "UNION" };
    private static readonly HashSet<string> Writes = new(StringComparer.OrdinalIgnoreCase) { "CREATE", "MERGE", "SET", "DELETE", "DETACH", "REMOVE", "FOREACH", "LOAD", "DROP" };

    private readonly record struct Token(char Kind, string Text, int At);

    private readonly string _text;
    private readonly List<Token> _tokens = [];
    private int _next;
    private int _depth;

    // What the query names of the graph, and the names of its own objects, which are nothing of the graph's.
    private readonly HashSet<string> _types = [], _keys = [], _entries = [];

    public CypherParser(string text)
    {
        _text = text ?? string.Empty;

        if (_text.Length > CypherQuery.Longest)
        {
            throw new CypherException("The query is too long.");
        }

        Read();
    }

    // ------------------------------------------------------------------ words

    /// <summary>Kinds: <c>w</c>ord, <c>q</c>uoted name, <c>s</c>tring, <c>n</c>umber, <c>p</c>arameter, <c>o</c>perator, <c>e</c>nd.</summary>
    private void Read()
    {
        int i = 0;

        while (i < _text.Length)
        {
            char c = _text[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < _text.Length && _text[i + 1] == '/')
            {
                while (i < _text.Length && _text[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && i + 1 < _text.Length && _text[i + 1] == '*')
            {
                int end = _text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? throw Wrong("A comment is not closed", i) : end + 2;
            }
            else if (char.IsLetter(c) || c == '_')
            {
                int from = i;
                i = WordEnd(i);
                _tokens.Add(new Token('w', _text[from..i], from));
            }
            else if (c == '$')
            {
                int from = ++i;
                i = WordEnd(i);
                _tokens.Add(i == from ? throw Wrong("A parameter has no name", from) : new Token('p', _text[from..i], from - 1));
            }
            else if (c == '`')
            {
                int end = _text.IndexOf('`', i + 1);
                _tokens.Add(end < 0 ? throw Wrong("A name in ` is not closed", i) : new Token('q', _text[(i + 1)..end], i));
                i = end + 1;
            }
            else if (c is '\'' or '"')
            {
                i = Quoted(i, c);
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < _text.Length && char.IsAsciiDigit(_text[i + 1])))
            {
                i = Number(i);
            }
            else
            {
                string two = i + 1 < _text.Length ? _text.Substring(i, 2) : string.Empty;
                string op = two is "<>" or "<=" or ">=" or "=~" or ".." ? two : c.ToString();

                if (op.Length == 1 && !"()[]{}<>=+-*/%^,.:|;".Contains(c, StringComparison.Ordinal))
                {
                    throw Wrong($"“{c}” has no meaning here", i);
                }

                _tokens.Add(new Token('o', op, i));
                i += op.Length;
            }
        }

        // A row of 1 + 1 + 1 is as deep a tree as it is long, and everything after this walks it.
        if (_tokens.Count > MostWords)
        {
            throw new CypherException("The query is too long. Give a long list as a parameter.");
        }

        _tokens.Add(new Token('e', string.Empty, _text.Length));
    }

    private int WordEnd(int i)
    {
        while (i < _text.Length && (char.IsLetterOrDigit(_text[i]) || _text[i] == '_'))
        {
            i++;
        }

        return i;
    }

    private int Quoted(int from, char mark)
    {
        StringBuilder said = new();
        int i = from + 1;

        for (; i < _text.Length && _text[i] != mark; i++)
        {
            if (_text[i] != '\\' || i + 1 >= _text.Length)
            {
                said.Append(_text[i]);
                continue;
            }

            i++;

            if (_text[i] == 'u' && i + 4 < _text.Length && ushort.TryParse(_text.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
            {
                said.Append((char)code);
                i += 4;
                continue;
            }

            said.Append(_text[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', char other => other });
        }

        if (i >= _text.Length)
        {
            throw Wrong("A text is not closed", from);
        }

        _tokens.Add(new Token('s', said.ToString(), from));
        return i + 1;
    }

    private int Number(int from)
    {
        int i = from;

        while (i < _text.Length && char.IsAsciiDigit(_text[i]))
        {
            i++;
        }

        // "1..3" is a span, and its first point is not a decimal one.
        if (i < _text.Length && _text[i] == '.' && i + 1 < _text.Length && char.IsAsciiDigit(_text[i + 1]))
        {
            i++;

            while (i < _text.Length && char.IsAsciiDigit(_text[i]))
            {
                i++;
            }
        }

        if (i < _text.Length && _text[i] is 'e' or 'E')
        {
            int mark = i + 1;
            mark += mark < _text.Length && _text[mark] is '+' or '-' ? 1 : 0;

            if (mark < _text.Length && char.IsAsciiDigit(_text[mark]))
            {
                for (i = mark; i < _text.Length && char.IsAsciiDigit(_text[i]); i++)
                {
                }
            }
        }

        _tokens.Add(new Token('n', _text[from..i], from));
        return i;
    }

    private static CypherException Wrong(string what, int at) => new($"{what}, at character {at + 1}.");

    private Token Now => _tokens[_next];

    private Token After => _tokens[Math.Min(_next + 1, _tokens.Count - 1)];

    private CypherException Unread(string wanted) => Now.Kind == 'e' ? new CypherException($"The query ends where {wanted} should be.")
        : Wrong($"“{Now.Text}” is where {wanted} should be", Now.At);

    private bool IsWord(string word) => Now.Kind == 'w' && Now.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    private bool Is(string op) => Now.Kind == 'o' && Now.Text == op;

    private bool Word(string word)
    {
        if (!IsWord(word))
        {
            return false;
        }

        _next++;
        return true;
    }

    private bool Op(string op)
    {
        if (!Is(op))
        {
            return false;
        }

        _next++;
        return true;
    }

    private void Must(string op)
    {
        if (!Op(op))
        {
            throw Unread($"“{op}”");
        }
    }

    private void MustWord(string word)
    {
        if (!Word(word))
        {
            throw Unread(word);
        }
    }

    private string Name(string wanted)
    {
        if (Now.Kind is not ('w' or 'q') || Now.Text.Length == 0)
        {
            throw Unread(wanted);
        }

        return _tokens[_next++].Text;
    }

    // ------------------------------------------------------------------ clauses

    public CypherQuery Query()
    {
        List<CypherClause> clauses = [];

        while (true)
        {
            if (Word("OPTIONAL"))
            {
                MustWord("MATCH");
                clauses.Add(Match(optional: true));
            }
            else if (Word("MATCH"))
            {
                clauses.Add(Match(optional: false));
            }
            else if (Word("UNWIND"))
            {
                CypherExpression list = Expression();
                MustWord("AS");
                clauses.Add(new CypherUnwind(list, Name("a name")));
            }
            else if (Word("WITH"))
            {
                clauses.Add(Projection(final: false));
            }
            else if (Word("RETURN"))
            {
                clauses.Add(Projection(final: true));
                Op(";");

                if (IsWord("UNION"))
                {
                    throw new CypherException("UNION is not answered here: ask the two queries one after the other.");
                }

                return Now.Kind == 'e' ? new CypherQuery(clauses, _types, [.. _keys.Except(_entries)]) : throw Unread("the end");
            }
            else if (Now.Kind == 'w' && Writes.Contains(Now.Text))
            {
                throw new CypherException($"A query only reads, so {Now.Text.ToUpperInvariant()} is not answered here. Entities and relationships are changed in the graph's page.");
            }
            else if (IsWord("CALL"))
            {
                throw new CypherException("CALL is not answered here.");
            }
            else
            {
                throw clauses.Count == 0 && Now.Kind == 'e' ? new CypherException("Write a query, such as MATCH (n) RETURN n LIMIT 10.")
                    : Unread(clauses.Count == 0 ? "MATCH" : "MATCH, WITH or RETURN");
            }

            if (clauses.Count > 40)
            {
                throw new CypherException("The query has too many parts.");
            }
        }
    }

    private CypherMatch Match(bool optional)
    {
        List<CypherPattern> patterns = [];

        do
        {
            patterns.Add(Pattern(named: true));
        }
        while (Op(","));

        return new CypherMatch(optional, patterns, Word("WHERE") ? Expression() : null);
    }

    private CypherProjection Projection(bool final)
    {
        bool distinct = Word("DISTINCT"), everything = Op("*");
        List<CypherItem> items = [];

        if (!everything || Op(","))
        {
            do
            {
                int from = Now.At;
                CypherExpression value = Expression();
                int to = Now.At;
                string? name = Word("AS") ? Name("a name") : value is CypherVariable v ? v.Name : null;

                if (name is null && !final)
                {
                    throw new CypherException($"Give “{_text[from..to].Trim()}” a name with AS: what goes on has to have one.");
                }

                name ??= _text[from..to].Trim();

                if (items.Any(i => i.Name == name))
                {
                    throw new CypherException($"Two things are called “{name}”.");
                }

                items.Add(new CypherItem(value, name));
            }
            while (Op(","));
        }

        List<(CypherExpression, bool)> order = [];

        if (Word("ORDER"))
        {
            MustWord("BY");

            do
            {
                CypherExpression by = Expression();
                bool down = Word("DESC") || Word("DESCENDING");

                if (!down)
                {
                    _ = Word("ASC") || Word("ASCENDING");
                }

                order.Add((by, down));
            }
            while (Op(","));
        }

        CypherExpression? skip = Word("SKIP") ? Expression() : null, limit = Word("LIMIT") ? Expression() : null;
        return new CypherProjection(final, distinct, everything, items, order, skip, limit, !final && Word("WHERE") ? Expression() : null);
    }

    // ------------------------------------------------------------------ patterns

    private CypherPattern Pattern(bool named)
    {
        string? name = null;

        if (named && Now.Kind is 'w' or 'q' && After is { Kind: 'o', Text: "=" })
        {
            name = Name("a name");
            Must("=");
        }

        if (Now.Kind == 'w' && After is { Kind: 'o', Text: "(" })
        {
            throw new CypherException($"{Now.Text} is not answered here. The shortest way between two entities is found in the graph's page.");
        }

        List<CypherNode> nodes = [Node()];
        List<CypherRelation> relations = [];

        while (Is("-") || (Is("<") && After is { Kind: 'o', Text: "-" }))
        {
            relations.Add(Relation());
            nodes.Add(Node());

            if (relations.Count > 20)
            {
                throw new CypherException("A pattern has at most 20 relationships.");
            }
        }

        return new CypherPattern(name, nodes, relations);
    }

    private CypherNode Node()
    {
        Must("(");
        string? name = Now.Kind is 'w' or 'q' ? Name("a name") : null;
        List<string> types = Types();
        IReadOnlyList<KeyValuePair<string, CypherExpression>> properties = Is("{") ? Entries() : [];
        Must(")");
        _keys.UnionWith(properties.Select(p => p.Key));
        return new CypherNode(name, types, properties);
    }

    private List<string> Types()
    {
        List<string> types = [];

        if (Op(":"))
        {
            do
            {
                _ = Op(":");
                types.Add(Name("a type"));
                _types.Add(types[^1]);
            }
            while (Op("|"));

            if (Is(":"))
            {
                throw new CypherException("An entity has one type here. For either of two, put a vertical bar between them.");
            }
        }

        return types;
    }

    private CypherRelation Relation()
    {
        bool left = Op("<"), right = false;
        Must("-");
        string? name = null;
        List<string> types = [];
        IReadOnlyList<KeyValuePair<string, CypherExpression>> properties = [];
        (int, int)? steps = null;

        if (Op("["))
        {
            name = Now.Kind is 'w' or 'q' ? Name("a name") : null;
            types = Types();
            steps = Op("*") ? Steps() : null;
            properties = Is("{") ? Entries() : [];
            Must("]");
        }

        Must("-");
        right = Op(">");
        _keys.UnionWith(properties.Select(p => p.Key));
        return new CypherRelation(name, types, properties, left == right ? 0 : right ? 1 : -1, steps);
    }

    private (int, int) Steps()
    {
        int? fewest = Whole(), most;

        if (Op(".."))
        {
            most = Whole();
            fewest ??= 1;
        }
        else
        {
            most = fewest;
        }

        if (most is not { } last || last > CypherQuery.Farthest)
        {
            throw new CypherException($"Say how far to go, at most {CypherQuery.Farthest}: *1..{CypherQuery.Farthest}.");
        }

        return fewest > last ? throw new CypherException("The fewest relationships are more than the most.") : (fewest!.Value, last);
    }

    private int? Whole() => Now.Kind != 'n' ? null
        : int.TryParse(_tokens[_next++].Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : throw Wrong("A whole number should be here", _tokens[_next - 1].At);

    private List<KeyValuePair<string, CypherExpression>> Entries()
    {
        List<KeyValuePair<string, CypherExpression>> entries = [];
        Must("{");

        if (Op("}"))
        {
            return entries;
        }

        do
        {
            string key = Name("a name");
            Must(":");
            entries.Add(new(key, Expression()));
        }
        while (Op(","));

        Must("}");
        return entries;
    }

    // ------------------------------------------------------------------ expressions

    private CypherExpression Expression()
    {
        if (++_depth > Deepest)
        {
            throw new CypherException("The query is nested too deeply.");
        }

        CypherExpression left = Exclusive();

        while (Word("OR"))
        {
            left = new CypherBinary("OR", left, Exclusive());
        }

        _depth--;
        return left;
    }

    private CypherExpression Exclusive()
    {
        CypherExpression left = Both();

        while (Word("XOR"))
        {
            left = new CypherBinary("XOR", left, Both());
        }

        return left;
    }

    private CypherExpression Both()
    {
        CypherExpression left = Not();

        while (Word("AND"))
        {
            left = new CypherBinary("AND", left, Not());
        }

        return left;
    }

    private CypherExpression Not()
    {
        int nots = 0;

        while (Word("NOT"))
        {
            nots++;
        }

        CypherExpression of = Comparison();
        return nots % 2 == 0 ? of : new CypherUnary("NOT", of);
    }

    private CypherExpression Comparison()
    {
        CypherExpression first = Sum(), left = first;
        CypherExpression? all = null;

        while (Now is { Kind: 'o', Text: "=" or "<>" or "<" or "<=" or ">" or ">=" or "=~" })
        {
            string op = _tokens[_next++].Text;
            CypherExpression right = Sum();
            CypherBinary one = new(op, left, right);
            all = all is null ? one : new CypherBinary("AND", all, one);
            left = right;
        }

        return all ?? first;
    }

    private CypherExpression Sum()
    {
        CypherExpression left = Product();

        while (Now is { Kind: 'o', Text: "+" or "-" })
        {
            left = new CypherBinary(_tokens[_next++].Text, left, Product());
        }

        return left;
    }

    private CypherExpression Product()
    {
        CypherExpression left = Power();

        while (Now is { Kind: 'o', Text: "*" or "/" or "%" })
        {
            left = new CypherBinary(_tokens[_next++].Text, left, Power());
        }

        return left;
    }

    private CypherExpression Power()
    {
        CypherExpression left = Signed();

        while (Op("^"))
        {
            left = new CypherBinary("^", left, Signed());
        }

        return left;
    }

    private CypherExpression Signed()
    {
        if (Op("-"))
        {
            if (++_depth > Deepest)
            {
                throw new CypherException("The query is nested too deeply.");
            }

            CypherExpression of = Signed();
            _depth--;
            return of is CypherLiteral { Value: JsonValue v } && v.TryGetValue(out decimal number) ? new CypherLiteral(JsonValue.Create(-number)) : new CypherUnary("-", of);
        }

        _ = Op("+");
        return Tested();
    }

    private CypherExpression Tested()
    {
        CypherExpression left = Reached();

        while (true)
        {
            if (Word("IS"))
            {
                bool not = Word("NOT");
                MustWord("NULL");
                left = new CypherUnary(not ? "IS NOT NULL" : "IS NULL", left);
            }
            else if (Word("IN"))
            {
                left = new CypherBinary("IN", left, Reached());
            }
            else if (Word("CONTAINS"))
            {
                left = new CypherBinary("CONTAINS", left, Reached());
            }
            else if (IsWord("STARTS") || IsWord("ENDS"))
            {
                string which = _tokens[_next++].Text.ToUpperInvariant();
                MustWord("WITH");
                left = new CypherBinary(which + " WITH", left, Reached());
            }
            else
            {
                return left;
            }
        }
    }

    private CypherExpression Reached()
    {
        CypherExpression of = Atom();

        while (true)
        {
            if (Op("."))
            {
                CypherProperty property = new(of, Name("a property"));
                _keys.Add(property.Key);
                of = property;
            }
            else if (Op("["))
            {
                CypherExpression? from = Is("..") ? null : Expression();

                if (Op(".."))
                {
                    of = new CypherIndex(of, from, Is("]") ? null : Expression(), Slice: true);
                }
                else
                {
                    of = new CypherIndex(of, from, null, Slice: false);
                }

                Must("]");
            }
            else
            {
                return of;
            }
        }
    }

    private CypherExpression Atom()
    {
        Token t = Now;

        switch (t.Kind)
        {
            case 's':
                _next++;
                return new CypherLiteral(JsonValue.Create(t.Text));
            case 'n':
                _next++;
                return decimal.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) ? new CypherLiteral(JsonValue.Create(number))
                    : throw Wrong("That number is too large", t.At);
            case 'p':
                _next++;
                return new CypherParameter(t.Text);
            case 'q':
                _next++;
                return new CypherVariable(t.Text);
            case 'w':
                return Named(t);
        }

        if (Is("("))
        {
            // "(a)-->(b)" as a condition begins as "(a)" in brackets does; only what follows says which it is.
            if (PatternHere())
            {
                return new CypherExists(Pattern(named: false));
            }

            Must("(");
            CypherExpression inside = Expression();
            Must(")");
            return inside;
        }

        if (Is("{"))
        {
            List<KeyValuePair<string, CypherExpression>> entries = Entries();
            _entries.UnionWith(entries.Select(e => e.Key));
            return new CypherMap(entries);
        }

        if (Op("["))
        {
            List<CypherExpression> items = [];

            if (Op("]"))
            {
                return new CypherList(items);
            }

            do
            {
                items.Add(Expression());
            }
            while (Op(","));

            if (IsWord("IN") || Is("|"))
            {
                throw new CypherException("A list made from another one is not answered here.");
            }

            Must("]");
            return new CypherList(items);
        }

        throw Unread("a value");
    }

    /// <summary>Whether what stands here is an entity with a relationship after it, found by reading ahead to the bracket's end.</summary>
    private bool PatternHere()
    {
        int depth = 0, i = _next;

        for (; i < _tokens.Count; i++)
        {
            if (_tokens[i] is { Kind: 'o', Text: "(" })
            {
                depth++;
            }
            else if (_tokens[i] is { Kind: 'o', Text: ")" } && --depth == 0)
            {
                break;
            }
        }

        Token first = At(i + 1), second = At(i + 2);
        return (first is { Kind: 'o', Text: "-" } && second is { Kind: 'o', Text: "[" or "-" })
            || (first is { Kind: 'o', Text: "<" } && second is { Kind: 'o', Text: "-" } && At(i + 3) is { Kind: 'o', Text: "[" or "-" });
    }

    private Token At(int i) => _tokens[Math.Min(i, _tokens.Count - 1)];

    private CypherExpression Named(Token t)
    {
        string word = t.Text.ToUpperInvariant();

        if (word is "TRUE" or "FALSE")
        {
            _next++;
            return new CypherLiteral(JsonValue.Create(word == "TRUE"));
        }

        if (word == "NULL")
        {
            _next++;
            return new CypherLiteral(null);
        }

        if (word == "CASE")
        {
            _next++;
            return Case();
        }

        if (After is { Kind: 'o', Text: "(" })
        {
            _next += 2;
            return Call(t.Text.ToLowerInvariant());
        }

        if (After is { Kind: 'o', Text: "{" } && word is "EXISTS" or "COUNT")
        {
            throw new CypherException($"{word} {{ … }} is not answered here. Write the pattern itself, as in WHERE (a)-->(b).");
        }

        if (Clauses.Contains(t.Text) || word is "AND" or "OR" or "XOR" or "NOT" or "IN" or "IS" or "AS" or "END" or "THEN" or "ELSE" or "WHEN")
        {
            throw Unread("a value");
        }

        _next++;
        return new CypherVariable(t.Text);
    }

    private CypherExpression Call(string name)
    {
        if (name is "any" or "all" or "none" or "single" or "reduce")
        {
            throw new CypherException($"{name}(…) is not answered here.");
        }

        if (name == "exists" && Is("(") && PatternHere())
        {
            CypherExists found = new(Pattern(named: false));
            Must(")");
            return found;
        }

        if (Op("*"))
        {
            Must(")");
            return name == "count" ? new CypherCall(name, false, true, []) : throw new CypherException("Only count has a * in its brackets.");
        }

        bool distinct = Word("DISTINCT");
        List<CypherExpression> arguments = [];

        if (!Op(")"))
        {
            do
            {
                arguments.Add(Expression());
            }
            while (Op(","));

            Must(")");
        }

        return new CypherCall(name, distinct, false, arguments);
    }

    private CypherCase Case()
    {
        CypherExpression? of = IsWord("WHEN") ? null : Expression();
        List<KeyValuePair<CypherExpression, CypherExpression>> whens = [];

        while (Word("WHEN"))
        {
            CypherExpression when = Expression();
            MustWord("THEN");
            whens.Add(new(when, Expression()));
        }

        if (whens.Count == 0)
        {
            throw Unread("WHEN");
        }

        CypherExpression? otherwise = Word("ELSE") ? Expression() : null;
        MustWord("END");
        return new CypherCase(of, whens, otherwise);
    }
}
