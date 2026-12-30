using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog.Knowledge;

/// <summary>An entity.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Type">Its type.</param>
/// <param name="Properties">Its values.</param>
/// <param name="Version">How many times it was written.</param>
/// <param name="CreatedBy">Who put it here.</param>
/// <param name="Created">When.</param>
/// <param name="ChangedBy">Who changed it last.</param>
/// <param name="Changed">When.</param>
public sealed record KnowledgeEntity(Guid Id, string Type, JsonObject Properties, long Version, string CreatedBy, DateTimeOffset Created, string ChangedBy, DateTimeOffset Changed);

/// <summary>A relationship.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Type">Its type.</param>
/// <param name="From">The entity it begins at.</param>
/// <param name="To">The entity it ends at.</param>
/// <param name="Properties">Its values.</param>
/// <param name="Version">How many times it was written.</param>
/// <param name="CreatedBy">Who put it here.</param>
/// <param name="Created">When.</param>
/// <param name="ChangedBy">Who changed it last.</param>
/// <param name="Changed">When.</param>
public sealed record KnowledgeRelation(
    Guid Id, string Type, Guid From, Guid To, JsonObject Properties, long Version, string CreatedBy, DateTimeOffset Created, string ChangedBy, DateTimeOffset Changed);

/// <summary>Entities and the relationships between them.</summary>
/// <param name="Entities">The entities.</param>
/// <param name="Relations">The relationships.</param>
/// <param name="More">Whether there are more than these.</param>
public sealed record KnowledgePart(IReadOnlyList<KnowledgeEntity> Entities, IReadOnlyList<KnowledgeRelation> Relations, bool More = false);

/// <summary>How many relationships of a type go one way from an entity.</summary>
/// <param name="Type">The type of the relationships.</param>
/// <param name="Out">Whether they begin at the entity; otherwise they end at it.</param>
/// <param name="Count">How many there are.</param>
public sealed record KnowledgeTies(string Type, bool Out, long Count);

/// <summary>What a question was answered.</summary>
/// <param name="Names">The columns.</param>
/// <param name="Rows">The rows, each a value for each column.</param>
/// <param name="More">Whether there were more rows than are given.</param>
public sealed record KnowledgeAnswer(IReadOnlyList<string> Names, IReadOnlyList<IReadOnlyList<JsonNode?>> Rows, bool More);

/// <summary>Which entity a relationship is at: one by its id, one added beside it, or one by its key.</summary>
/// <param name="Id">Its id, or the name it was given where it is added.</param>
/// <param name="Type">Its type, with <paramref name="Key"/>.</param>
/// <param name="Key">The value of its key.</param>
public sealed record KnowledgeEnd(string? Id, string? Type = null, string? Key = null);

/// <summary>An entity to be added.</summary>
/// <param name="Name">What the relationships beside it call it, or null.</param>
/// <param name="Type">Its type.</param>
/// <param name="Properties">Its values.</param>
public sealed record KnowledgeNewEntity(string? Name, string Type, JsonObject Properties);

/// <summary>A relationship to be added.</summary>
/// <param name="Type">Its type.</param>
/// <param name="From">Where it begins.</param>
/// <param name="To">Where it ends.</param>
/// <param name="Properties">Its values.</param>
public sealed record KnowledgeNewRelation(string Type, KnowledgeEnd From, KnowledgeEnd To, JsonObject Properties);

/// <summary>New values of an entity or a relationship.</summary>
/// <param name="Id">Which.</param>
/// <param name="Properties">The values that change; a null takes one away.</param>
/// <param name="Version">What it was when it was read, or null to write over whatever there is.</param>
public sealed record KnowledgeChange(Guid Id, JsonObject Properties, long? Version);

/// <summary>What is changed in a graph, all of it or nothing.</summary>
/// <param name="AddEntities">New entities.</param>
/// <param name="AddRelations">New relationships.</param>
/// <param name="ChangeEntities">Changed entities.</param>
/// <param name="ChangeRelations">Changed relationships.</param>
/// <param name="RemoveEntities">Entities taken away, with their relationships.</param>
/// <param name="RemoveRelations">Relationships taken away.</param>
/// <param name="Match">
/// Whether an entity whose key is here already is changed and not refused, and a relationship of the same type between the same two is changed and not made twice.
/// </param>
public sealed record KnowledgeEdits(
    IReadOnlyList<KnowledgeNewEntity> AddEntities, IReadOnlyList<KnowledgeNewRelation> AddRelations, IReadOnlyList<KnowledgeChange> ChangeEntities,
    IReadOnlyList<KnowledgeChange> ChangeRelations, IReadOnlyList<Guid> RemoveEntities, IReadOnlyList<Guid> RemoveRelations, bool Match);

