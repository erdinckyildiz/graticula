using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>A service's network, as it is kept — ADR-370.</summary>
/// <param name="ServiceId">The service.</param>
/// <param name="Definition">What is in the network and what may connect to what, as JSON.</param>
/// <param name="ChangedAt">When the description was last written.</param>
public sealed record UtilityNetworkRecord(Guid ServiceId, string Definition, DateTimeOffset ChangedAt);

/// <summary>What the network of one version was when it was last validated.</summary>
/// <param name="Body">Its features and associations, as the topology writes them.</param>
/// <param name="BuiltAt">When.</param>
/// <param name="Stamp">A name of its own for this writing, so that a server knows whether the one it holds is still the last.</param>
/// <param name="Errors">What was wrong, as JSON, or null.</param>
public sealed record UtilityTopologyRecord(byte[] Body, DateTimeOffset BuiltAt, Guid Stamp, string? Errors);

/// <summary>One thing that was done to a network, for <c>queryNetworkMoments</c>.</summary>
/// <param name="Moment">What: <c>enableTopology</c>, <c>partialValidateTopology</c> and the rest.</param>
/// <param name="At">When.</param>
/// <param name="Milliseconds">How long it took.</param>
public sealed record UtilityMoment(string Moment, DateTimeOffset At, long Milliseconds);

/// <summary>A trace kept by name.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="TraceType">The trace.</param>
/// <param name="Configuration">Its configuration, as JSON.</param>
/// <param name="ResultTypes">What it answers with, as JSON, or null.</param>
/// <param name="StartingPoints"><c>none</c>, <c>one</c> or <c>many</c>.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Creator">Who made it.</param>
/// <param name="Created">When.</param>
public sealed record TraceConfigurationRecord(
    Guid Id, string Name, string Description, string TraceType, string Configuration, string? ResultTypes, string StartingPoints,
    IReadOnlyList<string> Tags, string Creator, DateTimeOffset Created);

/// <summary>The utility and trace networks of hosted services, their validated state and their named traces — ADR-370.</summary>
public interface IUtilityNetworkStore
{
    /// <summary>A service's network, or null.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<UtilityNetworkRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Writes a service's network, in place of the one it had.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description, as JSON.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken);

    /// <summary>Forgets a service's network, its topology, moments and named traces.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>The stamp of a version's topology, without reading the topology.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version; the service's own id is the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stamp, or null when the version has none.</returns>
    Task<Guid?> StampAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>A version's topology, or null when it is not enabled there.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version; the service's own id is the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<UtilityTopologyRecord?> TopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a version's topology when the one it was made from is still the last; two validations at once would
    /// otherwise leave the network in the state of the slower one.
    /// </summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="record">It.</param>
    /// <param name="from">The stamp it was made from, or null to write whatever is there.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was written.</returns>
    Task<bool> SaveTopologyAsync(Guid serviceId, Guid versionId, UtilityTopologyRecord record, Guid? from, CancellationToken cancellationToken);

    /// <summary>Forgets a version's topology, or every version's.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version, or null for all.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteTopologyAsync(Guid serviceId, Guid? versionId, CancellationToken cancellationToken);

    /// <summary>Notes what was done; the last of each kind is kept, and the first enabling.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="moment">It.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task NoteAsync(Guid serviceId, Guid versionId, UtilityMoment moment, CancellationToken cancellationToken);

    /// <summary>What was done.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Them, the latest first.</returns>
    Task<IReadOnlyList<UtilityMoment>> MomentsAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>The named traces of a service, by name.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Them.</returns>
    Task<IReadOnlyList<TraceConfigurationRecord>> ConfigurationsAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Writes a named trace, new or changed; false when another has its name.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="record">It.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was written.</returns>
    Task<bool> SaveConfigurationAsync(Guid serviceId, TraceConfigurationRecord record, CancellationToken cancellationToken);

    /// <summary>Forgets named traces.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="ids">Which.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many went.</returns>
    Task<int> DeleteConfigurationsAsync(Guid serviceId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken);
}
