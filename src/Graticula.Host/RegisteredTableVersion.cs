using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Catalog;

namespace Graticula.Host;

/// <summary>
/// What a registered layer's table is now, as a string that moves when its rows do — for what is built in memory from a
/// registered layer and must notice an edit made outside this server (D-526 locators, D-510 networks).
/// </summary>
/// <remarks>
/// <para>
/// <b>The table's cache validator, read before the build</b> — <see cref="ISourceCacheValidator"/>, which on PostGIS is
/// one catalogue read of the table's write counters, file node and statistics reset times, with no scan of the table
/// (D-266, <c>PostGisFeatureSource.CacheValidatorAsync</c>). It moves on every insert, update, delete and
/// <c>TRUNCATE</c>, also one rolled back (a needless rebuild, never a stale index), and is late by up to ten seconds,
/// the time a writing backend may take to send its counts. A hosted layer needs none of it: this server sees each write
/// and records it in <c>DataChangedAt</c>.
/// </para>
/// <para>
/// <b>Null where the source cannot say</b> — a view, a partitioned table, a standby, a provider with no validator, or a
/// read that failed. The caller keeps the rule it had before for those: the locator's age limit, the network's Rebuild.
/// Reading it never throws: an index that cannot be checked keeps answering.
/// </para>
/// <para>
/// <b>Read before the rows are read, not after</b>, so an edit that lands during a build leaves the build stamped with
/// the version before it and the next request rebuilds — never a build of old rows stamped as new.
/// </para>
/// </remarks>
internal static class RegisteredTableVersion
{
    /// <summary>The table's version, or null for a hosted layer or a source that cannot say.</summary>
    /// <param name="contexts">Where a layer's source is opened.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>An opaque version, compared byte for byte, or null.</returns>
    public static async Task<string?> OfAsync(ServiceContexts contexts, PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(layer);

        if (layer.Definition.IsHosted)
        {
            return null;
        }

        try
        {
            (IFeatureSource source, _) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            return source is ISourceCacheValidator validator
                ? await validator.CacheValidatorAsync(cancellation).ConfigureAwait(false)
                : null;
        }
#pragma warning disable CA1031
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // Any provider's failure: the index that answers now keeps answering, and the caller's older rule applies.
            return null;
        }
    }
}