/// <summary>What came of it.</summary>
/// <param name="Entities">The ids of the entities added or matched, in their order.</param>
/// <param name="Relations">The ids of the relationships added or matched, in their order.</param>
/// <param name="Added">How many were new.</param>
/// <param name="Changed">How many were changed.</param>
/// <param name="Removed">How many were taken away, relationships that went with an entity among them.</param>
public sealed record KnowledgeEdited(IReadOnlyList<Guid> Entities, IReadOnlyList<Guid> Relations, int Added, int Changed, int Removed);

/// <summary>The entities and relationships of graphs — ADR-388 §5.2.</summary>
public interface IKnowledgeStore
{
    /// <summary>How many there are of each type.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Of the entities and of the relationships.</returns>
    Task<(IReadOnlyDictionary<string, long> Entities, IReadOnlyDictionary<string, long> Relations)> CountsAsync(string item, CancellationToken cancellationToken);

    /// <summary>Asks a question.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="query">The question.</param>
    /// <param name="given">The values of its parameters.</param>
    /// <param name="most">The most rows given.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="CypherException">It could not be answered.</exception>
    Task<KnowledgeAnswer> AskAsync(string item, CypherQuery query, IReadOnlyDictionary<string, JsonNode?> given, int most, CancellationToken cancellationToken);

    /// <summary>Entities of a type, or found by words.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="type">The type, or null for every one.</param>
    /// <param name="words">What they have in them, or null.</param>
    /// <param name="order">The property they are ordered by, or null.</param>
    /// <param name="down">Whether downwards.</param>
    /// <param name="skip">How many are left out first.</param>
    /// <param name="take">How many are given.</param>
    /// <param name="titles">The property each type is called by: what is called by the words comes before what only has them in it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Them.</returns>
    Task<KnowledgePart> ListAsync(string item, string? type, string? words, string? order, bool down, int skip, int take, IReadOnlyDictionary<string, string>? titles, CancellationToken cancellationToken);

    /// <summary>Every entity of a type, one after another, however many: what <see cref="ListAsync"/> gives a page of.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="type">Their type.</param>
    /// <param name="words">Words each has to have, or null.</param>
    /// <param name="order">A property to order by, or null.</param>
    /// <param name="down">The largest first.</param>
    /// <param name="titles">The property each type is called by.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Them, as they are read.</returns>
    IAsyncEnumerable<KnowledgeEntity> AllAsync(string item, string type, string? words, string? order, bool down, IReadOnlyDictionary<string, string>? titles, CancellationToken cancellationToken);

    /// <summary>Entities by their ids, and the relationships among them.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="ids">The ids.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Them.</returns>
    Task<KnowledgePart> FindAsync(string item, IReadOnlyList<Guid> ids, CancellationToken cancellationToken);

    /// <summary>What is one relationship away from some entities.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="ids">The entities.</param>
    /// <param name="relation">The type of relationship, or null for every one.</param>
    /// <param name="take">The most relationships followed.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <param name="without">Entities there are already: a relationship between two of them is not followed.</param>
    /// <returns>The entities reached and the relationships that reach them.</returns>
    Task<KnowledgePart> AroundAsync(string item, IReadOnlyList<Guid> ids, string? relation, int take, CancellationToken cancellationToken, IReadOnlyList<Guid>? without = null);

    /// <summary>How many relationships of each type an entity has, each way. One from it to itself is counted as beginning at it.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="id">The entity.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The counts, of the types it has any of.</returns>
    Task<IReadOnlyList<KnowledgeTies>> TiesAsync(string item, Guid id, CancellationToken cancellationToken);

    /// <summary>The shortest way between two entities, whichever way its relationships go.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="origin">The one.</param>
    /// <param name="destination">The other.</param>
    /// <param name="most">The most relationships in it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Its entities in their order and its relationships, or null when there is none that short.</returns>
    /// <exception cref="CypherException">Too much would have to be looked through.</exception>
    Task<KnowledgePart?> WayAsync(string item, Guid origin, Guid destination, int most, CancellationToken cancellationToken);

    /// <summary>Changes a graph.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="model">Its types.</param>
    /// <param name="edits">What changes.</param>
    /// <param name="who">Who changes it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>What came of it.</returns>
    /// <exception cref="CypherException">Something of it is wrong, and nothing was changed.</exception>
    Task<KnowledgeEdited> EditAsync(string item, KnowledgeModel model, KnowledgeEdits edits, string who, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a graph fit the types it is about to have: the values of a property that is gone go, and a new key is taken up.
    /// </summary>
    /// <param name="item">The graph.</param>
    /// <param name="was">The types it has.</param>
    /// <param name="wanted">The types it is to have.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Nothing.</returns>
    /// <exception cref="CypherException">What is in it does not fit them, and nothing was changed.</exception>
    Task FitAsync(string item, KnowledgeModel was, KnowledgeModel wanted, CancellationToken cancellationToken);

    /// <summary>Takes away everything of a type.</summary>
    /// <param name="item">The graph.</param>
    /// <param name="type">The type.</param>
    /// <param name="relations">Whether it is a type of relationship.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>How many went.</returns>
    Task<long> ClearAsync(string item, string type, bool relations, CancellationToken cancellationToken);
}
