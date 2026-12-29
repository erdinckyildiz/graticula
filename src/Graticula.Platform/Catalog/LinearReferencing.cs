using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>A service's linear referencing system, as it is kept — ADR-378.</summary>
/// <param name="ServiceId">The service.</param>
/// <param name="Definition">Which layer is what in it, as JSON.</param>
/// <param name="ChangedAt">When the description was last written.</param>
public sealed record LrsRecord(Guid ServiceId, string Definition, DateTimeOffset ChangedAt);

/// <summary>A route or a line that one person edits, so that no other does.</summary>
/// <param name="Id">Its number.</param>
/// <param name="NetworkId">The network's number.</param>
/// <param name="Route">The route's id, or the line's on a network of lines.</param>
/// <param name="EventLayer">The number of the event layer it is held for; -1 for the route itself.</param>
/// <param name="UserName">Who holds it.</param>
/// <param name="VersionId">The version it is held in; the service's own id is the default.</param>
/// <param name="At">Since when.</param>
/// <param name="Edited">Whether the route was edited in the version since.</param>
public sealed record LrsLock(long Id, int NetworkId, string Route, int EventLayer, string UserName, Guid VersionId, DateTimeOffset At, bool Edited);

/// <summary>What one person has set for the edits they make.</summary>
/// <param name="Calibration">Whether events follow the calibration points they edit: include or exclude.</param>
/// <param name="CartoRealign">What becomes of calibration points when a line is drawn better: proportionalsnap, delete or ignore.</param>
public sealed record LrsHabits(string Calibration, string CartoRealign);

/// <summary>The linear referencing systems of hosted services, who holds what of them, and what each person has set — ADR-378.</summary>
public interface ILrsStore
{
    /// <summary>A service's system, or null.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<LrsRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>The system a service had until it was taken down, or null.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It.</returns>
    Task<LrsRecord?> RemovedAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Writes a service's system, in place of the one it had. Its locks and what people set stay.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description, as JSON.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken);

    /// <summary>Takes a service's system down, with its locks and what people set. Its description stays for <see cref="RemovedAsync"/>.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>What is held of a service's system.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The locks, the oldest first.</returns>
    Task<IReadOnlyList<LrsLock>> LocksAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Takes locks, all of them or none.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="wanted">What is wanted, each for the same person and version. The numbers are not read.</param>
    /// <param name="mayTake">Whether a lock somebody else holds may be taken over.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The locks in the way; none when all were taken.</returns>
    Task<IReadOnlyList<LrsLock>> AcquireAsync(Guid serviceId, IReadOnlyList<LrsLock> wanted, Func<LrsLock, bool> mayTake, CancellationToken cancellationToken);

    /// <summary>Lets locks go.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="ids">Their numbers.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When they are gone.</returns>
    Task ReleaseAsync(Guid serviceId, IReadOnlyCollection<long> ids, CancellationToken cancellationToken);

    /// <summary>Marks locks as edited under, or as clean again.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="ids">Their numbers.</param>
    /// <param name="edited">Which.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task MarkAsync(Guid serviceId, IReadOnlyCollection<long> ids, bool edited, CancellationToken cancellationToken);

    /// <summary>Lets go of every lock of a version, as when it is gone.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When they are gone.</returns>
    Task ReleaseVersionAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken);

    /// <summary>What a person has set.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="userName">Who.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It, or null when they set nothing.</returns>
    Task<LrsHabits?> HabitsAsync(Guid serviceId, string userName, CancellationToken cancellationToken);

    /// <summary>Writes what a person sets.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="userName">Who.</param>
    /// <param name="habits">It.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task SaveHabitsAsync(Guid serviceId, string userName, LrsHabits habits, CancellationToken cancellationToken);
}
