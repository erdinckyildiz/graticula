using System;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>A service's parcel fabric, as it is kept — ADR-371.</summary>
/// <param name="ServiceId">The service.</param>
/// <param name="Definition">Which layer is what in it, as JSON.</param>
/// <param name="ChangedAt">When the description was last written.</param>
public sealed record ParcelFabricRecord(Guid ServiceId, string Definition, DateTimeOffset ChangedAt);

/// <summary>What the features of one version were when its topology was last validated.</summary>
/// <param name="Body">Their marks, as the snapshot writes them.</param>
/// <param name="ValidatedAt">When.</param>
/// <param name="Stamp">A name of its own for this writing.</param>
public sealed record ParcelTopologyRecord(byte[] Body, DateTimeOffset ValidatedAt, Guid Stamp);

/// <summary>The parcel fabrics of hosted services and what was validated of them — ADR-371.</summary>
public interface IParcelFabricStore
{
    /// <summary>A service's fabric, or null.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<ParcelFabricRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Writes a service's fabric, in place of the one it had. What was validated stays.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description, as JSON.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken);

    /// <summary>Forgets a service's fabric and what was validated of it.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>The stamp of a version's validated state, without reading it.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version; the service's own id is the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stamp, or null when nothing was validated.</returns>
    Task<Guid?> StampAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>What was validated in a version, or null.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version; the service's own id is the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<ParcelTopologyRecord?> TopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>Writes what was validated, when what it was made from is still the last.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="record">It.</param>
    /// <param name="from">The stamp it was made from, or null to write whatever is there.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was written.</returns>
    Task<bool> SaveTopologyAsync(Guid serviceId, Guid versionId, ParcelTopologyRecord record, Guid? from, CancellationToken cancellationToken);

    /// <summary>Forgets what was validated in a version.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteTopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);
}
