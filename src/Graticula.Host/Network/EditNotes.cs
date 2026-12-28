using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Network;

/// <summary>
/// What an operation on a network wrote, as <c>serviceEdits</c> answers it: each layer's rows as they were and as they are.
/// </summary>
/// <param name="read">Reads rows of a layer as its query answers them.</param>
/// <param name="most">The most rows answered; past them the client is told that its limit was exceeded.</param>
internal sealed class EditNotes(Func<PublishedLayer, IReadOnlyList<long>, Task<Dictionary<long, JsonNode>>> read, int most)
{
    private sealed record Layer(Dictionary<long, JsonNode> Before, HashSet<long> Added, HashSet<long> Changed, Dictionary<long, JsonNode> Gone)
    {
        public Dictionary<long, JsonNode> Now { get; set; } = [];
    }

    private readonly SortedDictionary<int, Layer> _layers = [];
    private int _count;

    /// <summary>Whether more was written than is answered.</summary>
    public bool Exceeded => _count > most;

    private Layer Of(PublishedLayer layer) => _layers.TryGetValue(layer.LayerIndex, out Layer? there) ? there
        : _layers[layer.LayerIndex] = new Layer([], [], [], []);

    /// <summary>Notes rows before they are changed or taken away.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="changed">Those to change.</param>
    /// <param name="gone">Those to take away.</param>
    /// <returns>When they are read.</returns>
    public async Task BeforeAsync(PublishedLayer layer, IReadOnlyList<long> changed, IReadOnlyList<long> gone)
    {
        _count += changed.Count + gone.Count;

        if (Exceeded || changed.Count + gone.Count == 0)
        {
            return;
        }

        Layer notes = Of(layer);
        Dictionary<long, JsonNode> were = await read(layer, [.. changed.Concat(gone).Distinct()]).ConfigureAwait(false);

        foreach (long id in changed.Where(id => !notes.Added.Contains(id) && were.ContainsKey(id)))
        {
            notes.Before.TryAdd(id, were[id]);
        }

        foreach (long id in gone)
        {
            notes.Changed.Remove(id);

            // What the operation added itself and took away again was never there for the client.
            if (!notes.Added.Remove(id) && (notes.Before.GetValueOrDefault(id) ?? were.GetValueOrDefault(id)) is { } was)
            {
                notes.Gone[id] = was;
            }
        }
    }

    /// <summary>Notes rows after they were added or changed.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="added">Those added.</param>
    /// <param name="changed">Those changed.</param>
    /// <returns>When they are read.</returns>
    public async Task AfterAsync(PublishedLayer layer, IReadOnlyList<long> added, IReadOnlyList<long> changed)
    {
        _count += added.Count;

        if (Exceeded || added.Count + changed.Count == 0)
        {
            return;
        }

        Layer notes = Of(layer);
        notes.Added.UnionWith(added);
        notes.Changed.UnionWith(changed.Where(id => !notes.Added.Contains(id)));

        foreach ((long id, JsonNode now) in await read(layer, [.. added.Concat(changed).Distinct()]).ConfigureAwait(false))
        {
            notes.Now[id] = now;
        }
    }

    /// <summary>The answer.</summary>
    /// <returns><c>serviceEdits</c>.</returns>
    public JsonArray Answer()
    {
        JsonArray all = [];

        foreach ((int id, Layer layer) in Exceeded ? [] : _layers.AsEnumerable())
        {
            JsonObject edited = [];

            void Say(string name, IEnumerable<JsonNode?> rows)
            {
                JsonArray list = [.. rows.Select(r => r?.DeepClone())];

                if (list.Count > 0)
                {
                    edited[name] = list;
                }
            }

            Say("adds", layer.Added.Select(id => layer.Now.GetValueOrDefault(id)).Where(r => r is not null));
            Say("updates", layer.Changed.Where(r => layer.Before.ContainsKey(r) && layer.Now.ContainsKey(r))
                .Select(r => new JsonArray(layer.Before[r].DeepClone(), layer.Now[r].DeepClone())));
            Say("deletes", layer.Gone.Values);

            if (edited.Count > 0)
            {
                all.Add((JsonNode)new JsonObject { ["id"] = id, ["editedFeatures"] = edited });
            }
        }

        return all;
    }
}
