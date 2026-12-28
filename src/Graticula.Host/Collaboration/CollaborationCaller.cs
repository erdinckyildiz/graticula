using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Collaboration;

/// <summary>
/// This server's own REST surface, asked as the member who linked a workspace to a group — ADR-372 §5.6. An item is read
/// and written by the doors a client uses, so nothing crosses that the member could not send, and nothing is made that they
/// could not make.
/// </summary>
internal sealed class CollaborationCaller
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(20);
    private const int MostAnswer = 256 * 1024 * 1024;

    private readonly IRestDispatcher _rest;

    private CollaborationCaller(IRestDispatcher rest, string name, string origin)
    {
        _rest = rest;
        Name = name;
        Origin = origin;
    }

    /// <summary>The member's name.</summary>
    public string Name { get; }

    /// <summary>This server's address, without a trailing slash.</summary>
    public string Origin { get; }

    /// <summary>Where a hosted service's address starts.</summary>
    public string Services => Origin + "/rest/services/";

    /// <summary>The member a link acts as, with the rights they have now.</summary>
    public static async Task<CollaborationCaller> AsAsync(IServiceProvider services, CollabLink link, CancellationToken cancellation)
    {
        if (link.ActsAs is not { Length: > 0 } name || link.Origin is not { Length: > 0 } origin)
        {
            throw new CollaborationException("No group is linked to this workspace here.", 409);
        }

        (Principal Principal, PasswordHash? Credential)? found =
            await services.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false);

        if (found is not { } member || member.Principal.IsDisabled)
        {
            throw new CollaborationException(
                $"'{name}', who linked the group to this workspace, is gone or disabled. An administrator links the group again.", 409);
        }

        RequestPrincipal principal = await services.GetRequiredService<Authentication>().ForAsync(member.Principal, cancellation).ConfigureAwait(false);

        if (!principal.Authorization.IsAdministrator)
        {
            throw new CollaborationException(
                $"'{name}', who linked the group to this workspace, is no longer an administrator. An administrator links the group again.", 409);
        }

        PackagingCaller carrier = PackagingCaller.Background(services, principal, origin);
        return new CollaborationCaller(
            new InProcessRest(
                carrier.Carrier, services.GetRequiredService<McpPipeline>().Pipeline ?? throw new CollaborationException("The server is starting.", 503),
                Longest, MostAnswer, principal, "Graticula-Collaboration"),
            member.Principal.Name, carrier.Origin);
    }

    /// <summary>Sends a request; a refusal is an exception with the server's own words.</summary>
    public async Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellation)
    {
        RestAnswer answer = await _rest.SendAsync(request, cancellation).ConfigureAwait(false);

        if (answer.Truncated)
        {
            throw new CollaborationException($"{request.Path} answered more than {MostAnswer / 1024 / 1024} MB at once.");
        }

        if (answer.Refused)
        {
            throw new CollaborationException(
                CollabJson.Text(CollabJson.Object(answer.Json, "error"), "message") ?? CollabJson.Text(answer.Json, "message")
                ?? $"{request.Path} answered {answer.Status}.", answer.Status >= 400 ? answer.Status : 400);
        }

        return answer;
    }

    private static JsonObject ObjectOf(RestAnswer answer, string path) =>
        answer.Json as JsonObject ?? throw new CollaborationException($"{path} did not answer with JSON.", 500);

    public async Task<JsonObject> GetAsync(string path, CancellationToken cancellation, params (string Name, string Value)[] query)
    {
        Dictionary<string, string> asked = query.ToDictionary(q => q.Name, q => q.Value);

        if (!path.StartsWith("/admin/", StringComparison.Ordinal))
        {
            asked["f"] = "json";
        }

        return ObjectOf(await SendAsync(new RestRequest("GET", path, asked), cancellation).ConfigureAwait(false), path);
    }

    public async Task<JsonObject> FormAsync(string path, CancellationToken cancellation, params (string Name, string Value)[] fields)
    {
        Dictionary<string, string> form = fields.ToDictionary(q => q.Name, q => q.Value);
        form["f"] = "json";
        return ObjectOf(await SendAsync(new RestRequest("POST", path, Form: form), cancellation).ConfigureAwait(false), path);
    }

    public async Task<JsonObject> FileAsync(
        string path, RestFile file, CancellationToken cancellation, params (string Name, string Value)[] fields)
    {
        Dictionary<string, string> form = fields.ToDictionary(q => q.Name, q => q.Value);
        form["f"] = "json";
        return ObjectOf(await SendAsync(new RestRequest("POST", path, Form: form, File: file), cancellation).ConfigureAwait(false), path);
    }

    public Task<RestAnswer> BodyAsync(string method, string path, JsonNode body, CancellationToken cancellation) =>
        SendAsync(new RestRequest(method, path, Json: body.ToJsonString()), cancellation);

    /// <summary>What a request answers, or null when it is refused — for the parts an item may or may not have.</summary>
    public async Task<RestAnswer?> MaybeAsync(string path, CancellationToken cancellation, params (string Name, string Value)[] query)
    {
        try
        {
            RestAnswer answer = await SendAsync(
                new RestRequest("GET", path, query.ToDictionary(q => q.Name, q => q.Value)), cancellation).ConfigureAwait(false);
            return answer.Body.Length == 0 ? null : answer;
        }
        catch (CollaborationException)
        {
            return null;
        }
    }

    /// <summary>This member's path in the portal.</summary>
    public string Mine => $"/sharing/rest/content/users/{Uri.EscapeDataString(Name)}";

    /// <summary>The path of an item's owner's doors, wherever its owner keeps it.</summary>
    public static string OwnerPath(string owner, string item) =>
        $"/sharing/rest/content/users/{Uri.EscapeDataString(owner)}/items/{item}";

    /// <summary>The name in the store of each layer of a service, by its number.</summary>
    public async Task<Dictionary<int, string>> LayerNamesAsync(string? folder, string service, CancellationToken cancellation)
    {
        RestAnswer answer = await SendAsync(new RestRequest("GET", "/admin/layers"), cancellation).ConfigureAwait(false);
        JsonArray all = answer.Json as JsonArray ?? CollabJson.Array(answer.Json, "layers");
        Dictionary<int, string> names = [];

        foreach (JsonObject layer in all.OfType<JsonObject>())
        {
            if (string.Equals(CollabJson.Text(layer, "service"), service, StringComparison.OrdinalIgnoreCase)
                && string.Equals(CollabJson.Text(layer, "folder") ?? string.Empty, folder ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && CollabJson.Text(layer, "name") is { } name)
            {
                names[(int)CollabJson.Number(layer, "layerIndex", 0)] = name;
            }
        }

        return names;
    }

    /// <summary>Every layer name in use, for a copy that must not take one.</summary>
    public async Task<HashSet<string>> TakenLayerNamesAsync(CancellationToken cancellation)
    {
        RestAnswer answer = await SendAsync(new RestRequest("GET", "/admin/layers"), cancellation).ConfigureAwait(false);
        JsonArray all = answer.Json as JsonArray ?? CollabJson.Array(answer.Json, "layers");
        return all.OfType<JsonObject>().Select(l => CollabJson.Text(l, "name")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The service an address names on this server, or null when it is another server's.</summary>
    public (string? Folder, string Name, string Path)? HostedService(string? url)
    {
        if (url is null || !url.StartsWith(Services, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] parts = url[Services.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        int face = Array.FindIndex(parts, p => p.EndsWith("Server", StringComparison.OrdinalIgnoreCase));

        return face is 1 or 2
            ? (face == 2 ? Uri.UnescapeDataString(parts[0]) : null, Uri.UnescapeDataString(parts[face - 1]),
                "/rest/services/" + string.Join('/', parts.Take(face + 1)))
            : null;
    }
}
