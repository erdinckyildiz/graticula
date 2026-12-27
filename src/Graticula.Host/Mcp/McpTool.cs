using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Host.Mcp;

/// <summary>The three tiers of tools — ADR-341 §5.5, the owner's scope of 2026-12-11.</summary>
[Flags]
internal enum McpTiers
{
    /// <summary>MCP is off.</summary>
    None = 0,

    /// <summary>Search, describe, query, draw a map, find a place, solve a route, and read a geoprocessing job.</summary>
    Read = 1,

    /// <summary>Feature edits and attachments, and running a geoprocessing task.</summary>
    Edit = 2,

    /// <summary>Services, sharing, members and groups.</summary>
    Admin = 4,
}

/// <summary>Who is calling, as the tool listing needs to know it — never as the authority for a call (ADR-341 §3).</summary>
/// <param name="Anonymous">Whether no credential resolved.</param>
/// <param name="Machine">Whether the caller is a service account (ADR-200).</param>
/// <param name="Name">The caller's qualified name, or null.</param>
/// <param name="Authorization">What the caller holds.</param>
/// <param name="Connector">Whether a remote connector signed them in through OAuth: never offered, and never run, an administration tool (ADR-342 §5.5).</param>
internal sealed record McpCaller(bool Anonymous, bool Machine, string? Name, Authorization Authorization, bool Connector = false)
{
    /// <summary>An anonymous caller holding nothing.</summary>
    public static McpCaller Nobody { get; } = new(true, false, null, Authorization.Nothing);

    /// <summary>From a request's principal.</summary>
    /// <param name="principal">The principal.</param>
    /// <returns>The caller.</returns>
    public static McpCaller Of(RequestPrincipal? principal) =>
        principal is null
            ? Nobody
            : new McpCaller(
                principal.Principal.IsAnonymous,
                principal.Principal.Kind == PrincipalKind.Service,
                principal.Principal.IsAnonymous ? null : principal.QualifiedName,
                principal.Authorization,
                principal.IsConnector);

    /// <summary>Whether the caller holds any of these.</summary>
    /// <param name="privileges">The privileges.</param>
    /// <returns>Whether.</returns>
    public bool HoldsAny(params Privilege[] privileges) =>
        !Anonymous && privileges.Any(Authorization.Allows);
}

/// <summary>MCP's tool annotations — hints a client uses to decide what to ask its user first.</summary>
/// <param name="ReadOnly">The tool changes nothing.</param>
/// <param name="Destructive">The tool may remove or stop something.</param>
/// <param name="Idempotent">Calling it twice with the same arguments does no more than once.</param>
internal sealed record McpAnnotations(bool ReadOnly, bool Destructive, bool Idempotent)
{
    /// <summary>A read.</summary>
    public static McpAnnotations Reading { get; } = new(true, false, true);
}

/// <summary>What a tool answered.</summary>
/// <param name="Value">The answer, as JSON for the model.</param>
/// <param name="IsError">Whether the call failed — REST refused, or an argument was wrong.</param>
/// <param name="Resource">What was acted on, for the audit row, or null.</param>
/// <param name="Status">REST's status, for the audit row, or null when no REST call was made.</param>
/// <param name="Image">A picture sent beside the answer as MCP image content, or null (ADR-344 §5.1, <c>export_map</c>).</param>
internal sealed record McpToolResult(JsonNode Value, bool IsError, string? Resource = null, int? Status = null, McpImage? Image = null)
{
    /// <summary>A wrong argument, said so the model can correct it.</summary>
    /// <param name="message">What is wrong.</param>
    /// <returns>The result.</returns>
    public static McpToolResult Bad(string message) =>
        new(new JsonObject { ["error"] = new JsonObject { ["code"] = 400, ["message"] = message } }, true);

    /// <summary>REST's refusal, in REST's own words.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="resource">What was acted on.</param>
    /// <returns>The result.</returns>
    public static McpToolResult Refused(RestAnswer answer, string? resource = null)
    {
        ArgumentNullException.ThrowIfNull(answer);

        JsonNode value = answer.Json is JsonObject { } body && body["error"] is JsonObject
            ? body
            : new JsonObject
            {
                ["error"] = new JsonObject
                {
                    ["code"] = answer.Status,
                    ["message"] = answer.Json?["message"]?.ToString()
                        ?? answer.Json?["error"]?.ToString()
                        ?? (answer.Body.Length == 0 ? $"The server answered {answer.Status}." : Clip(answer.Text, 500)),
                },
            };

        return new McpToolResult(value, true, resource, answer.Status);
    }

