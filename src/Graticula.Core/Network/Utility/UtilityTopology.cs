using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Network.Utility;

/// <summary>What is wrong with a feature of a network. The numbers are this server's own.</summary>
public enum UtilityErrorCode
{
    /// <summary>Two junctions stand in one place.</summary>
    StackedJunctions = 1,

    /// <summary>A line and a junction meet and no rule lets them.</summary>
    NoJunctionEdgeRule = 2,

    /// <summary>Two lines meet and no rule lets them.</summary>
    NoEdgeRule = 3,

    /// <summary>A line meets a device with more terminals than one, and nothing says which.</summary>
    WhichTerminal = 4,

    /// <summary>The asset group or type is not one the network knows.</summary>
    UnknownAsset = 5,

    /// <summary>The feature has no shape.</summary>
    NoShape = 6,

    /// <summary>An association names a feature that is not there.</summary>
    NoSuchFeature = 7,

    /// <summary>No rule allows the association.</summary>
    NoAssociationRule = 8,
}

/// <summary>An error in a network.</summary>
/// <param name="SourceId">The feature's class.</param>
/// <param name="GlobalId">The feature.</param>
/// <param name="Code">What is wrong.</param>
/// <param name="Message">It in a sentence.</param>
public sealed record UtilityError(int SourceId, Guid GlobalId, UtilityErrorCode Code, string Message);

/// <summary>What an arc of the graph is.</summary>
public enum ArcKind : byte
{
    /// <summary>A part of a line.</summary>
    Edge,

    /// <summary>An association between two junctions.</summary>
    Association,

    /// <summary>The inside of a device, between two of its terminals.</summary>
    Inside,
}

/// <summary>
/// The graph of a network — ADR-370 §5.3: a node for each terminal of each junction and for each place where only lines
/// meet; an arc for each part of a line, for each connectivity association and for each way through a device.
/// </summary>
public sealed class UtilityTopology
{
    private readonly List<int> _nodeElement = [];
    private readonly List<int> _nodeTerminal = [];
    private readonly List<int> _nodePlace = [];
    private readonly List<int> _from = [];
    private readonly List<int> _to = [];
    private readonly List<int> _arcElement = [];
    private readonly List<ArcKind> _kind = [];
    private readonly List<bool> _oneWay = [];
    private readonly List<double> _positionFrom = [];
    private readonly List<double> _positionTo = [];
    private readonly List<Guid> _association = [];
    private readonly Dictionary<(int Element, int Terminal), int> _nodes = [];
    private readonly Dictionary<(long, long), List<int>> _cells = [];
    private readonly List<(double X, double Y, double Z)> _places = [];
    private readonly List<UtilityError> _errors = [];
    private int[] _first = [];
    private int[] _arcs = [];

    /// <summary>The network's description.</summary>
    public UtilityDefinition Definition { get; }

    /// <summary>The features.</summary>
    public UtilityElement[] Elements { get; }

    /// <summary>Which feature a global id is.</summary>
    public Dictionary<Guid, int> IndexOf { get; }

    /// <summary>The associations.</summary>
    public IReadOnlyCollection<UtilityAssociation> Associations { get; }

    /// <summary>What is wrong.</summary>
    public IReadOnlyList<UtilityError> Errors => _errors;

    /// <summary>How many nodes there are.</summary>
    public int NodeCount => _nodeElement.Count;

    /// <summary>How many arcs there are.</summary>
    public int ArcCount => _from.Count;

    /// <summary>The kind of each feature, as the definition has it, or null.</summary>
    public AssetType?[] Types { get; }

    /// <summary>The class of each feature.</summary>
    public NetworkSource[] Sources { get; }

