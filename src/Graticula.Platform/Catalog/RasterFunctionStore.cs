using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>A raster function registered with the server — ADR-395.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">The name a <c>renderingRule</c> calls it by.</param>
/// <param name="Description">What it says of itself.</param>
/// <param name="Module">The Python file that holds its class, without <c>.py</c>.</param>
/// <param name="PackageName">The zip's name as it was sent.</param>
/// <param name="TemplateName">The function template's name in the zip, or empty where it has none.</param>
/// <param name="Parameters">What it takes, as JSON: the list its <c>getParameterInfo</c> answered, with the template's values.</param>
/// <param name="Owner">Who registered it, or null once they are gone.</param>
/// <param name="OwnerName">Their name.</param>
/// <param name="Revision">One more with every change of its files.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="UpdatedAt">When its files were last changed.</param>
public sealed record RegisteredRasterFunction(
    Guid Id, string Name, string Description, string Module, string PackageName, string TemplateName, string Parameters,
    Guid? Owner, string? OwnerName, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The raster functions registered in an organization — ADR-395, migration 175.</summary>
public interface IRasterFunctionStore
{
    /// <summary>
    /// Every one, by name. <b>Not asynchronous</b>: the parsers of a <c>renderingRule</c> ask for it where nothing awaits, and
    /// what reads it keeps the answer for a while.
    /// </summary>
    /// <returns>The functions, without their files.</returns>
    IReadOnlyList<RegisteredRasterFunction> List();

    /// <summary>A function's zip, as it was sent.</summary>
    /// <param name="id">The function.</param>
    /// <param name="revision">The revision wanted, or null for the one there is.</param>
    /// <returns>The bytes, or null where there is no such function or it has another revision by now.</returns>
    byte[]? Package(Guid id, int? revision);

    /// <summary>Registers a function.</summary>
    /// <param name="registered">What it is; its id, revision and times are the store's to give.</param>
    /// <param name="package">Its zip.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Its id, or null where the name is another's.</returns>
    Task<Guid?> CreateAsync(RegisteredRasterFunction registered, byte[] package, CancellationToken cancellationToken);

    /// <summary>Puts other files in a function's place. Its name and its id stay.</summary>
    /// <param name="registered">The function as it is to be.</param>
    /// <param name="package">Its zip.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was there, at the revision <paramref name="registered"/> names.</returns>
    Task<bool> ReplaceAsync(RegisteredRasterFunction registered, byte[] package, CancellationToken cancellationToken);

    /// <summary>Takes a function away.</summary>
    /// <param name="id">The function.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was there.</returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
