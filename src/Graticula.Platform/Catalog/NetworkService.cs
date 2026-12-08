using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Catalog;

/// <summary>
/// A published network analysis service — ADR-322 §5.3: an item naming a line layer and how its fields map to cost,
/// one-way and street name, served as an NAServer at <c>/rest/services/Network/{name}/NAServer</c>.
/// </summary>
/// <param name="Id">The item id, 32 hex digits.</param>
/// <param name="Name">The name its service is addressed by, unique in the organisation.</param>
/// <param name="Title">What it is called.</param>
/// <param name="Owner">Who published it.</param>
/// <param name="OwnerName">Their name.</param>
/// <param name="Sharing">Who may solve on it.</param>
/// <param name="LayerId">The line layer its network is built from.</param>
/// <param name="Mapping">The field mapping, the default speed and the snapping tolerance, a JSON object.</param>
/// <param name="Created">When.</param>
/// <param name="SharedWith">The groups it is shared with.</param>
public sealed record NetworkService(
    string Id,
    string Name,
    string Title,
    Guid Owner,
    string OwnerName,
    SharingScope Sharing,
    Guid LayerId,
    string Mapping,
    DateTimeOffset Created,
    IReadOnlyList<Guid>? SharedWith = null);

/// <summary>Published network analysis services — ADR-322.</summary>
public interface INetworkServiceStore
{
    /// <summary>Every network service the caller's organisation holds; who may see each is the caller's to decide.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The services.</returns>
    Task<IReadOnlyList<NetworkService>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One network service by its service name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>It, or null.</returns>
    Task<NetworkService?> FindByNameAsync(string name, CancellationToken cancellationToken);

    /// <summary>Publishes a network service: its item, private to start, and its layer and mapping beside it.</summary>
    /// <param name="name">Its service name, already checked and free.</param>
    /// <param name="title">Its title.</param>
    /// <param name="owner">Who publishes it.</param>
    /// <param name="layerId">The line layer.</param>
    /// <param name="mapping">The mapping, a JSON object.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The service.</returns>
    Task<NetworkService> CreateAsync(string name, string title, Guid owner, Guid layerId, string mapping, CancellationToken cancellationToken);

    /// <summary>Changes who may solve on it.</summary>
    /// <param name="id">The item id.</param>
    /// <param name="sharing">The new scope.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was found.</returns>
    Task<bool> ShareAsync(string id, SharingScope sharing, CancellationToken cancellationToken);
}
