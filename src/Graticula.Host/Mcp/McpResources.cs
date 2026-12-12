using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Mcp;

/// <summary>
/// MCP resources — ADR-341 §5.6: the feature services the caller can see, each readable as <c>describe_service</c>
/// describes it. Read from the services directory as the caller, so a resource is listed exactly when the directory lists
/// the service.
/// </summary>
internal static class McpResources
{
    /// <summary>The scheme and authority every resource's URI starts with.</summary>
    public const string Prefix = "graticula:///rest/services/";

    /// <summary>Resources on one page of <c>resources/list</c>.</summary>
    public const int PageSize = 100;

    /// <summary>The services the caller can see, a page at a time.</summary>
    /// <param name="scope">The call.</param>
    /// <param name="parameters">The request's parameters (a <c>cursor</c>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result.</returns>
    public static async Task<JsonObject> ListAsync(McpScope scope, JsonObject parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(parameters);

        int start = parameters["cursor"]?.ToString() is { } cursor
            && int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out int at) ? at : 0;

        List<(string Name, string Type)> services = [];
        RestAnswer root = await scope.Rest.SendAsync(new RestRequest("GET", "/rest/services", McpCatalog.F()), cancellationToken)
            .ConfigureAwait(false);

        if (!root.Refused && root.Json is JsonObject directory)
        {
            Collect(directory, services);

            foreach (string folder in (directory["folders"] as JsonArray ?? []).Select(f => f?.ToString()).OfType<string>())
            {
                RestAnswer inside = await scope.Rest.SendAsync(
                    new RestRequest("GET", $"/rest/services/{Uri.EscapeDataString(folder)}", McpCatalog.F()), cancellationToken)
                    .ConfigureAwait(false);

                if (!inside.Refused && inside.Json is JsonObject listing)
                {
                    Collect(listing, services);
                }
            }
        }

        JsonArray page = [.. services.Skip(start).Take(PageSize).Select(s => (JsonNode)new JsonObject
        {
            ["uri"] = Prefix + s.Name + "/" + s.Type,
            ["name"] = s.Name,
            ["title"] = $"{s.Name} ({s.Type})",
            ["description"] = $"The {s.Type} '{s.Name}': its layers, fields, extent and spatial reference.",
            ["mimeType"] = "application/json",
        })];

        JsonObject result = new() { ["resources"] = page };

        if (start + PageSize < services.Count)
        {
            result["nextCursor"] = (start + PageSize).ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }

    /// <summary>One resource, as <c>describe_service</c> answers it; null with a reason when it cannot be read.</summary>
    /// <param name="scope">The call.</param>
    /// <param name="uri">The resource's URI.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The content, or null and why.</returns>
    public static async Task<(JsonNode? Content, string? Refusal)> ReadAsync(McpScope scope, string uri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.StartsWith(Prefix, StringComparison.Ordinal) || !uri.EndsWith("/FeatureServer", StringComparison.Ordinal))
        {
            return (null, $"There is no resource '{uri}'. Resources are {Prefix}folder/name/FeatureServer.");
        }

        string service = uri[Prefix.Length..^"/FeatureServer".Length];
        McpTool describe = McpCatalog.Tools.First(t => t.Name == "describe_service");

        McpToolResult result;

        try
        {
            result = await describe.Run(
                new McpToolContext(scope.Caller, scope.Rest, new JsonObject { ["service"] = service }, scope.Origin), cancellationToken).ConfigureAwait(false);
        }
        catch (McpArgumentException wrong)
        {
            return (null, wrong.Message);
        }

        return result.IsError ? (null, result.Value["error"]?["message"]?.ToString()) : (result.Value, null);
    }

    private static void Collect(JsonObject listing, List<(string Name, string Type)> into)
    {
        foreach (JsonObject service in (listing["services"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (service["name"]?.ToString() is { } name && service["type"]?.ToString() == "FeatureServer")
            {
                into.Add((name, "FeatureServer"));
            }
        }
    }
}
