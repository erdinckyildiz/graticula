using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Graticula.Network.Utility;

/// <summary>A place a trace begins at, ends at or may not pass.</summary>
/// <param name="GlobalId">The feature.</param>
/// <param name="Terminal">Its terminal, or 0 for its only one.</param>
/// <param name="PercentAlong">Where on a line, 0 to 1, or null.</param>
public readonly record struct TraceLocation(Guid GlobalId, int Terminal, double? PercentAlong);

/// <summary>Where a subnetwork begins.</summary>
/// <param name="GlobalId">The device.</param>
/// <param name="Terminal">Its terminal, or 0 for its only one.</param>
/// <param name="TierId">The tier.</param>
/// <param name="Subnetwork">The subnetwork's name.</param>
/// <param name="Name">The controller's name.</param>
public sealed record UtilityController(Guid GlobalId, int Terminal, int TierId, string Subnetwork, string Name);

/// <summary>What is asked of a tracer.</summary>
public sealed record TraceRequest
{
    /// <summary>The kind.</summary>
    public required TraceType Type { get; init; }

    /// <summary>What it does on its way.</summary>
    public TraceConfiguration Configuration { get; init; } = new();

    /// <summary>Where it begins.</summary>
    public IReadOnlyList<TraceLocation> Starts { get; init; } = [];

    /// <summary>Where a path ends.</summary>
    public IReadOnlyList<TraceLocation> Stops { get; init; } = [];

    /// <summary>What it may not pass.</summary>
    public IReadOnlyList<TraceLocation> Barriers { get; init; } = [];

    /// <summary>What cuts its result.</summary>
    public IReadOnlyList<TraceLocation> FilterBarriers { get; init; } = [];

    /// <summary>The controllers of every subnetwork.</summary>
    public IReadOnlyList<UtilityController> Controllers { get; init; } = [];

    /// <summary>Features that changed since the network was validated.</summary>
    public IReadOnlySet<Guid> Dirty { get; init; } = new HashSet<Guid>();
}

/// <summary>One thing a trace found.</summary>
/// <param name="Element">The feature's index, or -1 for a place where only lines meet.</param>
/// <param name="Terminal">Its terminal; 0 for a line or a thing found by association.</param>
/// <param name="From">Where a part of a line begins.</param>
/// <param name="To">Where it ends.</param>
/// <param name="Node">The node, or -1.</param>
/// <param name="Arc">The arc, or -1.</param>
public readonly record struct TracedElement(int Element, int Terminal, double From, double To, int Node, int Arc);

/// <summary>What a function made.</summary>
/// <param name="Function">It.</param>
/// <param name="Result">The number.</param>
public readonly record struct TraceFunctionResult(TraceFunction Function, double Result);

/// <summary>A way between two places.</summary>
/// <param name="Start">Which start.</param>
/// <param name="Stop">Which stop.</param>
/// <param name="Cost">What it costs.</param>
/// <param name="Arcs">Its arcs, in order.</param>
/// <param name="Nodes">Its nodes, in order.</param>
public sealed record TracePath(int Start, int Stop, double Cost, IReadOnlyList<int> Arcs, IReadOnlyList<int> Nodes);

/// <summary>What a trace found.</summary>
public sealed class TraceResult
{
    /// <summary>The things, each terminal and each part of a line by itself.</summary>
    public List<TracedElement> Elements { get; } = [];

    /// <summary>The arcs between them.</summary>
    public List<int> Arcs { get; } = [];

    /// <summary>What was counted.</summary>
    public List<TraceFunctionResult> Functions { get; } = [];

    /// <summary>What the caller should know.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Which way each arc flows: 1 with the drawing, 2 against, 3 unknown.</summary>
    public Dictionary<int, int> Flow { get; } = [];

    /// <summary>The ways of a path trace.</summary>
    public List<TracePath> Paths { get; } = [];

    /// <summary>The controllers met.</summary>
    public List<UtilityController> Controllers { get; } = [];

    /// <summary>What a propagator brought to each node and arc, by its place in the configuration.</summary>
    public List<(Dictionary<int, double> Nodes, Dictionary<int, double> Arcs)> Propagated { get; } = [];

    /// <summary>Features on the way that the network has not taken in yet.</summary>
    public List<int> Inconsistent { get; } = [];

    /// <summary>Whether starting points were given that the kind of trace does not read.</summary>
    public bool StartsIgnored { get; set; }

    /// <summary>Whether as many of the nearest were found as were asked for; null when none were asked for.</summary>
    public bool? FoundNearest { get; set; }
}

/// <summary>Runs traces over a network — ADR-370 §5.4.</summary>
public sealed class UtilityTracer
{
    private readonly UtilityTopology _net;
    private readonly TraceRequest _asked;
    private readonly TraceConfiguration _how;
    private readonly HashSet<int> _blockedNodes = [];
    private readonly HashSet<int> _blockedArcs = [];
    private readonly HashSet<int> _startNodes = [];
    private readonly HashSet<int> _startArcs = [];
    private readonly Dictionary<int, double> _startAlong = [];
    private readonly Dictionary<int, double> _beyondStart = [];
    private readonly Dictionary<int, int> _controllerTier = [];
    private readonly Dictionary<string, int> _attributes = new(StringComparer.OrdinalIgnoreCase);
    private readonly TraceResult _found = new();

    private UtilityTracer(UtilityTopology network, TraceRequest asked)
    {
        _net = network;
        _asked = asked;
        _how = asked.Configuration;

        for (int i = 0; i < network.Definition.Attributes.Count; i++)
        {
            _attributes[network.Definition.Attributes[i].Name] = i;
        }

        foreach (UtilityController c in asked.Controllers)
        {
            if (network.IndexOf.TryGetValue(c.GlobalId, out int element) && network.Node(element, c.Terminal) is >= 0 and int node)
            {
                _controllerTier[node] = c.TierId;
            }
        }

        foreach (string name in Named())
        {
            if (!_attributes.ContainsKey(name))
            {
                throw new TraceException($"The network has no attribute '{name}'. It has: {string.Join(", ", network.Definition.Attributes.Select(a => a.Name))}.");
            }
        }
    }

