using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Network.Utility;

/// <summary>
/// Which ways each arc can be passed by what leaves a subnetwork's controllers — ADR-370 §5.4.
/// </summary>
/// <remarks>
/// An arc can carry the flow from one end when that end is reached without the arc: over a bridge that is one way, and round a
/// loop it is both, which is what ArcGIS calls indeterminate. In the terms of a directed graph: the arc's other way is not what
/// every road from the controllers to that end passes, its immediate dominator. Dominators are found by the iteration of
/// Cooper, Harvey and Kennedy ("A Simple, Fast Dominance Algorithm"), over a graph in which each way of an arc is a vertex.
/// </remarks>
internal sealed class UtilityFlow
{
    private readonly UtilityTopology _net;
    private readonly HashSet<int> _forward = [];
    private readonly HashSet<int> _backward = [];

    /// <summary>Finds them.</summary>
    /// <param name="net">The network.</param>
    /// <param name="nodes">The nodes that were covered.</param>
    /// <param name="arcs">The arcs that were covered.</param>
    /// <param name="stops">Nodes that are met and not passed.</param>
    /// <param name="stopped">Arcs that are met and not passed.</param>
    /// <param name="roots">The controllers.</param>
    /// <param name="reversed">Whether directional devices are passed against their direction: a network that flows to its controllers.</param>
    public UtilityFlow(
        UtilityTopology net, IReadOnlySet<int> nodes, IReadOnlySet<int> arcs, IReadOnlySet<int> stops, IReadOnlySet<int> stopped,
        IReadOnlyCollection<int> roots, bool reversed)
    {
        _net = net;

        // Vertices: 0 the source of all, then the nodes, then two for each arc, its way with the drawing and its way against.
        int[] of = [.. nodes], arc = [.. arcs];
        Dictionary<int, int> vertex = new(of.Length);

        for (int i = 0; i < of.Length; i++)
        {
            vertex[of[i]] = i + 1;
        }

        int first = of.Length + 1, count = first + (arc.Length * 2);
        List<int>[] next = new List<int>[count], before = new List<int>[count];

        for (int i = 0; i < count; i++)
        {
            (next[i], before[i]) = ([], []);
        }

        void Join(int a, int b)
        {
            next[a].Add(b);
            before[b].Add(a);
        }

        foreach (int root in roots.Where(vertex.ContainsKey).Distinct())
        {
            Join(0, vertex[root]);
        }

        for (int i = 0; i < arc.Length; i++)
        {
            int from = net.From(arc[i]), to = net.To(arc[i]);

            void Way(int a, int b, int by)
            {
                if (!stops.Contains(a) && vertex.TryGetValue(a, out int one))
                {
                    Join(one, by);

                    if (!stopped.Contains(arc[i]) && vertex.TryGetValue(b, out int other))
                    {
                        Join(by, other);
                    }
                }
            }

            if (!net.OneWay(arc[i]) || !reversed)
            {
                Way(from, to, first + (i * 2));
            }

            if (!net.OneWay(arc[i]) || reversed)
            {
                Way(to, from, first + (i * 2) + 1);
            }
        }

        int[] dominator = Dominators(next, before);

        for (int i = 0; i < arc.Length; i++)
        {
            int with = first + (i * 2), against = with + 1;

            if (dominator[with] >= 0 && dominator[dominator[with]] != against)
            {
                _forward.Add(arc[i]);
            }

            if (dominator[against] >= 0 && dominator[dominator[against]] != with)
            {
                _backward.Add(arc[i]);
            }
        }
    }

    /// <summary>Whether what comes from the controllers can pass an arc from one of its ends.</summary>
    /// <param name="arc">The arc.</param>
    /// <param name="from">The end.</param>
    /// <returns>True when it can.</returns>
    public bool Passes(int arc, int from) => (_net.From(arc) == from && _forward.Contains(arc)) || (_net.To(arc) == from && _backward.Contains(arc));

    /// <summary>Whether it can pass both ways, so that nothing says which it does.</summary>
    /// <param name="arc">The arc.</param>
    /// <returns>True when it can.</returns>
    public bool Indeterminate(int arc) => _forward.Contains(arc) == _backward.Contains(arc);

    private static int[] Dominators(List<int>[] next, List<int>[] before)
    {
        int[] dominator = new int[next.Length], order = new int[next.Length];
        Array.Fill(dominator, -1);
        Array.Fill(order, -1);
        List<int> post = [];
        bool[] seen = new bool[next.Length];
        Stack<(int Vertex, int At)> stack = new();
        stack.Push((0, 0));
        seen[0] = true;

        while (stack.TryPop(out (int Vertex, int At) top))
        {
            if (top.At < next[top.Vertex].Count)
            {
                stack.Push((top.Vertex, top.At + 1));
                int to = next[top.Vertex][top.At];

                if (!seen[to])
                {
                    seen[to] = true;
                    stack.Push((to, 0));
                }
            }
            else
            {
                order[top.Vertex] = post.Count;
                post.Add(top.Vertex);
            }
        }

        dominator[0] = 0;
        bool changed = true;

        while (changed)
        {
            changed = false;

            for (int i = post.Count - 2; i >= 0; i--)
            {
                int v = post[i], found = -1;

                foreach (int p in before[v])
                {
                    if (dominator[p] >= 0)
                    {
                        found = found < 0 ? p : Meet(p, found);
                    }
                }

                if (dominator[v] != found)
                {
                    dominator[v] = found;
                    changed = true;
                }
            }
        }

        return dominator;

        int Meet(int a, int b)
        {
            while (a != b)
            {
                while (order[a] < order[b])
                {
                    a = dominator[a];
                }

                while (order[b] < order[a])
                {
                    b = dominator[b];
                }
            }

            return a;
        }
    }
}
