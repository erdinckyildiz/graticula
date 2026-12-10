using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Identity;

/// <summary>One file a member keeps for an app, without its bytes — Portal's user app resources (ADR-321 §5.7).</summary>
/// <param name="Key">The name it is stored under.</param>
/// <param name="ClientId">The app that wrote it, as the writer named it, or null.</param>
/// <param name="Access">Who may read it: <c>userappprivate</c> or <c>userprivateallapps</c> — its owner, either way.</param>
/// <param name="MediaType">What it is.</param>
/// <param name="Size">How many bytes.</param>
/// <param name="Created">When it was first added.</param>
public sealed record UserResource(string Key, string? ClientId, string Access, string MediaType, long Size, DateTimeOffset Created);

/// <summary>What a write of a member's resource did.</summary>
public enum UserResourceWrite
{
    /// <summary>It was written, new or in place of the file under its key.</summary>
    Written,

    /// <summary>Nothing: the member's resources would pass what one member may hold.</summary>
    TooLarge,
}

/// <summary>
/// The files a member keeps for the apps they use — an Experience Builder's settings — as Portal's user app resources
/// (ADR-321 §5.7, D-504). They are the member's and go with the member.
/// </summary>
public interface IUserResourceStore
{
    /// <summary>A page of a member's resources, by key.</summary>
    /// <param name="principal">The member.</param>
    /// <param name="start">How many to skip.</param>
    /// <param name="count">How many at most.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The page and how many there are.</returns>
    Task<(IReadOnlyList<UserResource> Page, int Total)> ListAsync(Guid principal, int start, int count, CancellationToken cancellationToken);

    /// <summary>One resource and its bytes, or null.</summary>
    /// <param name="principal">The member.</param>
    /// <param name="key">Its key.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The resource and its content.</returns>
    Task<(UserResource Resource, byte[] Content)?> FindAsync(Guid principal, string key, CancellationToken cancellationToken);

    /// <summary>Writes a resource under its key, replacing what was there, within what one member may hold in all.</summary>
    /// <param name="principal">The member.</param>
    /// <param name="key">Its key.</param>
    /// <param name="clientId">The app that wrote it, or null.</param>
    /// <param name="access">Who may read it.</param>
    /// <param name="mediaType">What it is.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="limit">The most bytes the member's resources may hold together after the write.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was done.</returns>
    Task<UserResourceWrite> WriteAsync(
        Guid principal, string key, string? clientId, string access, string mediaType, byte[] content, long limit,
        CancellationToken cancellationToken);

    /// <summary>Removes one resource.</summary>
    /// <param name="principal">The member.</param>
    /// <param name="key">Its key.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether there was one.</returns>
    Task<bool> RemoveAsync(Guid principal, string key, CancellationToken cancellationToken);
}