    /// <summary>Builds the graph.</summary>
    /// <param name="definition">The description.</param>
    /// <param name="snapshot">The features and associations.</param>
    public UtilityTopology(UtilityDefinition definition, UtilitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(snapshot);
        Definition = definition;
        Associations = snapshot.Associations.Values;
        Dictionary<int, NetworkSource> sources = definition.Sources.ToDictionary(s => s.SourceId);
        Elements = [.. snapshot.Elements.Values.Where(e => sources.ContainsKey(e.SourceId))];
        IndexOf = new Dictionary<Guid, int>(Elements.Length);
        Types = new AssetType?[Elements.Length];
        Sources = new NetworkSource[Elements.Length];
        Dictionary<(int, int, int), AssetType> types = [];

        foreach (NetworkSource source in definition.Sources)
        {
            foreach (AssetGroup group in source.Groups)
            {
                foreach (AssetType type in group.Types)
                {
                    types[(source.SourceId, group.Code, type.Code)] = type;
                }
            }
        }

        for (int i = 0; i < Elements.Length; i++)
        {
            UtilityElement e = Elements[i];
            IndexOf[e.GlobalId] = i;
            Sources[i] = sources[e.SourceId];
            Types[i] = types.GetValueOrDefault((e.SourceId, e.Group, e.Type));

            if (Types[i] is null && Sources[i].Groups.Count > 0)
            {
                Wrong(i, UtilityErrorCode.UnknownAsset, $"Asset group {e.Group}, type {e.Type} is not one that the network knows.");
            }
        }

        Build();
    }

    /// <summary>The feature a node belongs to, or -1 for a place where only lines meet.</summary>
    /// <param name="node">The node.</param>
    /// <returns>Its index.</returns>
    public int NodeElement(int node) => _nodeElement[node];

    /// <summary>A node's terminal.</summary>
    /// <param name="node">The node.</param>
    /// <returns>Its number.</returns>
    public int NodeTerminal(int node) => _nodeTerminal[node];

    /// <summary>Where a node is, or null when it has no place.</summary>
    /// <param name="node">The node.</param>
    /// <returns>Its coordinates.</returns>
    public (double X, double Y, double Z)? NodePlace(int node)
    {
        if (_nodePlace[node] >= 0)
        {
            return _places[_nodePlace[node]];
        }

        return _nodeElement[node] is >= 0 and int e && Elements[e].Count == 1
            ? (Elements[e].Coordinates[0], Elements[e].Coordinates[1], Elements[e].Coordinates[2]) : null;
    }

    /// <summary>An arc's beginning.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>The node.</returns>
    public int From(int arc) => _from[arc];

    /// <summary>An arc's end.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>The node.</returns>
    public int To(int arc) => _to[arc];

    /// <summary>The line or the device an arc is part of, or -1 for an association.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>Its index.</returns>
    public int ArcElement(int arc) => _arcElement[arc];

    /// <summary>What an arc is.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>Its kind.</returns>
    public ArcKind Kind(int arc) => _kind[arc];

    /// <summary>Whether the flow passes an arc from its beginning to its end only.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>True when it does.</returns>
    public bool OneWay(int arc) => _oneWay[arc];

    /// <summary>Which part of its line an arc is.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>From and to, 0 to 1.</returns>
    public (double From, double To) Part(int arc) => (_positionFrom[arc], _positionTo[arc]);

    /// <summary>The association an arc is.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>Its id.</returns>
    public Guid AssociationOf(int arc) => _association[arc];

    /// <summary>The arcs at a node.</summary>
    /// <param name="node">The node.</param>
    /// <returns>Them.</returns>
    public ReadOnlySpan<int> ArcsAt(int node) => _arcs.AsSpan(_first[node], _first[node + 1] - _first[node]);

    /// <summary>The other end of an arc.</summary>
    /// <param name="arc">The arc.</param>
    /// <param name="node">One end.</param>
    /// <returns>The other.</returns>
    public int Across(int arc, int node) => _from[arc] == node ? _to[arc] : _from[arc];

    /// <summary>The node of a feature's terminal, or -1.</summary>
    /// <param name="element">The feature.</param>
    /// <param name="terminal">The terminal, or 0 for its only one.</param>
    /// <returns>The node.</returns>
    public int Node(int element, int terminal)
    {
        if (_nodes.TryGetValue((element, terminal), out int node))
        {
            return node;
        }

        TerminalConfiguration of = TerminalsOf(element);
        return terminal <= 0 || of.Terminals.Count == 1 ? _nodes.GetValueOrDefault((element, of.Terminals[0].Id), -1) : -1;
    }

