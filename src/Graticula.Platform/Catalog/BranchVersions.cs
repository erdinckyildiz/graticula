using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

// enum-default-is-deliberate: private — these are a version's four accesses (ADR-369), not an item's sharing scopes.
/// <summary>Who may see and who may change a version, in ArcGIS's words.</summary>
public static class BranchAccess
{
    /// <summary>Its owner and an administrator, and nobody else.</summary>
    public const string Private = "private";

    /// <summary>Anybody who may read the service sees it; anybody who may edit the service edits it.</summary>
    public const string Public = "public";

    /// <summary>Anybody who may read the service sees it; its owner and an administrator edit it.</summary>
    public const string Protected = "protected";

    /// <summary>As private, and left out of a list that does not ask for it.</summary>
    public const string Hidden = "hidden";

    /// <summary>Whether a word is one of them.</summary>
    /// <param name="word">The word.</param>
    /// <returns>True when it is.</returns>
    public static bool Known(string word) => word is Private or Public or Protected or Hidden;
}

/// <summary>A named version of a branch-versioned service — ADR-369.</summary>
/// <param name="Id">Its id, <c>versionGuid</c>.</param>
/// <param name="Number">Its number, <c>versionId</c>.</param>
/// <param name="ServiceId">The service.</param>
/// <param name="Owner">Whose it is.</param>
/// <param name="OwnerName">Their account name.</param>
/// <param name="Name">Its name, without the owner's.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Access">One of <see cref="BranchAccess"/>.</param>
/// <param name="Created">When it was made.</param>
/// <param name="Modified">When it, or what is in it, last changed through this service.</param>
/// <param name="Common">The moment of the default version it stands on.</param>
/// <param name="Previous">The one it stood on before its last reconcile.</param>
/// <param name="Reconciled">When it was last reconciled.</param>
/// <param name="Evaluated">When its conflicts were last looked for.</param>
public sealed record BranchVersion(
    Guid Id,
    long Number,
    Guid ServiceId,
    Guid Owner,
    string OwnerName,
    string Name,
    string Description,
    string Access,
    DateTimeOffset Created,
    DateTimeOffset Modified,
    DateTimeOffset Common,
    DateTimeOffset? Previous,
    DateTimeOffset? Reconciled,
    DateTimeOffset? Evaluated)
{
    /// <summary>The name a client uses: <c>owner.name</c>.</summary>
    public string QualifiedName => $"{OwnerName}.{Name}";
}

/// <summary>A session that is reading or editing a version.</summary>
/// <param name="VersionId">The version; the service's own id for the default version.</param>
/// <param name="Session">The session, chosen by the client.</param>
/// <param name="Principal">Whose it is.</param>
/// <param name="PrincipalName">Their account name.</param>
/// <param name="Writes">Whether it is the version's one editor.</param>
/// <param name="At">When it began, or was last used.</param>
/// <param name="Seconds">How long after that it stands.</param>
/// <param name="CanPost">Whether the version was reconciled in it, so that nobody else may open the version until it is posted.</param>
public sealed record BranchLock(
    Guid VersionId, Guid Session, Guid Principal, string PrincipalName, bool Writes, DateTimeOffset At, int Seconds, bool CanPost)
{
    /// <summary>Whether it still stands.</summary>
    /// <param name="now">Now.</param>
    /// <returns>True when it does.</returns>
    public bool Stands(DateTimeOffset now) => now < At.AddSeconds(Seconds);
}

/// <summary>What asking for a lock came to.</summary>
/// <param name="Held">The lock that stood in the way, or null when the asked one was given.</param>
/// <param name="Replaced">The caller's own earlier lock, of another session, that the new one took the place of.</param>
public sealed record BranchLockAnswer(BranchLock? Held, BranchLock? Replaced);

/// <summary>The versions of branch-versioned services and who holds them; what they changed is in the datastore — ADR-369.</summary>
public interface IBranchVersionStore
{
    /// <summary>Starts or stops a service's branch versioning.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="since">When it began, or null to stop it; stopping forgets the service's versions and locks.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task SetVersionedAsync(Guid serviceId, DateTimeOffset? since, CancellationToken cancellationToken);

    /// <summary>A service's versions, by name.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Them, the default not among them.</returns>
    Task<IReadOnlyList<BranchVersion>> ListAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>Adds a version; false when its owner already has one of that name on the service.</summary>
    /// <param name="version">It; <c>Number</c> is given by the store.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was added.</returns>
    Task<bool> AddAsync(BranchVersion version, CancellationToken cancellationToken);

    /// <summary>Writes a version's name, owner, description, access and moments; false when the name is taken.</summary>
    /// <param name="version">It, as it is to be.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was written.</returns>
    Task<bool> SaveAsync(BranchVersion version, CancellationToken cancellationToken);

    /// <summary>Forgets a version and its locks.</summary>
    /// <param name="versionId">It.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    Task DeleteAsync(Guid versionId, CancellationToken cancellationToken);

    /// <summary>Every lock on a service, those that have run out among them.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Them.</returns>
    Task<IReadOnlyList<BranchLock>> LocksAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Takes a lock: many may read, one may write, and one account holds one lock on a version, so a second session of the
    /// same account takes the place of its first.
    /// </summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="asked">The lock.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What it came to.</returns>
    Task<BranchLockAnswer> TakeAsync(Guid serviceId, BranchLock asked, CancellationToken cancellationToken);

    /// <summary>Notes that a version was edited, and nothing else of it: whoever reconciles it meanwhile writes the rest.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task ModifiedAsync(Guid versionId, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Marks a session's lock used now, changed as said.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="session">The session.</param>
    /// <param name="writes">Whether it goes on writing.</param>
    /// <param name="canPost">Whether it may post, or null to leave that as it is.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>When it is written.</returns>
    Task TouchAsync(Guid versionId, Guid session, bool writes, bool? canPost, CancellationToken cancellationToken);

    /// <summary>Gives up locks on a version.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="session">One session's, or null for every one.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many there were.</returns>
    Task<int> ReleaseAsync(Guid versionId, Guid? session, CancellationToken cancellationToken);
}
