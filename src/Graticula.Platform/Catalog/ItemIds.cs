using System;
using System.Threading;

namespace Graticula.Platform.Catalog;

/// <summary>
/// Where a new item's id comes from — ADR-383 §5.3. An item brought from another deployment keeps the id it had there, so that
/// what names it still does; everything else gets a new one.
/// </summary>
/// <remarks>
/// <b>Given to the flow, not to twelve method signatures.</b> An import adds an item through the same doors a member uses, and
/// the id has to reach the insert at the end of them. It is taken once: the first item made while it is offered has it, and
/// whatever that act makes besides — a layer's own rows, a folder — is numbered as ever.
/// </remarks>
public static class ItemIds
{
    private static readonly AsyncLocal<Offer?> Offered = new();

    /// <summary>Offers an id to the next item made in this flow, until the answer is disposed.</summary>
    /// <param name="id">The id.</param>
    /// <returns>What ends the offer.</returns>
    public static IDisposable Keep(Guid id)
    {
        Offer offer = new(id);
        Offered.Value = offer;
        return offer;
    }

    /// <summary>The id for an item about to be made: the one offered, or a new one.</summary>
    /// <returns>The id.</returns>
    public static Guid Next() => Offered.Value?.Take() ?? Guid.NewGuid();

    private sealed class Offer(Guid id) : IDisposable
    {
        private int _taken;

        public Guid? Take() => Interlocked.Exchange(ref _taken, 1) == 0 ? id : null;

        public void Dispose() => Interlocked.Exchange(ref _taken, 1);
    }
}