    /// <summary>Every node of a feature.</summary>
    /// <param name="element">The feature.</param>
    /// <returns>Them.</returns>
    public IEnumerable<int> NodesOf(int element)
    {
        foreach (Terminal terminal in TerminalsOf(element).Terminals)
        {
            if (_nodes.TryGetValue((element, terminal.Id), out int node))
            {
                yield return node;
            }
        }
    }

    /// <summary>The arcs of a line, in the order of its drawing.</summary>
    /// <param name="element">The line.</param>
    /// <returns>Them.</returns>
    public IReadOnlyList<int> ArcsOf(int element) => (_arcsOf ??= _arcElement.Select((e, a) => (e, a)).Where(p => p.e >= 0 && _kind[p.a] == ArcKind.Edge)
        .GroupBy(p => p.e, p => p.a).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)[.. g.OrderBy(a => _positionFrom[a])]))
        .GetValueOrDefault(element, []);

    private Dictionary<int, IReadOnlyList<int>>? _arcsOf;

    /// <summary>The terminals a feature has.</summary>
    /// <param name="element">The feature.</param>
    /// <returns>Their configuration.</returns>
    public TerminalConfiguration TerminalsOf(int element) => Definition.Terminals(Types[element]?.TerminalConfigurationId ?? 0);

    private void Wrong(int element, UtilityErrorCode code, string message) =>
        _errors.Add(new UtilityError(Elements[element].SourceId, Elements[element].GlobalId, code, message));

    private int AddNode(int element, int terminal, int place)
    {
        int node = _nodeElement.Count;
        _nodeElement.Add(element);
        _nodeTerminal.Add(terminal);
        _nodePlace.Add(place);

        if (element >= 0)
        {
            _nodes[(element, terminal)] = node;
        }

        return node;
    }

    private void AddArc(int from, int to, int element, ArcKind kind, double start = 0, double end = 1, bool oneWay = false, Guid association = default)
    {
        _from.Add(from);
        _to.Add(to);
        _arcElement.Add(element);
        _kind.Add(kind);
        _positionFrom.Add(start);
        _positionTo.Add(end);
        _oneWay.Add(oneWay);
        _association.Add(association);
    }

    /// <summary>The place of a coordinate, the same for two that are nearer than the tolerance.</summary>
    private int Place(double x, double y, double z, bool make)
    {
        // Two vertices each moved by the tolerance in x and in y are this far apart, and ArcGIS takes them for one: measured on
        // Esri's own sample network, where a junction 2.78 tolerances from three lines' end connects them (ADR-370 §4).
        double near = Math.Max(Definition.Tolerance, 1e-12) * 2 * Math.Sqrt(2), size = near;
        long cx = (long)Math.Floor(x / size), cy = (long)Math.Floor(y / size);

        for (long i = cx - 1; i <= cx + 1; i++)
        {
            for (long j = cy - 1; j <= cy + 1; j++)
            {
                if (_cells.TryGetValue((i, j), out List<int>? there))
                {
                    foreach (int p in there)
                    {
                        (double px, double py, double pz) = _places[p];

                        if (Square(px - x) + Square(py - y) <= near * near && Math.Abs(pz - z) <= near)
                        {
                            return p;
                        }
                    }
                }
            }
        }

        if (!make)
        {
            return -1;
        }

        int made = _places.Count;
        _places.Add((x, y, z));

        if (!_cells.TryGetValue((cx, cy), out List<int>? cell))
        {
            _cells[(cx, cy)] = cell = [];
        }

        cell.Add(made);
        return made;
    }

    private void Build()
    {
        Dictionary<int, int> junctionAt = [];

        // <b>Junctions first</b>: a place is a junction's before it is a line's.
        for (int i = 0; i < Elements.Length; i++)
        {
            if (!Sources[i].IsJunction)
            {
                continue;
            }

            UtilityElement e = Elements[i];
            int place = -1;

            if (Sources[i].HasGeometry)
            {
                if (e.Count == 0)
                {
                    Wrong(i, UtilityErrorCode.NoShape, "The feature has no shape, so nothing can connect to it.");
                }
                else
                {
                    place = Place(e.Coordinates[0], e.Coordinates[1], e.Coordinates[2], make: true);

                    if (!junctionAt.TryAdd(place, i))
                    {
                        Wrong(i, UtilityErrorCode.StackedJunctions, "Another junction or device is in the same place, so a line there cannot tell which it meets.");
                    }
                }
            }

            TerminalConfiguration of = TerminalsOf(i);

            foreach (Terminal terminal in of.Terminals)
            {
                AddNode(i, terminal.Id, place);
            }

            Inside(i, of);
        }

        // Every place that a line ends at, so that a line passing there with a vertex knows it is met.
        HashSet<int> ends = [];

        for (int i = 0; i < Elements.Length; i++)
        {
            UtilityElement e = Elements[i];

            if (Sources[i] is not { IsEdge: true, HasGeometry: true })
            {
                continue;
            }

            if (e.Count < 2)
            {
                Wrong(i, UtilityErrorCode.NoShape, "The line has no shape, so it connects nothing.");
                continue;
            }

            ends.Add(Place(e.Coordinates[0], e.Coordinates[1], e.Coordinates[2], make: true));
            ends.Add(Place(e.Coordinates[^3], e.Coordinates[^2], e.Coordinates[^1], make: true));
        }

        Dictionary<int, int> free = [];
        Dictionary<int, List<int>> meeting = [];
        HashSet<RuleKey> rules = [.. Definition.Rules.SelectMany(Keys)];
        bool edgeRules = Definition.Rules.Any(r => r.Kind is NetworkRuleType.JunctionEdge), throughRules = edgeRules || Definition.Rules.Any(r => r.Kind is NetworkRuleType.EdgeJunctionEdge);

        for (int i = 0; i < Elements.Length; i++)
        {
            UtilityElement e = Elements[i];

            if (Sources[i] is not { IsEdge: true, HasGeometry: true } || e.Count < 2)
            {
                continue;
            }

            int last = -1;
            double lastAt = 0, along = 0, whole = Planar(e);

            for (int v = 0; v < e.Count; v++)
            {
                double x = e.Coordinates[v * 3], y = e.Coordinates[(v * 3) + 1], z = e.Coordinates[(v * 3) + 2];

                if (v > 0)
                {
                    along += Math.Sqrt(Square(x - e.Coordinates[(v * 3) - 3]) + Square(y - e.Coordinates[(v * 3) - 2]));
                }

                bool end = v == 0 || v == e.Count - 1;

                if (!end && Types[i]?.ConnectsAnywhere != true)
                {
                    continue;
                }

                int place = Place(x, y, z, make: false);

                if (place < 0 || (!end && !junctionAt.ContainsKey(place) && !ends.Contains(place)))
                {
                    continue;
                }

                int node;

                if (junctionAt.TryGetValue(place, out int junction))
                {
                    int terminal = Meets(i, junction, v == 0 ? e.FromTerminal : v == e.Count - 1 ? e.ToTerminal : 0, rules, edgeRules);
                    node = terminal < 0 ? -1 : Node(junction, terminal);
                }
                else if (!free.TryGetValue(place, out node))
                {
                    free[place] = node = AddNode(-1, 0, place);
                }

                if (node < 0)
                {
                    // An error keeps them apart: the line still has an end there, of its own.
                    node = AddNode(-1, 0, place);
                }
                else if (throughRules)
                {
                    (meeting.TryGetValue(node, out List<int>? there) ? there : meeting[node] = []).Add(i);
                }

                double at = v == 0 || whole <= 0 ? 0 : v == e.Count - 1 ? 1 : along / whole;

                if (last >= 0)
                {
                    AddArc(last, node, i, ArcKind.Edge, lastAt, at);
                }

                (last, lastAt) = (node, at);
            }
        }

        Through(meeting, rules);
        Associate(rules);
        Index();
    }

    private static double Planar(UtilityElement e)
    {
        double sum = 0;

        for (int i = 3; i < e.Coordinates.Length; i += 3)
        {
            sum += Math.Sqrt(Square(e.Coordinates[i] - e.Coordinates[i - 3]) + Square(e.Coordinates[i + 1] - e.Coordinates[i - 2]));
        }

        return sum;
    }

    private static double Square(double x) => x * x;

    /// <summary>The ways through a device: those its path has, or all of its terminals to one another.</summary>
    private void Inside(int element, TerminalConfiguration of)
    {
        if (of.Terminals.Count < 2)
        {
            return;
        }

        string? named = Elements[element].Path;
        TerminalPath? path = of.Paths.FirstOrDefault(p => p.Name.Equals(named, StringComparison.OrdinalIgnoreCase))
            ?? of.Paths.FirstOrDefault(p => p.Name.Equals(of.DefaultPath, StringComparison.OrdinalIgnoreCase));
        IEnumerable<(int, int)> pairs = path?.Pairs is { } some
            ? some.Where(p => p.Length == 2).Select(p => (p[0], p[1]))
            : of.Terminals.SelectMany((a, i) => of.Terminals.Skip(i + 1).Select(b => (a.Id, b.Id)));

        foreach ((int a, int b) in pairs)
        {
            if (!_nodes.TryGetValue((element, a), out int one) || !_nodes.TryGetValue((element, b), out int other))
            {
                continue;
            }

            bool first = of.Terminals.First(t => t.Id == a).Upstream, second = of.Terminals.First(t => t.Id == b).Upstream;

            // Between two terminals of one side of a directional device nothing says which way.
            if (of.Directional && second && !first)
            {
                AddArc(other, one, element, ArcKind.Inside, oneWay: true);
            }
            else
            {
                AddArc(one, other, element, ArcKind.Inside, oneWay: of.Directional && first && !second);
            }
        }
    }

    /// <summary>The terminal of a junction that a line meets, 0 for its only one, or -1 when they do not connect.</summary>
    private int Meets(int line, int junction, int asked, HashSet<RuleKey> rules, bool ruled)
    {
        UtilityElement l = Elements[line], j = Elements[junction];
        TerminalConfiguration of = TerminalsOf(junction);
        bool Allowed(int terminal) => !ruled
            || rules.Contains(new RuleKey(NetworkRuleType.JunctionEdge, Side(j), terminal, Side(l), 0))
            || rules.Contains(new RuleKey(NetworkRuleType.JunctionEdge, Side(j), 0, Side(l), 0));

        if (of.Terminals.Count == 1)
        {
            if (Allowed(of.Terminals[0].Id))
            {
                return of.Terminals[0].Id;
            }
        }
        else if (asked > 0 && of.Terminals.Any(t => t.Id == asked))
        {
            if (Allowed(asked))
            {
                return asked;
            }
        }
        else
        {
            Terminal[] may = [.. of.Terminals.Where(t => Allowed(t.Id))];

            if (may.Length == 1)
            {
                return may[0].Id;
            }

            if (may.Length > 1)
            {
                Wrong(line, UtilityErrorCode.WhichTerminal, $"The line meets a device with {of.Terminals.Count} terminals, and it does not say which one it is on.");
                return -1;
            }
        }

        Wrong(line, UtilityErrorCode.NoJunctionEdgeRule, $"No rule connects {Say(line)} to {Say(junction, asked)}.");
        return -1;
    }

    /// <summary>Two lines that meet are allowed to by a rule, when the network has rules about it.</summary>
    private void Through(Dictionary<int, List<int>> meeting, HashSet<RuleKey> rules)
    {
        foreach ((int node, List<int> lines) in meeting)
        {
            if (_nodeElement[node] >= 0 || lines.Count < 2)
            {
                continue;
            }

            // At a junction each line has its own rule with it. Where only lines meet, each two of them need one.
            (int, int, int)[] sides = [.. lines.Select(l => Side(Elements[l])).Distinct()];

            for (int a = 0; a < sides.Length; a++)
            {
                for (int b = a; b < sides.Length; b++)
                {
                    if ((a != b || sides.Length == 1) && !rules.Contains(new RuleKey(NetworkRuleType.EdgeJunctionEdge, sides[a], 0, sides[b], 0)))
                    {
                        int line = lines.First(l => Side(Elements[l]) == sides[b]);
                        Wrong(line, UtilityErrorCode.NoEdgeRule, $"No rule connects two lines where only lines meet: {Say(line)}.");
                    }
                }
            }
        }
    }

    private void Associate(HashSet<RuleKey> rules)
    {
        ILookup<NetworkRuleType, NetworkRule> kinds = Definition.Rules.ToLookup(r => r.Kind);
        Dictionary<int, List<(double At, int Node, Guid Association)>> edges = [];

        foreach (UtilityAssociation a in Associations)
        {
            bool one = IndexOf.TryGetValue(a.FromId, out int from), other = IndexOf.TryGetValue(a.ToId, out int to);

            if (!one || !other)
            {
                if (one || other)
                {
                    Wrong(one ? from : to, UtilityErrorCode.NoSuchFeature, "An association of the feature names another that is not in the network.");
                }

                continue;
            }

            NetworkRuleType rule = a.Kind switch
            {
                AssociationKind.Containment => NetworkRuleType.Containment,
                AssociationKind.Attachment => NetworkRuleType.Attachment,
                AssociationKind.JunctionJunctionConnectivity => NetworkRuleType.JunctionJunction,
                _ => NetworkRuleType.JunctionEdge,
            };

            (int, int, int) x = Side(Elements[from]), y = Side(Elements[to]);
            bool connects = rule is NetworkRuleType.JunctionJunction or NetworkRuleType.JunctionEdge;

            if (kinds.Contains(rule)
                && !rules.Contains(new RuleKey(rule, x, connects ? a.FromTerminal : 0, y, connects ? a.ToTerminal : 0))
                && !rules.Contains(new RuleKey(rule, x, 0, y, 0)))
            {
                Wrong(from, UtilityErrorCode.NoAssociationRule, $"No rule allows the association between {Say(from, connects ? a.FromTerminal : 0)} and {Say(to, connects ? a.ToTerminal : 0)}.");
                continue;
            }

            if (a.Kind == AssociationKind.JunctionJunctionConnectivity)
            {
                int p = Node(from, a.FromTerminal), q = Node(to, a.ToTerminal);

                if (p < 0 || q < 0)
                {
                    Wrong(p < 0 ? from : to, UtilityErrorCode.WhichTerminal, "A connectivity association does not say which terminal it is on.");
                }
                else if (p != q)
                {
                    AddArc(p, q, -1, ArcKind.Association, association: a.GlobalId);
                }
            }
            else if (connects)
            {
                (int junction, int terminal, int edge) = Sources[to].IsEdge ? (from, a.FromTerminal, to) : (to, a.ToTerminal, from);

                if (Node(junction, terminal) is >= 0 and int node)
                {
                    (edges.TryGetValue(edge, out List<(double, int, Guid)>? there) ? there : edges[edge] = []).Add((
                        a.Kind switch { AssociationKind.JunctionEdgeFromConnectivity => 0, AssociationKind.JunctionEdgeToConnectivity => 1, _ => Math.Clamp(a.PercentAlong, 0, 1) },
                        node, a.GlobalId));
                }
                else
                {
                    Wrong(junction, UtilityErrorCode.WhichTerminal, "A connectivity association does not say which terminal it is on.");
                }
            }
        }

        foreach ((int edge, List<(double At, int Node, Guid Association)> at) in edges)
        {
            at.Sort((a, b) => a.At.CompareTo(b.At));

            if (at[0].At > 0)
            {
                at.Insert(0, (0, AddNode(-1, 0, -1), default));
            }

            if (at[^1].At < 1)
            {
                at.Add((1, AddNode(-1, 0, -1), default));
            }

            for (int i = 1; i < at.Count; i++)
            {
                AddArc(at[i - 1].Node, at[i].Node, edge, ArcKind.Edge, at[i - 1].At, at[i].At);
            }
        }
    }

    private void Index()
    {
        _first = new int[NodeCount + 1];

        for (int a = 0; a < ArcCount; a++)
        {
            _first[_from[a] + 1]++;

            if (_to[a] != _from[a])
            {
                _first[_to[a] + 1]++;
            }
        }

        for (int n = 0; n < NodeCount; n++)
        {
            _first[n + 1] += _first[n];
        }

        _arcs = new int[_first[NodeCount]];
        int[] at = _first[..NodeCount];

        for (int a = 0; a < ArcCount; a++)
        {
            _arcs[at[_from[a]]++] = a;

            if (_to[a] != _from[a])
            {
                _arcs[at[_to[a]]++] = a;
            }
        }
    }

    private static (int, int, int) Side(UtilityElement e) => (e.SourceId, e.Group, e.Type);

    /// <summary>What a feature is, for a sentence: its group and type by name, else its layer with the codes the layer divides it by.</summary>
    private string Say(int element, int terminal = 0)
    {
        UtilityElement e = Elements[element];
        NetworkSource source = Sources[element];
        string group = source.Groups.FirstOrDefault(g => g.Code == e.Group)?.Name ?? string.Empty, type = Types[element]?.Name ?? string.Empty;
        TerminalConfiguration of = TerminalsOf(element);
        string at = terminal > 0 && of.Terminals.Count > 1 && of.Terminals.FirstOrDefault(t => t.Id == terminal) is { Name.Length: > 0 } t ? $", {t.Name}" : string.Empty;

        if (group.Length + type.Length > 0)
        {
            string name = group.Length == 0 || group.Equals(type, StringComparison.OrdinalIgnoreCase) ? type
                : type.Length > 0 ? $"{group}: {type}"
                : source.TypeField is null ? group : $"{group} ({e.Type})";
            return name + at;
        }

        string[] codes = [.. new[] { source.GroupField is null ? null : (int?)e.Group, source.TypeField is null ? null : e.Type }
            .OfType<int>().Select(c => c.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        string layer = Definition.LayerNames?.GetValueOrDefault(source.LayerId) ?? $"layer {source.LayerId}";
        return (codes.Length == 0 ? layer : $"{layer} ({string.Join(", ", codes)})") + at;
    }

    /// <summary>A rule as it is looked up, each way round.</summary>
    private readonly record struct RuleKey(NetworkRuleType Kind, (int, int, int) From, int FromTerminal, (int, int, int) To, int ToTerminal);

    private IEnumerable<RuleKey> Keys(NetworkRule r)
    {
        (int, int, int) a = (r.From.SourceId, r.From.Group, r.From.Type), b = (r.To.SourceId, r.To.Group, r.To.Type);
        bool edge = Definition.Source(r.To.SourceId)?.IsEdge == true;

        // Two lines that a rule joins through a junction may meet without one too: ArcGIS finds nothing wrong with them.
        if (r.Kind is NetworkRuleType.Containment or NetworkRuleType.Attachment or NetworkRuleType.EdgeJunctionEdge)
        {
            yield return new RuleKey(r.Kind, a, 0, b, 0);

            if (r.Kind is NetworkRuleType.EdgeJunctionEdge)
            {
                yield return new RuleKey(r.Kind, b, 0, a, 0);
            }

            yield break;
        }

        if (r.Kind is NetworkRuleType.JunctionEdge && !edge)
        {
            yield return new RuleKey(r.Kind, b, r.To.Terminal, a, 0);
            yield break;
        }

        yield return new RuleKey(r.Kind, a, r.From.Terminal, b, edge ? 0 : r.To.Terminal);

        if (r.Kind is NetworkRuleType.JunctionJunction)
        {
            yield return new RuleKey(r.Kind, b, r.To.Terminal, a, r.From.Terminal);
        }
    }
}