    /// <summary>A success.</summary>
    /// <param name="value">The answer.</param>
    /// <param name="resource">What was acted on.</param>
    /// <param name="status">REST's status.</param>
    /// <returns>The result.</returns>
    public static McpToolResult Ok(JsonNode value, string? resource = null, int status = 200) => new(value, false, resource, status);

    /// <summary>A success that carries a picture beside its text.</summary>
    /// <param name="value">The answer, which describes the picture.</param>
    /// <param name="image">The picture.</param>
    /// <param name="resource">What was acted on.</param>
    /// <param name="status">REST's status.</param>
    /// <returns>The result.</returns>
    public static McpToolResult WithImage(JsonNode value, McpImage image, string? resource = null, int status = 200) =>
        new(value, false, resource, status, image);

    private static string Clip(string text, int most) => text.Length <= most ? text : text[..most] + "…";
}

/// <summary>A picture a tool answers with: MCP image content, <c>{type:"image", data:base64, mimeType}</c>.</summary>
/// <param name="Bytes">The encoded picture.</param>
/// <param name="MimeType">Its media type, e.g. <c>image/png</c>.</param>
internal sealed record McpImage(byte[] Bytes, string MimeType);

/// <summary>What a tool runs with.</summary>
/// <param name="Caller">Who is calling.</param>
/// <param name="Rest">This server's REST surface, as the caller.</param>
/// <param name="Arguments">The arguments, an object (empty when none were sent).</param>
/// <param name="Origin">This server's origin as the caller reached it, or null — <see cref="McpScope.Origin"/>.</param>
internal sealed record McpToolContext(McpCaller Caller, IRestDispatcher Rest, JsonObject Arguments, string? Origin = null);

/// <summary>One tool.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Title">A title for a person.</param>
/// <param name="Description">What it does, for the model.</param>
/// <param name="Tier">Its tier.</param>
/// <param name="Annotations">Its hints.</param>
/// <param name="InputSchema">Its arguments, as JSON Schema.</param>
/// <param name="Offered">Whether to list it to this caller — a courtesy, not a check (ADR-341 §3).</param>
/// <param name="Run">What it does.</param>
internal sealed record McpTool(
    string Name,
    string Title,
    string Description,
    McpTiers Tier,
    McpAnnotations Annotations,
    JsonObject InputSchema,
    Func<McpCaller, bool> Offered,
    Func<McpToolContext, CancellationToken, Task<McpToolResult>> Run)
{
    /// <summary>The tool as <c>tools/list</c> describes it.</summary>
    /// <returns>The description.</returns>
    public JsonObject Describe() => new()
    {
        ["name"] = Name,
        ["title"] = Title,
        ["description"] = Description,
        ["inputSchema"] = InputSchema.DeepClone(),
        ["annotations"] = new JsonObject
        {
            ["title"] = Title,
            ["readOnlyHint"] = Annotations.ReadOnly,
            ["destructiveHint"] = Annotations.Destructive,
            ["idempotentHint"] = Annotations.Idempotent,
            ["openWorldHint"] = false,
        },
    };
}

/// <summary>A JSON Schema built in a line per property.</summary>
internal sealed class Schema
{
    private readonly JsonObject _properties = [];
    private readonly JsonArray _required = [];

    /// <summary>A string property.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <param name="choices">The values it may take, or null for any.</param>
    /// <returns>This.</returns>
    public Schema Text(string name, string description, bool required = false, params string[] choices)
    {
        JsonObject property = new() { ["type"] = "string", ["description"] = description };

        if (choices.Length > 0)
        {
            property["enum"] = new JsonArray([.. choices.Select(c => (JsonNode)c)]);
        }

        return Add(name, property, required);
    }

    /// <summary>An integer property.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <returns>This.</returns>
    public Schema Integer(string name, string description, bool required = false) =>
        Add(name, new JsonObject { ["type"] = "integer", ["description"] = description }, required);

    /// <summary>A number property.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <returns>This.</returns>
    public Schema Number(string name, string description) =>
        Add(name, new JsonObject { ["type"] = "number", ["description"] = description }, false);

    /// <summary>A boolean property.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <returns>This.</returns>
    public Schema Flag(string name, string description) =>
        Add(name, new JsonObject { ["type"] = "boolean", ["description"] = description }, false);