    /// <summary>Runs a trace.</summary>
    /// <param name="network">The network.</param>
    /// <param name="asked">What is asked.</param>
    /// <returns>What it found.</returns>
    public static TraceResult Run(UtilityTopology network, TraceRequest asked)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(asked);
        return new UtilityTracer(network, asked).Run();
    }

    private IEnumerable<string> Named()
    {
        IEnumerable<TraceCondition> conditions = _how.Barriers.Concat(_how.Filters).Concat(_how.OutputConditions)
            .Concat(_how.Functions.Concat(_how.FunctionBarriers).Concat(_how.FunctionFilters).SelectMany(f => f.Conditions));

        return conditions.Where(c => !c.Category).SelectMany(c => c.Specific ? [c.Name] : (string[])[c.Name, c.Value])
            .Concat(_how.Functions.Concat(_how.FunctionBarriers).Concat(_how.FunctionFilters).Select(f => f.Attribute))
            .Concat(_how.Propagators.Select(p => p.Attribute))
            .Concat(((string?[])[_how.CostAttribute, _how.BitsetAttribute, _how.NearestCost]).OfType<string>());
    }

    private TraceResult Run()
    {
        foreach (TraceLocation at in _asked.Barriers)
        {
            Locate(at, _blockedNodes, _blockedArcs, "barrier");
        }

        bool named = _how.Subnetwork is not null && _asked.Type is TraceType.Subnetwork or TraceType.SubnetworkController;

        if (named)
        {
            _found.StartsIgnored = _asked.Starts.Count > 0;
        }
        else
        {
            foreach (TraceLocation at in _asked.Starts)
            {
                Locate(at, _startNodes, _startArcs, "starting point");
            }

            if (_startNodes.Count + _startArcs.Count == 0)
            {
                throw new TraceException("The trace has no starting point. Give at least one startingPoint in 'traceLocations'"
                    + (_asked.Type == TraceType.Subnetwork ? ", or a subnetworkName." : "."));
            }
        }

        Reached reached = _asked.Type switch
        {
            TraceType.Connected => Reach(_startNodes, _startArcs, Way.Any),
            TraceType.Subnetwork => SubnetworkOf(Controllers()),
            TraceType.SubnetworkController => ControllersOnly(Controllers()),
            TraceType.Upstream or TraceType.Downstream => _how.Digitized ? Digitized() : Streams(),
            TraceType.Loops => Loops(),
            TraceType.ShortestPath or TraceType.Path => Paths(),
            _ => Isolation(),
        };

        if (_asked.Type != TraceType.Isolation && (_how.Filters.Count > 0 || _how.FunctionFilters.Count > 0 || _asked.FilterBarriers.Count > 0))
        {
            reached = Filtered(reached);
        }

        if (_how.NearestCount > 0)
        {
            reached = Nearest(reached);
        }

        if (_how.ValidateConsistency)
        {
            _found.Inconsistent.AddRange(reached.Nodes.Select(_net.NodeElement).Concat(reached.Arcs.Select(_net.ArcElement))
                .Where(e => e >= 0 && _asked.Dirty.Contains(_net.Elements[e].GlobalId)).Distinct());
        }

        Answer(reached);
        return _found;
    }

    private void Locate(TraceLocation at, HashSet<int> nodes, HashSet<int> arcs, string what)
    {
        if (!_net.IndexOf.TryGetValue(at.GlobalId, out int element))
        {
            throw new TraceException($"The {what} {at.GlobalId:B} is not a feature of the network, or the network has not been validated since it was added.");
        }

        if (_net.Sources[element].IsEdge)
        {
            double along = at.PercentAlong ?? throw new TraceException($"The {what} {at.GlobalId:B} is on a line, so it needs a percentAlong between 0 and 1.");
            IReadOnlyList<int> parts = _net.ArcsOf(element);

            if (parts.Count == 0)
            {
                throw new TraceException($"The {what} {at.GlobalId:B} is on a line that connects nothing.");
            }

            int part = parts.FirstOrDefault(a => along <= _net.Part(a).To, parts[^1]);
            arcs.Add(part);

            if (ReferenceEquals(arcs, _startArcs))
            {
                (double from, double to) = _net.Part(part);
                _startAlong[part] = to > from ? Math.Clamp((along - from) / (to - from), 0, 1) : 0;
            }

            return;
        }

        if (!_net.Sources[element].IsJunction)
        {
            throw new TraceException($"The {what} {at.GlobalId:B} is a container or a structure. A trace begins on a line, a device or a junction.");
        }

        int node = _net.Node(element, at.Terminal);

        if (node >= 0)
        {
            nodes.Add(node);
        }
        else if (at.Terminal > 0)
        {
            throw new TraceException($"The device {at.GlobalId:B} has no terminal {at.Terminal}. Its terminals: "
                + string.Join(", ", _net.TerminalsOf(element).Terminals.Select(t => $"{t.Id} ({t.Name})")) + ".");
        }
        else
        {
            // ArcGIS asks for the terminal. A device's every terminal is the reading that leaves nothing out.
            nodes.UnionWith(_net.NodesOf(element));
        }
    }

    /// <summary>Which way a walk goes over what has a direction.</summary>
    private enum Way
    {
        Any,
        Out,
        In,
    }

    /// <summary>What a walk covered.</summary>
    private sealed record Reached(HashSet<int> Nodes, HashSet<int> Arcs)
    {
        /// <summary>Nodes that were met and not passed.</summary>
        public HashSet<int> Ends { get; } = [];

        /// <summary>Arcs that were met and not passed.</summary>
        public HashSet<int> StoppedArcs { get; } = [];
    }

    private double Value(int attribute, int element, int node, int arc)
    {
        NetworkValue a = _net.Definition.Attributes[attribute];
        UtilityElement? e = element >= 0 ? _net.Elements[element] : null;
        return a.Usage switch
        {
            NetworkAttributeUsage.SourceId => e?.SourceId ?? UtilityDefinition.SystemJunctionSource,
            NetworkAttributeUsage.TerminalId => node >= 0 ? _net.NodeTerminal(node) : 0,
            NetworkAttributeUsage.AssetGroup => e?.Group ?? double.NaN,
            NetworkAttributeUsage.AssetType => e?.Type ?? double.NaN,
            NetworkAttributeUsage.IsSubnetworkController => node >= 0 ? _controllerTier.ContainsKey(node) ? 1 : 0 : double.NaN,
            NetworkAttributeUsage.TierName => node >= 0 && _controllerTier.TryGetValue(node, out int tier) ? tier : double.NaN,
            NetworkAttributeUsage.TierRank => node >= 0 && _controllerTier.TryGetValue(node, out int of)
                ? _net.Definition.Tiers.FirstOrDefault(t => t.Id == of)?.Rank ?? double.NaN : double.NaN,
            NetworkAttributeUsage.ShapeLength => e is not null && _net.Sources[element].IsEdge ? e.Length : double.NaN,
            NetworkAttributeUsage.PositionFrom => arc >= 0 ? _net.Part(arc).From : double.NaN,
            NetworkAttributeUsage.PositionTo => arc >= 0 ? _net.Part(arc).To : double.NaN,
            NetworkAttributeUsage.FlowDirection => e is null || !_net.Sources[element].IsEdge ? double.NaN : e.Flow == 0 ? 1 : e.Flow,
            _ => e is null ? double.NaN : e.Values[attribute],
        };
    }

    private double Value(string attribute, int element, int node, int arc) => Value(_attributes[attribute], element, node, arc);

    private static bool Compare(double have, TraceOperator op, double want) => op switch
    {
        _ when double.IsNaN(have) || double.IsNaN(want) => false,
        TraceOperator.Equal => have == want,
        TraceOperator.NotEqual => have != want,
        TraceOperator.GreaterThan => have > want,
        TraceOperator.GreaterThanEqual => have >= want,
        TraceOperator.LessThan => have < want,
        TraceOperator.LessThanEqual => have <= want,
        TraceOperator.IncludesTheValues => ((long)have & (long)want) == (long)want,
        TraceOperator.DoesNotIncludeTheValues => ((long)have & (long)want) != (long)want,
        TraceOperator.IncludesAny => ((long)have & (long)want) != 0,
        _ => ((long)have & (long)want) == 0,
    };

    private bool Holds(TraceCondition c, int element, int node, int arc)
    {
        if (c.Category)
        {
            bool of = element >= 0 && _net.Types[element]?.Categories.Contains(c.Value, StringComparer.OrdinalIgnoreCase) == true;
            return c.Operator is TraceOperator.NotEqual or TraceOperator.DoesNotIncludeTheValues or TraceOperator.DoesNotIncludeAny ? !of : of;
        }

        // Of a part of a line its own share: a barrier of "longer than 200" is about the part between two junctions.
        double have = Share(c.Name, element, node, arc);
        double want = !c.Specific ? Share(c.Value, element, node, arc)
            : double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double said) ? said
            : throw new TraceException($"'{c.Value}' is compared with the attribute '{c.Name}' and is not a number.");
        return Compare(have, c.Operator, want);
    }

    /// <summary>Whether conditions hold: those joined by <i>or</i> are one group, and every group has to hold.</summary>
    private bool Hold(IReadOnlyList<TraceCondition> conditions, int element, int node, int arc)
    {
        if (conditions.Count == 0)
        {
            return false;
        }

        bool group = false;

        for (int i = 0; i < conditions.Count; i++)
        {
            group |= Holds(conditions[i], element, node, arc);

            if (!conditions[i].OrNext || i == conditions.Count - 1)
            {
                if (!group)
                {
                    return false;
                }

                group = false;
            }
        }

        return true;
    }

    private static bool Within(TraceScope scope, bool edge) => scope == TraceScope.JunctionsAndEdges || scope == (edge ? TraceScope.Edges : TraceScope.Junctions);

    private bool StopsAtNode(int node) => _blockedNodes.Contains(node)
        || (Within(_how.Scope, edge: false) && Hold(_how.Barriers, _net.NodeElement(node), node, -1));

    private bool StopsAtArc(int arc) => _blockedArcs.Contains(arc)
        || (_net.Kind(arc) == ArcKind.Edge && Within(_how.Scope, edge: true) && Hold(_how.Barriers, _net.ArcElement(arc), -1, arc));

    private bool Passes(int arc, int from, Way way) => way == Way.Any || !_net.OneWay(arc) || _net.From(arc) == from == (way == Way.Out);

    /// <summary>
    /// A walk from some nodes and lines over everything that nothing stops. What stops it is met and not passed, and is in what
    /// was covered; <see cref="Answer"/> leaves it out when the caller does not want it.
    /// </summary>
    private Reached Reach(
        IReadOnlyCollection<int> nodes, IReadOnlyCollection<int> arcs, Way way, HashSet<int>? controllers = null, Func<int, bool>? within = null,
        Func<int, bool>? stopNode = null, Func<int, bool>? stopArc = null, bool propagate = false)
    {
        Reached covered = new([], []);
        Queue<int> queue = new();
        IReadOnlyList<TraceFunction> sums = _how.FunctionBarriers;
        double[] whole = new double[sums.Count];
        Dictionary<int, double[]>? at = sums.Any(s => s.Local) ? [] : null;
        IReadOnlyList<TracePropagator> travelling = propagate ? _how.Propagators : [];
        Dictionary<int, double[]> brought = [];

        if (propagate)
        {
            _found.Propagated.Clear();
            _found.Propagated.AddRange(travelling.Select(_ => (new Dictionary<int, double>(), new Dictionary<int, double>())));
        }

        // What the sums and the travelling values are after an element, and whether they stop the walk there.
        bool Sums(double[]? before, int element, int node, int arc, out double[]? after, double part = 1)
        {
            after = before;

            if (sums.Count == 0)
            {
                return false;
            }

            bool stop = false;
            after = at is null ? null : before is null ? new double[sums.Count] : [.. before];

            for (int i = 0; i < sums.Count; i++)
            {
                TraceFunction f = sums[i];
                double value = (arc >= 0 ? Within(_how.Scope, true) : Within(_how.Scope, false)) && (f.Conditions.Count == 0 || Hold(f.Conditions, element, node, arc))
                    ? Share(f.Attribute, element, node, arc) * (Shared(f.Attribute, arc) ? part : 1) : double.NaN;
                ref double sum = ref f.Local ? ref after![i] : ref whole[i];

                if (!double.IsNaN(value))
                {
                    sum = f.Type switch
                    {
                        TraceFunctionType.Count => sum + 1,
                        TraceFunctionType.Subtract => sum - value,
                        TraceFunctionType.Min => sum == 0 ? value : Math.Min(sum, value),
                        TraceFunctionType.Max => Math.Max(sum, value),
                        _ => sum + value,
                    };
                }

                stop |= Compare(sum, f.Operator, f.Value);
            }

            return stop;
        }

        bool Travels(double[]? before, int element, int node, int arc, out double[]? after)
        {
            after = before;

            if (travelling.Count == 0)
            {
                return true;
            }

            after = before is null ? [.. travelling.Select(_ => double.NaN)] : [.. before];

            for (int i = 0; i < travelling.Count; i++)
            {
                double own = Value(travelling[i].Attribute, element, node, arc);

                if (!double.IsNaN(own))
                {
                    after[i] = double.IsNaN(after[i]) ? own : travelling[i].Function.ToLowerInvariant() switch
                    {
                        "min" => Math.Min(after[i], own),
                        "max" => Math.Max(after[i], own),
                        _ => (long)after[i] & (long)own,
                    };
                }

                if (!double.IsNaN(after[i]))
                {
                    if (!Compare(after[i], travelling[i].Operator, travelling[i].Value))
                    {
                        return false;
                    }

                    (arc >= 0 ? _found.Propagated[i].Arcs : _found.Propagated[i].Nodes)[arc >= 0 ? arc : node] = after[i];
                }
            }

            return true;
        }

        void Visit(int node, double[]? before, double[]? carried, bool start)
        {
            if (covered.Nodes.Contains(node) || (within is not null && !within(node)))
            {
                return;
            }

            if (!Travels(carried, _net.NodeElement(node), node, -1, out double[]? now))
            {
                return;
            }

            covered.Nodes.Add(node);
            bool stops = Sums(before, _net.NodeElement(node), node, -1, out double[]? after) | StopsAtNode(node);

            if (at is not null)
            {
                at[node] = after!;
            }

            if (now is not null)
            {
                brought[node] = now;
            }

            if ((stops && !(start && _how.IgnoreBarriersAtStarts)) || (stopNode?.Invoke(node) == true && !(start && _how.IgnoreBarriersAtStarts)))
            {
                covered.Ends.Add(node);
            }
            else
            {
                queue.Enqueue(node);
            }
        }

        bool Cross(int arc, double[]? before, double[]? carried, bool start, out double[]? after, out double[]? now, double part = 1)
        {
            after = before;

            if (!Travels(carried, _net.ArcElement(arc), -1, arc, out now))
            {
                return false;
            }

            covered.Arcs.Add(arc);
            bool stops = Sums(before, _net.ArcElement(arc), -1, arc, out after, part) | StopsAtArc(arc) | stopArc?.Invoke(arc) == true;

            if (stops && !(start && _how.IgnoreBarriersAtStarts))
            {
                covered.StoppedArcs.Add(arc);
                return false;
            }

            return true;
        }

        foreach (int node in nodes)
        {
            Visit(node, null, null, start: true);
        }

        foreach (int arc in arcs)
        {
            // What lies between the starting point and each end is all that a sum along the way has passed.
            double along = _startAlong.GetValueOrDefault(arc, 0.5);

            if (!covered.Arcs.Contains(arc) && Cross(arc, null, null, true, out double[]? after, out double[]? now, along))
            {
                Visit(_net.From(arc), after, now, false);

                if (at is not null)
                {
                    Sums(null, _net.ArcElement(arc), -1, arc, out after, 1 - along);
                }

                Visit(_net.To(arc), after, now, false);
            }
        }

        while (queue.TryDequeue(out int node))
        {
            double[]? before = at?.GetValueOrDefault(node), carried = brought.GetValueOrDefault(node);
            bool controller = controllers?.Contains(node) == true;

            foreach (int arc in _net.ArcsAt(node))
            {
                // A subnetwork begins at its controller's terminal: what is on the device's other side is another's.
                if (covered.Arcs.Contains(arc) || !Passes(arc, node, way) || (controller && _net.Kind(arc) == ArcKind.Inside)
                    || (within is not null && !within(_net.Across(arc, node))))
                {
                    continue;
                }

                if (Cross(arc, before, carried, false, out double[]? after, out double[]? now))
                {
                    Visit(_net.Across(arc, node), after, now, false);
                }
            }
        }

        return covered;
    }

    /// <summary>An element's value, or its part's share of it.</summary>
    private double Share(string attribute, int element, int node, int arc)
    {
        double value = Value(attribute, element, node, arc);
        return Shared(attribute, arc) ? value * (_net.Part(arc).To - _net.Part(arc).From) : value;
    }

    /// <summary>Whether an attribute's value is spread over a line's length.</summary>
    private bool Shared(string attribute, int arc) => arc >= 0 && _net.Kind(arc) == ArcKind.Edge && _net.Definition.Attributes[_attributes[attribute]].Apportionable;

    private NetworkTier Tier()
    {
        if (_net.Definition.Tiers.Count == 0)
        {
            throw new TraceException("The network has no tiers, so it has no subnetworks to trace. Trace it connected, or upstream and downstream by its lines' own direction (useDigitizedDirection).");
        }

        return _how.Tier is null && _net.Definition.Tiers.Count == 1 ? _net.Definition.Tiers[0]
            : _net.Definition.Tier(_how.DomainNetwork, _how.Tier)
                ?? throw new TraceException($"The network has no tier '{_how.Tier}'. It has: {string.Join(", ", _net.Definition.Tiers.Select(t => t.Name))}.");
    }

    private Way OutOf(NetworkTier tier) => _net.Definition.DomainNetworks.FirstOrDefault(d => d.Id == tier.DomainNetworkId)?.Sink == true ? Way.In : Way.Out;

    private HashSet<int> OfTier(NetworkTier tier) => [.. _controllerTier.Where(c => c.Value == tier.Id).Select(c => c.Key)];

    private List<int> Controllers(NetworkTier? of = null, IReadOnlyCollection<int>? nodes = null, IReadOnlyCollection<int>? arcs = null)
    {
        NetworkTier tier = of ?? Tier();
        HashSet<int> ofTier = OfTier(tier);
        List<int> found;

        if (_how.Subnetwork is { } name && _asked.Type is TraceType.Subnetwork or TraceType.SubnetworkController)
        {
            found = [.. NodesOf(_asked.Controllers.Where(c => c.TierId == tier.Id && c.Subnetwork.Equals(name, StringComparison.OrdinalIgnoreCase)))];

            return found.Count > 0 ? found : throw new TraceException($"The tier '{tier.Name}' has no subnetwork '{name}'.");
        }

        Reached reached = Reach(nodes ?? _startNodes, arcs ?? _startArcs, Way.Any, ofTier);
        found = [.. reached.Nodes.Where(ofTier.Contains)];

        if (found.Count == 0)
        {
            throw new TraceException($"No subnetwork controller of the tier '{tier.Name}' is reached from the starting points, so they belong to no subnetwork. "
                + "Set a controller, or close what is between.");
        }

        string[] names = [.. _asked.Controllers.Where(c => c.TierId == tier.Id && _net.IndexOf.TryGetValue(c.GlobalId, out int e) && found.Contains(_net.Node(e, c.Terminal)))
            .Select(c => c.Subnetwork).Distinct(StringComparer.OrdinalIgnoreCase)];

        // Controllers of one name feed one subnetwork together; of two names, two that something open should part.
        return names.Length < 2 ? found : throw new TraceException(
            $"The starting points are connected to the controllers of more subnetworks than one ({string.Join(", ", names)}), so they belong to none. "
            + "Name what parts them in the barriers, such as open devices, or open what is between.");
    }

    private IEnumerable<int> NodesOf(IEnumerable<UtilityController> controllers) => controllers
        .Select(c => _net.IndexOf.TryGetValue(c.GlobalId, out int e) ? _net.Node(e, c.Terminal) : -1).Where(n => n >= 0).Distinct();

    private Reached SubnetworkOf(IReadOnlyList<int> controllers, NetworkTier? of = null)
    {
        NetworkTier tier = of ?? Tier();
        HashSet<int> met = [.. controllers];
        _found.Controllers.AddRange(_asked.Controllers.Where(c => _net.IndexOf.TryGetValue(c.GlobalId, out int e) && met.Contains(_net.Node(e, c.Terminal))));
        return Reach(controllers, [], OutOf(tier), OfTier(tier), propagate: true);
    }

    private Reached ControllersOnly(IReadOnlyList<int> controllers)
    {
        SubnetworkOf(controllers);
        return new Reached([.. controllers], []);
    }

    // ---- Blocks: the parts of the network with more ways than one, and the bridges between them ----

    /// <summary>A part of what was covered that no single arc parts, or one arc that does.</summary>
    private sealed class Block
    {
        public int Entry;
        public readonly List<int> Nodes = [];
        public readonly List<int> Arcs = [];

        public bool Loop => Arcs.Count > 1;
    }

    /// <summary>The blocks of what was covered, seen from its beginnings.</summary>
    private sealed class Blocks
    {
        public readonly List<Block> All = [];
        public readonly Dictionary<int, Block> OfArc = [];
    }

    /// <summary>
    /// Finds them by a depth-first walk that keeps its own stack. The roots stand as one node, numbered -1, so two controllers
    /// that feed one part make a loop of it. A node that stops the flow is each time met anew, or an open switch between two
    /// lines would close a loop that nothing can flow round.
    /// </summary>
    private Blocks BlocksOf(Reached of, IReadOnlyCollection<int> roots)
    {
        Blocks found = new();
        Dictionary<int, int> depth = new() { [-1] = 0 }, low = new() { [-1] = 0 };
        Stack<int> arcs = new();
        Dictionary<int, int> rootArc = [];
        Stack<(int Node, int Arc, int[] Around, int At)> stack = new();
        int[] first = [.. roots.Where(of.Nodes.Contains).Distinct()];

        // Roots hang from -1 by arcs numbered below zero, which no answer shows.
        for (int i = 0; i < first.Length; i++)
        {
            rootArc[-2 - i] = first[i];
        }

        int Other(int arc, int node) => arc < -1 ? node == -1 ? rootArc[arc] : -1 : _net.Across(arc, node);
        int[] Around(int node) => node == -1 ? [.. rootArc.Keys]
            : [.. _net.ArcsAt(node).ToArray().Where(a => of.Arcs.Contains(a) && !of.StoppedArcs.Contains(a) && _net.From(a) != _net.To(a) && of.Nodes.Contains(_net.Across(a, node))),
                .. rootArc.Where(r => r.Value == node).Select(r => r.Key)];

        void Close(int entry, int last)
        {
            Block made = new() { Entry = entry };
            HashSet<int> nodes = [];
            int arc;

            do
            {
                arc = arcs.Pop();
                made.Arcs.Add(arc);

                foreach (int n in arc < -1 ? (int[])[-1, rootArc[arc]] : [_net.From(arc), _net.To(arc)])
                {
                    if (n != entry && nodes.Add(n))
                    {
                        made.Nodes.Add(n);
                    }
                }
            }
            while (arc != last);

            Keep(made);
        }

        void Keep(Block made)
        {
            found.All.Add(made);

            foreach (int a in made.Arcs)
            {
                found.OfArc[a] = made;
            }
        }

        stack.Push((-1, int.MinValue, Around(-1), 0));

        while (stack.Count > 0)
        {
            (int node, int by, int[] around, int at) = stack.Pop();

            if (at < around.Length)
            {
                stack.Push((node, by, around, at + 1));
                int arc = around[at];

                if (arc == by)
                {
                    continue;
                }

                int other = Other(arc, node);

                if (other >= 0 && of.Ends.Contains(other))
                {
                    if (!found.OfArc.ContainsKey(arc))
                    {
                        Block end = new() { Entry = node };
                        end.Arcs.Add(arc);
                        end.Nodes.Add(other);
                        Keep(end);
                    }
                }
                else if (!depth.TryGetValue(other, out int there))
                {
                    depth[other] = low[other] = depth[node] + 1;
                    arcs.Push(arc);
                    stack.Push((other, arc, Around(other), 0));
                }
                else if (there < depth[node])
                {
                    arcs.Push(arc);
                    low[node] = Math.Min(low[node], there);
                }
            }
            else if (stack.Count > 0)
            {
                int parent = stack.Peek().Node;
                low[parent] = Math.Min(low[parent], low[node]);

                if (low[node] >= depth[parent])
                {
                    Close(parent, by);
                }
            }
        }

        // An arc that was met and stops the flow hangs from the side it was met from.
        foreach (int arc in of.StoppedArcs)
        {
            foreach (int n in (int[])[_net.From(arc), _net.To(arc)])
            {
                if (of.Nodes.Contains(n) && !of.Ends.Contains(n) && !found.OfArc.ContainsKey(arc))
                {
                    Block end = new() { Entry = n };
                    end.Arcs.Add(arc);
                    Keep(end);
                }
            }
        }

        return found;
    }

    private Reached Streams()
    {
        NetworkTier tier = Tier();
        Reached all = new([], []);
        HashSet<int> nodes = _startNodes, arcs = _startArcs;
        bool towards = _asked.Type == TraceType.Upstream == (OutOf(tier) == Way.Out);
        NetworkTier? target = _how.TargetTier is null ? null
            : _net.Definition.Tier(_how.DomainNetwork, _how.TargetTier) ?? throw new TraceException($"The network has no tier '{_how.TargetTier}'.");
        HashSet<int> done = [];

        while (true)
        {
            List<int> controllers = Controllers(tier, nodes, arcs);
            Reached whole = SubnetworkOf(controllers, tier);
            Reached part = Stream(whole, controllers, nodes, arcs, towards, OutOf(tier) == Way.In);
            all.Nodes.UnionWith(part.Nodes);
            all.Arcs.UnionWith(part.Arcs);
            all.Ends.UnionWith(part.Ends);
            all.StoppedArcs.UnionWith(part.StoppedArcs);
            done.Add(tier.Id);

            if (target is null || done.Contains(target.Id))
            {
                return all;
            }

            // On into the next tier: up through the device that is this subnetwork's controller, down through those of others.
            int step = Math.Sign(target.Rank - tier.Rank);
            NetworkTier? next = _net.Definition.Tiers.Where(t => t.DomainNetworkId == tier.DomainNetworkId && !done.Contains(t.Id)
                    && Math.Sign(t.Rank - tier.Rank) == step).OrderBy(t => step * t.Rank).FirstOrDefault();

            if (next is null)
            {
                return all;
            }

            int[] beside = towards
                ? [.. controllers.SelectMany(c => _net.NodesOf(_net.NodeElement(c))).Except(controllers)]
                : [.. all.Nodes.Where(n => _net.NodeElement(n) >= 0).SelectMany(n => _net.NodesOf(_net.NodeElement(n)))
                    .Where(n => _controllerTier.TryGetValue(n, out int of) && of == next.Id).Distinct()];

            if (beside.Length == 0)
            {
                return all;
            }

            (nodes, arcs, tier) = ([.. beside], [], next);
        }
    }

    /// <summary>What lies between some places and the controllers, or beyond them.</summary>
    private Reached Stream(Reached whole, List<int> controllers, HashSet<int> nodes, HashSet<int> arcs, bool towards, bool sink)
    {
        Reached part = new([], []);
        UtilityFlow flow = new(_net, whole.Nodes, whole.Arcs, whole.Ends, whole.StoppedArcs, controllers, sink);
        Queue<int> queue = new();

        void Visit(int node, bool start)
        {
            if (whole.Nodes.Contains(node) && part.Nodes.Add(node))
            {
                bool ends = whole.Ends.Contains(node);

                if (ends)
                {
                    part.Ends.Add(node);
                }

                if (!ends || start)
                {
                    queue.Enqueue(node);
                }
            }
        }

        bool Follows(int arc) => _how.AllowIndeterminate || !flow.Indeterminate(arc);

        void Cross(int arc, int to)
        {
            part.Arcs.Add(arc);

            if (whole.StoppedArcs.Contains(arc))
            {
                part.StoppedArcs.Add(arc);
            }
            else
            {
                Visit(to, false);
            }
        }

        foreach (int node in nodes)
        {
            Visit(node, true);
        }

        foreach (int arc in arcs.Where(whole.Arcs.Contains))
        {
            part.Arcs.Add(arc);

            if (_startAlong.TryGetValue(arc, out double along) && !flow.Indeterminate(arc))
            {
                _beyondStart[arc] = flow.Passes(arc, _net.From(arc)) == towards ? along : 1 - along;
            }

            foreach (int end in (int[])[_net.From(arc), _net.To(arc)])
            {
                // From the middle of a line on: to the end that what comes from the controllers enters it by, or leaves it by.
                if (Follows(arc) && flow.Passes(arc, towards ? end : _net.Across(arc, end)))
                {
                    Cross(arc, end);
                }
            }
        }

        while (queue.TryDequeue(out int node))
        {
            foreach (int arc in _net.ArcsAt(node))
            {
                int other = _net.Across(arc, node);

                if (whole.Arcs.Contains(arc) && Follows(arc) && flow.Passes(arc, towards ? other : node))
                {
                    Cross(arc, other);
                }
            }
        }

        foreach (int arc in part.Arcs)
        {
            _found.Flow[arc] = flow.Indeterminate(arc) || _net.Kind(arc) != ArcKind.Edge ? 3 : flow.Passes(arc, _net.From(arc)) != sink ? 1 : 2;
        }

        if (_how.BitsetAttribute is { } bits)
        {
            long wanted = nodes.Select(n => Value(bits, _net.NodeElement(n), n, -1)).Concat(arcs.Select(a => Value(bits, _net.ArcElement(a), -1, a)))
                .Where(v => !double.IsNaN(v)).Aggregate(0L, (all, v) => all | (long)v);
            Func<int, int, int, bool> shares = (e, n, a) => Value(bits, e, n, a) is var v && (double.IsNaN(v) || ((long)v & wanted) != 0);
            part.Nodes.RemoveWhere(n => !shares(_net.NodeElement(n), n, -1));
            part.Arcs.RemoveWhere(a => !shares(_net.ArcElement(a), -1, a));
        }

        return part;
    }

    /// <summary>Upstream and downstream by the direction the lines themselves say.</summary>
    private Reached Digitized()
    {
        bool against = _asked.Type == TraceType.Upstream;
        Reached covered = new([], []);
        Queue<int> queue = new();

        // 0: not that way. 1: that way. 2: nothing says.
        int Direction(int arc, int from)
        {
            if (_net.Kind(arc) == ArcKind.Inside)
            {
                return !_net.OneWay(arc) || _net.From(arc) == from != against ? 1 : 0;
            }

            if (_net.Kind(arc) == ArcKind.Association)
            {
                return 1;
            }

            int flow = _net.Elements[_net.ArcElement(arc)].Flow;
            return flow is not (0 or 1 or 2) ? 2 : (_net.From(arc) == from == (flow != 2)) != against ? 1 : 0;
        }

        void Visit(int node, bool start)
        {
            if (covered.Nodes.Add(node))
            {
                if (StopsAtNode(node) && !(start && _how.IgnoreBarriersAtStarts))
                {
                    covered.Ends.Add(node);
                }
                else
                {
                    queue.Enqueue(node);
                }
            }
        }

        foreach (int node in _startNodes)
        {
            Visit(node, true);
        }

        void Cross(int arc, int from, bool start)
        {
            covered.Arcs.Add(arc);
            _found.Flow[arc] = _net.Kind(arc) != ArcKind.Edge ? 3 : _net.Elements[_net.ArcElement(arc)].Flow is var f && f is 0 or 1 ? 1 : f == 2 ? 2 : 3;

            if (StopsAtArc(arc) && !(start && _how.IgnoreBarriersAtStarts))
            {
                covered.StoppedArcs.Add(arc);
            }
            else
            {
                Visit(_net.Across(arc, from), false);
            }
        }

        foreach (int arc in _startArcs)
        {
            foreach (int end in (int[])[_net.From(arc), _net.To(arc)])
            {
                if (Direction(arc, end) == 1 || (Direction(arc, end) == 2 && _how.AllowIndeterminate))
                {
                    Cross(arc, end, true);
                }
            }

            covered.Arcs.Add(arc);
        }

        while (queue.TryDequeue(out int node))
        {
            foreach (int arc in _net.ArcsAt(node))
            {
                if (!covered.Arcs.Contains(arc) && Direction(arc, node) is var d && (d == 1 || (d == 2 && _how.AllowIndeterminate)))
                {
                    Cross(arc, node, false);
                }
            }
        }

        return covered;
    }

    private Reached Loops()
    {
        Reached whole = Reach(_startNodes, _startArcs, Way.Any);
        int root = whole.Nodes.FirstOrDefault(n => !whole.Ends.Contains(n), -1);

        if (root < 0)
        {
            return new Reached([], []);
        }

        Blocks blocks = BlocksOf(whole, [root]);
        Reached loops = new([], []);

        foreach (Block block in blocks.All.Where(b => b.Loop))
        {
            if (_how.BitsetAttribute is { } bits)
            {
                long all = block.Arcs.Where(a => a >= 0).Select(a => Value(bits, _net.ArcElement(a), -1, a)).Where(v => !double.IsNaN(v)).Aggregate(-1L, (x, v) => x & (long)v);

                if (all == 0)
                {
                    continue;
                }
            }

            loops.Arcs.UnionWith(block.Arcs.Where(a => a >= 0));
            loops.Nodes.UnionWith(block.Nodes.Append(block.Entry).Where(n => n >= 0));
        }

        return loops;
    }

    // ---- Ways between places ----

    private double Cost(string attribute, int element, int node, int arc) => Share(attribute, element, node, arc) is var v && (double.IsNaN(v) || v < 0) ? 0 : v;

    private Reached Paths()
    {
        bool shortest = _asked.Type == TraceType.ShortestPath;
        string? cost = _how.CostAttribute ?? (shortest ? throw new TraceException(
            "A shortest path needs a shortestPathNetworkAttributeName: what a way costs, such as a length.") : null);

        (List<Place> from, List<Place> to) = ([.. _asked.Starts.Select(PlaceOf)], [.. _asked.Stops.Select(PlaceOf)]);

        if (shortest && to.Count == 0)
        {
            if (from.Count != 2)
            {
                throw new TraceException($"A shortest path is between two starting points, and {from.Count} were given.");
            }

            (from, to) = ([from[0]], [from[1]]);
        }

        if (to.Count == 0)
        {
            throw new TraceException("A path trace needs at least one stoppingPoint in 'traceLocations'.");
        }

        Reached all = new([], []);

        for (int s = 0; s < from.Count; s++)
        {
            for (int t = 0; t < to.Count; t++)
            {
                List<TracePath> ways = Ways(from[s], to[t], cost, shortest ? 1 : _how.Paths, shortest ? int.MaxValue : _how.Hops, s, t);

                foreach (TracePath way in ways)
                {
                    all.Nodes.UnionWith(way.Nodes);
                    all.Arcs.UnionWith(way.Arcs);
                }

                _found.Paths.AddRange(ways);
            }
        }

        if (_found.Paths.Count == 0)
        {
            _found.Warnings.Add("No way was found between the given places.");
        }

        return all;
    }

    /// <summary>A place on the graph: a node, or a point on an arc.</summary>
    private readonly record struct Place(int[] Nodes, int Arc, double Along);

    private Place PlaceOf(TraceLocation at)
    {
        HashSet<int> nodes = [], arcs = [];
        Locate(at, nodes, arcs, "starting point");
        return arcs.Count > 0 ? new Place([], arcs.First(), at.PercentAlong ?? 0) : new Place([.. nodes], -1, 0);
    }

    /// <summary>The least costly ways, one after another, each unlike those before it (Yen's algorithm).</summary>
    private List<TracePath> Ways(Place from, Place to, string? cost, int most, int hops, int s, int t)
    {
        List<TracePath> ways = [];

        if (Least(from, to, cost, hops, [], [], s, t) is not { } first)
        {
            return ways;
        }

        ways.Add(first);
        List<TracePath> waiting = [];

        while (ways.Count < most)
        {
            TracePath last = ways[^1];

            for (int i = 0; i < last.Nodes.Count; i++)
            {
                int[] root = [.. last.Nodes.Take(i)];
                HashSet<int> barred = [.. ways.Where(w => w.Nodes.Count > i && w.Nodes.Take(i + 1).SequenceEqual(last.Nodes.Take(i + 1)) && w.Arcs.Count > i)
                    .Select(w => w.Arcs[Math.Min(w.Arcs.Count - 1, i + (from.Arc >= 0 ? 1 : 0))])];
                TracePath? spur = Least(new Place([last.Nodes[i]], -1, 0), to, cost, hops, barred, [.. root], s, t);

                if (spur is null)
                {
                    continue;
                }

                int kept = i + (from.Arc >= 0 ? 1 : 0);
                int[] arcs = [.. last.Arcs.Take(kept), .. spur.Arcs], nodes = [.. root, .. spur.Nodes];

                if (ways.Concat(waiting).Any(w => w.Arcs.SequenceEqual(arcs)) || Hops(arcs) > hops)
                {
                    continue;
                }

                waiting.Add(new TracePath(s, t, Costs(from, to, arcs, nodes, cost), arcs, nodes));
            }

            if (waiting.Count == 0)
            {
                break;
            }

            TracePath best = waiting.MinBy(w => w.Cost)!;
            waiting.Remove(best);
            ways.Add(best);
        }

        return ways;
    }

    private int Hops(IReadOnlyList<int> arcs) => arcs.Sum(a => _net.Kind(a) == ArcKind.Inside ? 2 : 1);

    private double Costs(Place from, Place to, int[] arcs, int[] nodes, string? cost)
    {
        if (cost is null)
        {
            return Hops(arcs);
        }

        double sum = nodes.Sum(n => Cost(cost, _net.NodeElement(n), n, -1));

        for (int i = 0; i < arcs.Length; i++)
        {
            double whole = _net.Kind(arcs[i]) != ArcKind.Edge ? 0 : Cost(cost, _net.ArcElement(arcs[i]), -1, arcs[i]);
            bool first = i == 0 && from.Arc == arcs[i], last = i == arcs.Length - 1 && to.Arc == arcs[i];
            sum += whole * PartOf(arcs[i], first ? from.Along : null, last ? to.Along : null, nodes.Length == 0 ? -1 : first ? nodes[0] : nodes[^1]);
        }

        return sum;
    }

    private double PartOf(int arc, double? leaving, double? arriving, int node)
    {
        (double a, double b) = _net.Part(arc);

        if (b <= a)
        {
            return 1;
        }

        double F(double along) => Math.Clamp((along - a) / (b - a), 0, 1);
        return (leaving, arriving) switch
        {
            ({ } x, { } y) => Math.Abs(F(y) - F(x)),
            ({ } x, null) => _net.To(arc) == node ? 1 - F(x) : F(x),
            (null, { } y) => _net.From(arc) == node ? F(y) : 1 - F(y),
            _ => 1,
        };
    }

    private TracePath? Least(Place from, Place to, string? cost, int hops, HashSet<int> barredArcs, HashSet<int> barredNodes, int s, int t)
    {
        double Weight(int arc) => cost is null ? _net.Kind(arc) == ArcKind.Inside ? 2 : 1 : _net.Kind(arc) == ArcKind.Edge ? Cost(cost, _net.ArcElement(arc), -1, arc) : 0;
        double NodeWeight(int node) => cost is null ? 0 : Cost(cost, _net.NodeElement(node), node, -1);

        if (from.Arc >= 0 && from.Arc == to.Arc)
        {
            return new TracePath(s, t, cost is null ? 1 : Weight(from.Arc) * PartOf(from.Arc, from.Along, to.Along, -1), [from.Arc], []);
        }

        Dictionary<int, double> best = [];
        Dictionary<int, (int Node, int Arc, int Hops)> by = [];
        PriorityQueue<(int Node, double At, int Hops), double> queue = new();
        HashSet<int> done = [];

        void Offer(int node, double at, int before, int arc, int hop)
        {
            if (barredNodes.Contains(node) || hop > hops)
            {
                return;
            }

            at += NodeWeight(node);

            if (!best.TryGetValue(node, out double there) || at < there)
            {
                best[node] = at;
                by[node] = (before, arc, hop);
                queue.Enqueue((node, at, hop), at);
            }
        }

        if (from.Arc >= 0)
        {
            if (barredArcs.Contains(from.Arc))
            {
                return null;
            }

            foreach (int end in (int[])[_net.From(from.Arc), _net.To(from.Arc)])
            {
                Offer(end, Weight(from.Arc) * PartOf(from.Arc, from.Along, null, end), -1, from.Arc, 1);
            }
        }
        else
        {
            foreach (int node in from.Nodes)
            {
                Offer(node, 0, -1, -1, 0);
            }
        }

        double least = double.PositiveInfinity;
        int last = -1;

        while (queue.TryDequeue(out (int Node, double At, int Hops) head, out _))
        {
            if (head.At >= least || !done.Add(head.Node))
            {
                continue;
            }

            bool start = from.Nodes.Contains(head.Node);

            if (to.Nodes.Contains(head.Node))
            {
                (least, last) = (head.At, head.Node);
                break;
            }

            if (to.Arc >= 0 && !barredArcs.Contains(to.Arc) && (_net.From(to.Arc) == head.Node || _net.To(to.Arc) == head.Node))
            {
                double end = head.At + (Weight(to.Arc) * PartOf(to.Arc, null, to.Along, head.Node));

                if (end < least)
                {
                    (least, last) = (end, head.Node);
                }
            }

            if (StopsAtNode(head.Node) && !(start && _how.IgnoreBarriersAtStarts))
            {
                continue;
            }

            foreach (int arc in _net.ArcsAt(head.Node))
            {
                if (!barredArcs.Contains(arc) && Passes(arc, head.Node, Way.Any) && !StopsAtArc(arc))
                {
                    Offer(_net.Across(arc, head.Node), head.At + Weight(arc), head.Node, arc, head.Hops + (_net.Kind(arc) == ArcKind.Inside ? 2 : 1));
                }
            }
        }

        if (last < 0)
        {
            return null;
        }

        List<int> arcs = [], nodes = [];

        if (to.Arc >= 0)
        {
            arcs.Add(to.Arc);
        }

        for (int node = last; node >= 0;)
        {
            nodes.Add(node);
            (int before, int arc, _) = by[node];

            if (arc >= 0)
            {
                arcs.Add(arc);
            }

            node = before;
        }

        arcs.Reverse();
        nodes.Reverse();
        return Hops(arcs) > hops ? null : new TracePath(s, t, least, arcs, nodes);
    }

    // ---- What has to be closed ----

    private Reached Isolation()
    {
        if (_how.Filters.Count == 0 && _asked.FilterBarriers.Count == 0)
        {
            throw new TraceException("An isolation needs filterBarriers: which features can be closed, such as those of the category Isolating.");
        }

        HashSet<int> filterNodes = [], filterArcs = [];

        foreach (TraceLocation at in _asked.FilterBarriers)
        {
            Locate(at, filterNodes, filterArcs, "filter barrier");
        }

        bool Closes(int node) => filterNodes.Contains(node) || (Within(_how.FilterScope, false) && Hold(_how.Filters, _net.NodeElement(node), node, -1));
        bool ClosesArc(int arc) => filterArcs.Contains(arc) || (_net.Kind(arc) == ArcKind.Edge && Within(_how.FilterScope, true) && Hold(_how.Filters, _net.ArcElement(arc), -1, arc));

        List<int> controllers = Controllers();
        NetworkTier tier = Tier();
        Reached whole = SubnetworkOf(controllers);
        HashSet<int> ofTier = OfTier(tier);

        // The part that goes dry whatever is closed: what the starting points reach without passing anything that closes.
        Reached zone = Reach(_startNodes, _startArcs, Way.Any, ofTier, whole.Nodes.Contains, Closes, ClosesArc);
        HashSet<int> closing = [.. zone.Ends.Where(Closes)];
        HashSet<int> closingArcs = [.. zone.StoppedArcs.Where(ClosesArc)];

        if (zone.Nodes.Any(n => controllers.Contains(n) && !closing.Contains(n)))
        {
            _found.Warnings.Add("A subnetwork controller is on this side of everything that can be closed, so closing them does not cut the starting points off.");
        }

        // Of those, only what the flow reaches without passing the part itself has to be closed.
        Reached fed = Reach([.. controllers.Where(c => !zone.Nodes.Contains(c) || closing.Contains(c))], [], OutOf(tier), ofTier,
            whole.Nodes.Contains, n => closing.Contains(n), a => closingArcs.Contains(a) || zone.Arcs.Contains(a));
        Reached answer = new([.. closing.Where(n => fed.Nodes.Contains(n))], [.. closingArcs.Where(a => _net.From(a) is var x && (fed.Nodes.Contains(x) || fed.Nodes.Contains(_net.To(a))))]);
        answer.Nodes.UnionWith(controllers.Where(c => closing.Contains(c)));

        if (answer.Nodes.Count + answer.Arcs.Count == 0)
        {
            _found.Warnings.Add("No isolating feature was discovered.");
            return answer;
        }

        // Starting points that are themselves closed isolate nothing but themselves.
        if (_how.IncludeIsolated && (zone.Arcs.Count > 0 || zone.Nodes.Any(n => !closing.Contains(n))))
        {
            answer.Nodes.UnionWith(whole.Nodes.Where(n => !fed.Nodes.Contains(n)));
            answer.Arcs.UnionWith(whole.Arcs.Where(a => !fed.Arcs.Contains(a)));
        }

        return answer;
    }

    // ---- What is made of what was covered ----

    private Reached Filtered(Reached all)
    {
        HashSet<int> nodes = [], arcs = [];

        foreach (TraceLocation at in _asked.FilterBarriers)
        {
            Locate(at, nodes, arcs, "filter barrier");
        }

        bool subnetwork = _startNodes.Count + _startArcs.Count == 0;
        double[] sums = new double[_how.FunctionFilters.Count];

        bool Past(int element, int node, int arc)
        {
            bool stop = false;

            for (int i = 0; i < sums.Length; i++)
            {
                TraceFunction f = _how.FunctionFilters[i];

                if (Within(_how.FilterScope, arc >= 0) && (f.Conditions.Count == 0 || Hold(f.Conditions, element, node, arc)) 
                    && Share(f.Attribute, element, node, arc) is var v && !double.IsNaN(v))
                {
                    sums[i] = f.Type switch
                    {
                        TraceFunctionType.Count => sums[i] + 1,
                        TraceFunctionType.Subtract => sums[i] - v,
                        TraceFunctionType.Min => sums[i] == 0 ? v : Math.Min(sums[i], v),
                        TraceFunctionType.Max => Math.Max(sums[i], v),
                        _ => sums[i] + v,
                    };
                }

                stop |= Compare(sums[i], f.Operator, f.Value);
            }

            return stop;
        }

        Reached cut = Reach(subnetwork ? [.. NodesOf(_found.Controllers)] : _startNodes, _startArcs, Way.Any, null, all.Nodes.Contains,
            n => Past(_net.NodeElement(n), n, -1) | nodes.Contains(n) | (Within(_how.FilterScope, false) && Hold(_how.Filters, _net.NodeElement(n), n, -1)),
            a => Past(_net.ArcElement(a), -1, a) | arcs.Contains(a) | (_net.Kind(a) == ArcKind.Edge && Within(_how.FilterScope, true) && Hold(_how.Filters, _net.ArcElement(a), -1, a)));
        cut.Arcs.IntersectWith(all.Arcs);
        return cut;
    }

    private Reached Nearest(Reached all)
    {
        string? cost = _how.NearestCost;
        PriorityQueue<int, double> queue = new();
        Dictionary<int, double> best = [];
        HashSet<int> done = [], found = [], elements = [];
        IEnumerable<(int Node, double At)> starts = _startNodes.Concat(_startNodes.Count + _startArcs.Count == 0 ? NodesOf(_found.Controllers) : []).Select(n => (n, 0d))
            .Concat(_startArcs.SelectMany(a =>
            {
                double whole = cost is null ? 1 : Cost(cost, _net.ArcElement(a), -1, a), along = _startAlong.GetValueOrDefault(a, 0.5);
                return ((int, double)[])[(_net.From(a), whole * along), (_net.To(a), whole * (1 - along))];
            }));

        foreach ((int node, double at) in starts.Where(s => all.Nodes.Contains(s.Node)))
        {
            if (!best.TryGetValue(node, out double before) || at < before)
            {
                best[node] = at;
                queue.Enqueue(node, at);
            }
        }

        while (elements.Count < _how.NearestCount && queue.TryDequeue(out int node, out double at))
        {
            if (!done.Add(node))
            {
                continue;
            }

            int element = _net.NodeElement(node);

            if (element >= 0 && !_startNodes.Contains(node) && _net.Elements[element] is var e
                && (_how.NearestAssets.Contains(new AssetFilter(e.SourceId, e.Group, e.Type))
                    || _how.NearestCategories.Any(c => _net.Types[element]?.Categories.Contains(c, StringComparer.OrdinalIgnoreCase) == true)))
            {
                elements.Add(element);
                found.Add(node);
            }

            if (all.Ends.Contains(node))
            {
                continue;
            }

            foreach (int arc in _net.ArcsAt(node))
            {
                int other = _net.Across(arc, node);

                if (all.Arcs.Contains(arc) && all.Nodes.Contains(other))
                {
                    double there = at + (cost is null ? 1 : _net.Kind(arc) == ArcKind.Edge ? Cost(cost, _net.ArcElement(arc), -1, arc) : 0)
                        + (cost is null ? 0 : Cost(cost, _net.NodeElement(other), other, -1));

                    if (!best.TryGetValue(other, out double before) || there < before)
                    {
                        best[other] = there;
                        queue.Enqueue(other, there);
                    }
                }
            }
        }

        _found.FoundNearest = elements.Count == _how.NearestCount;
        return new Reached(found, []);
    }

    private void Answer(Reached reached)
    {
        HashSet<int> elements = [];
        bool filters = _how.OutputFilters.Count > 0 || _how.OutputConditions.Count > 0;

        bool Wanted(int element, int node, int arc) =>
            (_how.OutputFilters.Count == 0 || (element >= 0 && _net.Elements[element] is var e && _how.OutputFilters.Contains(new AssetFilter(e.SourceId, e.Group, e.Type))))
            && (_how.OutputConditions.Count == 0 || Hold(_how.OutputConditions, element, node, arc));

        List<TracedElement> all = [];

        foreach (int node in reached.Nodes)
        {
            if (!_how.IncludeBarriers && reached.Ends.Contains(node))
            {
                continue;
            }

            int element = _net.NodeElement(node);
            all.Add(new TracedElement(element, _net.NodeTerminal(node), 0, 0, node, -1));

            if (element >= 0)
            {
                elements.Add(element);
            }
        }

        foreach (int arc in reached.Arcs)
        {
            if (!_how.IncludeBarriers && reached.StoppedArcs.Contains(arc))
            {
                continue;
            }

            _found.Arcs.Add(arc);

            // The way through a device is answered as a part of it, 0 to 1, beside its terminals.
            if (_net.Kind(arc) != ArcKind.Association)
            {
                (double from, double to) = _net.Part(arc);
                all.Add(new TracedElement(_net.ArcElement(arc), 0, from, to, -1, arc));
                elements.Add(_net.ArcElement(arc));
            }
        }

        foreach (TraceFunction f in _how.Functions)
        {
            _found.Functions.Add(new TraceFunctionResult(f, Total(f, all)));
        }

        foreach (int beside in Associated(elements))
        {
            // ArcGIS answers them by their first terminal, but for a line, which has none.
            all.Add(new TracedElement(beside, _net.Sources[beside].IsEdge ? 0 : _net.TerminalsOf(beside).Terminals[0].Id, 0, 0, -1, -1));
        }

        _found.Elements.AddRange(filters ? all.Where(e => Wanted(e.Element, e.Node, e.Arc)) : all);
    }

    private double Total(TraceFunction f, List<TracedElement> of)
    {
        int count = 0;
        double sum = 0, least = double.PositiveInfinity, most = double.NegativeInfinity;
        bool first = true, share = _net.Definition.Attributes[_attributes[f.Attribute]].Apportionable;
        HashSet<int> seen = [];

        foreach (TracedElement e in of)
        {
            // A device is once in a sum however many of its terminals were reached, and so is a line whose value is not by length.
            // Each part's share of a line is counted, as ArcGIS counts them.
            if (e.Element < 0 || (f.Conditions.Count > 0 && !Hold(f.Conditions, e.Element, e.Node, e.Arc)))
            {
                continue;
            }

            double value = Value(f.Attribute, e.Element, e.Node, e.Arc);
            bool again = !seen.Add(e.Element);

            bool each = share && e.Arc >= 0 && _net.Kind(e.Arc) == ArcKind.Edge;

            if (double.IsNaN(value) || (again && !each))
            {
                continue;
            }

            count++;
            value = share && e.Arc >= 0 ? value * (e.To - e.From) * _beyondStart.GetValueOrDefault(e.Arc, 1) : value;
            sum = f.Type == TraceFunctionType.Subtract && !first ? sum - value : sum + value;
            least = Math.Min(least, value);
            most = Math.Max(most, value);
            first = false;
        }

        return f.Type switch
        {
            TraceFunctionType.Count => count,
            TraceFunctionType.Average => count == 0 ? 0 : sum / count,
            TraceFunctionType.Min => count == 0 ? 0 : least,
            TraceFunctionType.Max => count == 0 ? 0 : most,
            _ => sum,
        };
    }

    /// <summary>What the results are in, on and made of, by the associations, as far as the caller asked.</summary>
    private List<int> Associated(HashSet<int> elements)
    {
        List<int> found = [];

        if (!_how.IncludeContainers && !_how.IncludeContent && !_how.IncludeStructures)
        {
            return found;
        }

        ILookup<Guid, UtilityAssociation> above = _net.Associations.Where(a => a.Kind is AssociationKind.Containment or AssociationKind.Attachment).ToLookup(a => a.ToId);
        ILookup<Guid, UtilityAssociation> below = _net.Associations.Where(a => a.Kind == AssociationKind.Containment).ToLookup(a => a.FromId);
        HashSet<int> seen = [.. elements];

        void Take(Guid id, Queue<int> next)
        {
            if (_net.IndexOf.TryGetValue(id, out int e) && seen.Add(e))
            {
                found.Add(e);
                next.Enqueue(e);
            }
        }

        if (_how.IncludeContent)
        {
            Queue<int> queue = new(elements);

            while (queue.TryDequeue(out int e))
            {
                foreach (UtilityAssociation a in below[_net.Elements[e].GlobalId])
                {
                    Take(a.ToId, queue);
                }
            }
        }

        if (_how.IncludeContainers || _how.IncludeStructures)
        {
            Queue<int> queue = new([.. seen]);
            HashSet<int> stopped = [], passed = [.. seen];

            while (queue.TryDequeue(out int e))
            {
                foreach (UtilityAssociation a in above[_net.Elements[e].GlobalId])
                {
                    bool contains = a.Kind == AssociationKind.Containment;

                    if ((contains ? stopped.Contains(e) : !_how.IncludeStructures) || !_net.IndexOf.TryGetValue(a.FromId, out int over))
                    {
                        continue;
                    }

                    // A structure holds what is in the thing on it, whether or not the thing itself was asked for.
                    if (contains && !_how.IncludeContainers)
                    {
                        if (passed.Add(over))
                        {
                            queue.Enqueue(over);
                        }

                        continue;
                    }

                    if (contains && _how.ToFirstSpatialContainer && _net.Sources[over].HasGeometry)
                    {
                        stopped.Add(over);
                    }

                    Take(a.FromId, queue);
                }
            }
        }

        return found;
    }
}
