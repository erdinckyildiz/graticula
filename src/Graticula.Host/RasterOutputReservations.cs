using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Graticula.Host;

/// <summary>
/// The output names the portal's <c>createService</c> with <c>outputType=imageService</c> has promised a member —
/// ADR-325 §5.12: the ArcGIS API for Python's <c>generate_raster</c> first asks the portal for an empty image service and
/// then sends <c>GenerateRaster</c> its item id in <c>outputName.itemProperties.itemId</c> (observed 2026-12-08).
/// </summary>
/// <remarks>
/// <para>
/// <b>A promise in memory, not an item.</b> An image service here is made from a file; there is no empty one to create.
/// What the portal answers is an id this server will accept, from the same member and for the same name, as the output
/// of one GenerateRaster within <see cref="Lifetime"/>. A restart forgets it, and the submission that names it is refused
/// by name — the client asked seconds before. INFERRED (ADR-325 §5.11 h).
/// </para>
/// <para>
/// <b>Once the run succeeds</b> the id stands for the image service it made, so a client that reads the item it was
/// promised (the Python API does) finds the result.
/// </para>
/// </remarks>
internal sealed class RasterOutputReservations
{
    /// <summary>How long a promise holds.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>The most promises one member may hold at once.</summary>
    public const int PerMember = 20;

    private readonly ConcurrentDictionary<string, Reservation> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _clock;

    /// <summary>Creates the store.</summary>
    /// <param name="clock">The clock.</param>
    public RasterOutputReservations(TimeProvider clock) => _clock = clock;

    /// <summary>One promise.</summary>
    /// <param name="Owner">Whom it was made to.</param>
    /// <param name="Name">The image service's name.</param>
    /// <param name="Folder">The owner's content folder the result goes into, or null.</param>
    /// <param name="Expires">When it lapses, unless fulfilled.</param>
    /// <param name="Made">The qualified name of the image service that fulfilled it, once one did.</param>
    /// <param name="Details">The summary, description and tags its owner gave the item before it was written.</param>
    internal sealed record Reservation(Guid Owner, string Name, Guid? Folder, DateTimeOffset Expires, string? Made = null, ItemDetails? Details = null);

    /// <summary>Promises a name; null when the member already holds <see cref="PerMember"/>.</summary>
    /// <param name="owner">Who.</param>
    /// <param name="name">The name.</param>
    /// <param name="folder">Their folder, or null.</param>
    /// <returns>The id, 32 hex characters, or null.</returns>
    public string? Reserve(Guid owner, string name, Guid? folder)
    {
        Sweep();

        if (_held.Values.Count(r => r.Owner == owner && r.Made is null) >= PerMember)
        {
            return null;
        }

        string id = Guid.NewGuid().ToString("N");
        _held[id] = new Reservation(owner, name, folder, _clock.GetUtcNow() + Lifetime);
        return id;
    }

    /// <summary>A live promise made to this member, or null.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="owner">Who asks.</param>
    /// <returns>The promise.</returns>
    public Reservation? Find(string id, Guid owner) =>
        _held.TryGetValue(id, out Reservation? held) && held.Owner == owner && (held.Made is not null || held.Expires > _clock.GetUtcNow())
            ? held
            : null;

    /// <summary>Marks a promise fulfilled by the image service a run made.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="qualifiedName">The image service.</param>
    public void Fulfil(string id, string qualifiedName)
    {
        if (_held.TryGetValue(id, out Reservation? held))
        {
            _held[id] = held with { Made = qualifiedName, Expires = _clock.GetUtcNow() + Lifetime };
        }
    }

    /// <summary>Keeps the item details its owner gave a promise that is not yet written.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="details">The details, each null where not given.</param>
    public void Describe(string id, ItemDetails details)
    {
        if (_held.TryGetValue(id, out Reservation? held) && held.Made is null)
        {
            ItemDetails was = held.Details ?? new ItemDetails(null, null, null);
            _held[id] = held with
            {
                Details = new ItemDetails(details.Snippet ?? was.Snippet, details.Description ?? was.Description, details.Tags ?? was.Tags),
            };
        }
    }

    /// <summary>Forgets a promise — its owner deleted the item the portal answered for it.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="owner">Who asks.</param>
    /// <returns>Whether there was one of theirs.</returns>
    public bool Release(string id, Guid owner) =>
        _held.TryGetValue(id, out Reservation? held) && held.Owner == owner && _held.TryRemove(id, out _);

    private void Sweep()
    {
        DateTimeOffset now = _clock.GetUtcNow();

        foreach ((string id, Reservation held) in _held)
        {
            if (held.Expires <= now)
            {
                _held.TryRemove(id, out _);
            }
        }
    }
}