    /// <summary>An array of strings.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <returns>This.</returns>
    public Schema Texts(string name, string description, bool required = false) =>
        Add(name, new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "string" },
            ["description"] = description,
        }, required);

    /// <summary>An array of integers.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <returns>This.</returns>
    public Schema Integers(string name, string description, bool required = false) =>
        Add(name, new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "integer" },
            ["description"] = description,
        }, required);

    /// <summary>
    /// A list of objects, with the shape of one. An array that does not say what it holds is read as a list of strings
    /// by ChatGPT's desktop agent, which then sent each question as text and was refused (seen 2026-12-27, ADR-345
    /// condition 2), so there is no way here to declare an array without its items.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="item">The properties of one object, or null when it is another specification's object.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <returns>This.</returns>
    public Schema Objects(string name, string description, Schema? item = null, bool required = false)
    {
        JsonObject items = item?.Build() ?? new JsonObject { ["type"] = "object" };

        // What the server reads is wider than what is listed (a choice may be a plain string), so a client is not told to refuse the rest.
        items.Remove("additionalProperties");

        return Add(name, new JsonObject { ["type"] = "array", ["items"] = items, ["description"] = description }, required);
    }

    /// <summary>An object passed on to REST as it is.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="description">What it is.</param>
    /// <param name="required">Whether it must be sent.</param>
    /// <returns>This.</returns>
    public Schema Json(string name, string description, bool required = false) =>
        Add(name, new JsonObject { ["type"] = "object", ["description"] = description }, required);

    /// <summary>The schema.</summary>
    /// <returns>The object.</returns>
    public JsonObject Build()
    {
        JsonObject schema = new() { ["type"] = "object", ["properties"] = _properties.DeepClone() };

        if (_required.Count > 0)
        {
            schema["required"] = _required.DeepClone();
        }

        schema["additionalProperties"] = false;

        return schema;
    }

    private Schema Add(string name, JsonObject property, bool required)
    {
        _properties[name] = property;

        if (required)
        {
            _required.Add(name);
        }

        return this;
    }
}

/// <summary>Reading a tool's arguments, refusing a wrong one in a sentence the model can act on.</summary>
internal static class Arguments
{
    /// <summary>A required string.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value.</returns>
    /// <exception cref="McpArgumentException">Missing or not a string.</exception>
    public static string Required(this JsonObject arguments, string name) =>
        arguments.Optional(name) is { Length: > 0 } value
            ? value
            : throw new McpArgumentException($"'{name}' is required.");

    /// <summary>An optional string.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value, or null.</returns>
    public static string? Optional(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out string? s) => s,
            JsonValue v when v.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToJsonString(),
            _ => throw new McpArgumentException($"'{name}' must be a string."),
        };

    /// <summary>An optional integer.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value, or null.</returns>
    public static int? Integer(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out int i) => i,
            JsonValue v when v.TryGetValue(out double d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
            JsonValue v when v.TryGetValue(out string? s) && int.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out int p) => p,
            _ => throw new McpArgumentException($"'{name}' must be an integer."),
        };

    /// <summary>An optional number.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value, or null.</returns>
    public static double? Number(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out double d) && double.IsFinite(d) => d,
            JsonValue v when v.TryGetValue(out string? s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p) && double.IsFinite(p) => p,
            _ => throw new McpArgumentException($"'{name}' must be a number."),
        };

    /// <summary>An optional boolean.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value, or null.</returns>
    public static bool? Flag(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out bool b) => b,
            JsonValue v when v.TryGetValue(out string? s) && bool.TryParse(s, out bool p) => p,
            _ => throw new McpArgumentException($"'{name}' must be true or false."),
        };

    /// <summary>An optional list of strings.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The values, or null.</returns>
    public static IReadOnlyList<string>? Texts(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonArray a when a.All(e => e is JsonValue v && v.TryGetValue(out string? _)) => [.. a.Select(e => e!.GetValue<string>())],
            JsonValue v when v.TryGetValue(out string? s) => [.. s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            _ => throw new McpArgumentException($"'{name}' must be a list of strings."),
        };

    /// <summary>
    /// One element of a list of objects: the object, or the object a client wrote as JSON text; null for anything else.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The object, or null.</returns>
    public static JsonObject? ObjectOrNull(this JsonNode? element)
    {
        if (element is JsonValue v && v.TryGetValue(out string? text) && text.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return element as JsonObject;
    }

    /// <summary>An optional JSON value, as compact text for REST.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="name">The name.</param>
    /// <returns>The JSON text, or null.</returns>
    public static string? JsonText(this JsonObject arguments, string name) =>
        arguments[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out string? s) => s,
            JsonArray a => new JsonArray([.. a.Select(e => e.ObjectOrNull()?.DeepClone() ?? e?.DeepClone())]).ToJsonString(),
            JsonNode n => n.ToJsonString(),
        };
}

/// <summary>A tool argument that is missing or wrong — a tool execution error the model can correct (MCP 2025-11-25).</summary>
/// <param name="message">What is wrong.</param>
internal sealed class McpArgumentException(string message) : Exception(message);
