using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Platform.Secrets;

namespace Graticula.Host.Assistant;

/// <summary>
/// One way to reach a model: a provider, its sealed key, and for a compatible server its address (ADR-348 §3).
/// </summary>
/// <param name="Id">The connection's identifier within the organisation's setting.</param>
/// <param name="Name">What the administrator calls it.</param>
/// <param name="Provider"><see cref="AssistantSettings.Anthropic"/>, <see cref="AssistantSettings.OpenAi"/> or <see cref="AssistantSettings.Compatible"/>.</param>
/// <param name="Endpoint">For a compatible server, its address up to and including its version; otherwise null.</param>
/// <param name="SealedKey">The key as <see cref="SecretProtector"/> sealed it, base64, or null when none is set.</param>
/// <param name="KeyVersion">The protector key that sealed it.</param>
/// <param name="KeyEnds">The key's last four characters, which is all of it the setting ever shows.</param>
internal sealed record AssistantConnection(
    string Id,
    string Name,
    string Provider,
    string? Endpoint,
    string? SealedKey,
    int KeyVersion,
    string? KeyEnds)
{
    /// <summary>Whether it can be used: a key for Anthropic and OpenAI, an address for a compatible server.</summary>
    public bool Ready => Provider == AssistantSettings.Compatible ? Endpoint is not null : SealedKey is not null;

    /// <summary>The connection with a new key sealed in it.</summary>
    /// <param name="protector">The platform's secret protector.</param>
    /// <param name="key">The key as the administrator entered it.</param>
    /// <returns>The connection.</returns>
    public AssistantConnection WithKey(SecretProtector protector, string key)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentException.ThrowIfNullOrEmpty(key);

        return this with
        {
            SealedKey = Convert.ToBase64String(protector.Protect(key)),
            KeyVersion = protector.KeyVersion,
            KeyEnds = key.Length > 8 ? key[^4..] : null,
        };
    }

    /// <summary>The key, unsealed, or null when none is set.</summary>
    /// <param name="protector">The platform's secret protector.</param>
    /// <returns>The key.</returns>
    /// <exception cref="SecretProtectionException">The key was sealed with a protector key this server does not hold.</exception>
    public string? Key(SecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);

        return SealedKey is null ? null : protector.Unprotect(Convert.FromBase64String(SealedKey), KeyVersion);
    }
}

/// <summary>Which connection and model one place in Studio uses (ADR-348 §3).</summary>
/// <param name="Connection">The connection's <see cref="AssistantConnection.Id"/>.</param>
/// <param name="Model">The model's identifier, or null for the provider's default.</param>
internal sealed record AssistantUse(string Connection, string? Model);

/// <summary>
/// An organisation's assistant setting: the connections it has, which one each place in Studio uses, and whether the
/// administration tier is offered (ADR-346 §5.3, ADR-348 §3). Stored as one JSON value under <see cref="Name"/>, per
/// organisation.
/// </summary>
/// <param name="Connections">The connections, in the order the administrator made them.</param>
/// <param name="Uses">The place → the connection and model it uses; a place not here has no assistant.</param>
/// <param name="Admin">Whether the conversation is offered the administration tier.</param>
/// <param name="MonthlyTokens">The organisation's budget of tokens (input and output) per calendar month, UTC; null for no limit.</param>
/// <param name="MemberMonthlyTokens">The same, for each member alone; null for no limit.</param>
internal sealed record AssistantSettings(
    ImmutableArray<AssistantConnection> Connections,
    ImmutableDictionary<string, AssistantUse> Uses,
    bool Admin,
    long? MonthlyTokens = null,
    long? MemberMonthlyTokens = null)
{
    /// <summary>The most a monthly budget may be, in tokens: ten billion, far past any month a real organisation spends.</summary>
    public const long MostMonthlyTokens = 10_000_000_000;

    /// <summary>Whether a budget as an administrator sent it is one this setting keeps: null (no limit), or 1 to <see cref="MostMonthlyTokens"/>.</summary>
    /// <param name="tokens">The budget.</param>
    /// <returns>Whether it is valid.</returns>
    public static bool ValidBudget(long? tokens) => tokens is null or (>= 1 and <= MostMonthlyTokens);

    /// <summary>The setting's name in the store.</summary>
    public const string Name = "assistant";

    /// <summary>The most connections one organisation keeps.</summary>
    public const int MostConnections = 8;

    /// <summary>Claude.</summary>
    public const string Anthropic = "anthropic";

    /// <summary>OpenAI's models.</summary>
    public const string OpenAi = "openai";

    /// <summary>
    /// A server that speaks OpenAI's Chat Completions at an address the administrator names — Azure OpenAI, Ollama, vLLM,
    /// a gateway — with or without a key (ADR-348).
    /// </summary>
    public const string Compatible = "compatible";

    /// <summary>The conversation in Studio's panel.</summary>
    public const string Chat = "chat";

    /// <summary>The conversation in Map Viewer, which sees the map.</summary>
    public const string Map = "map";

    /// <summary>Writing a form's questions in the form designer.</summary>
    public const string Form = "form";

    /// <summary>Writing an Arcade expression beside an expression field.</summary>
    public const string Arcade = "arcade";

    /// <summary>Writing a filter (a SQL where clause) beside a filter field.</summary>
    public const string Filter = "filter";

    /// <summary>Suggesting an item's title, summary, description and tags.</summary>
    public const string Details = "details";

    /// <summary>Every place, in the order the settings screen lists them.</summary>
    public static ImmutableArray<string> Places { get; } = [Chat, Map, Form, Arcade, Filter, Details];

    /// <summary>The places that hold a conversation with tools; the rest are helpers that answer once, without tools.</summary>
    public static ImmutableHashSet<string> Conversations { get; } = [Chat, Map];

    /// <summary>The setting before an administrator has chosen anything.</summary>
    public static AssistantSettings None { get; } = new([], ImmutableDictionary<string, AssistantUse>.Empty, false);

    /// <summary>Whether a provider name is one this server speaks.</summary>
    /// <param name="provider">The name.</param>
    /// <returns>True for the three providers.</returns>
    public static bool Known(string? provider) => provider is Anthropic or OpenAi or Compatible;

    /// <summary>The connection with this identifier, or null.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The connection.</returns>
    public AssistantConnection? Connection(string? id) => Connections.FirstOrDefault(c => c.Id == id);

    /// <summary>The connection and model a place uses, when it has a ready connection and a model; otherwise null.</summary>
    /// <param name="place">The place.</param>
    /// <returns>The connection and the model.</returns>
    public (AssistantConnection Connection, string Model)? For(string place) =>
        Uses.TryGetValue(place, out AssistantUse? use)
        && Connection(use.Connection) is { Ready: true } connection
        && (use.Model ?? DefaultModel(connection.Provider)) is { } model
            ? (connection, model)
            : null;

    /// <summary>Whether a place has an assistant: the only state in which members see it there.</summary>
    /// <param name="place">The place.</param>
    /// <returns>Whether it is on.</returns>
    public bool On(string place) => For(place) is not null;

    /// <summary>The model a provider uses when none is named: Anthropic's own; the others have none.</summary>
    /// <param name="provider">The provider.</param>
    /// <returns>The model, or null.</returns>
    public static string? DefaultModel(string provider) => provider == Anthropic ? AnthropicAssistantModel.DefaultModel : null;

    /// <summary>The setting a stored value names; <see cref="None"/> for none or one that does not parse.</summary>
    /// <param name="stored">The stored value.</param>
    /// <returns>The setting.</returns>
    public static AssistantSettings Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return None;
        }

        try
        {
            if (JsonNode.Parse(stored) is not JsonObject value)
            {
                return None;
            }

            ImmutableArray<AssistantConnection> connections =
            [
                .. (value["connections"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Select(c => new AssistantConnection(
                        c["id"]?.GetValue<string>() ?? string.Empty,
                        c["name"]?.GetValue<string>() ?? string.Empty,
                        c["provider"]?.GetValue<string>() ?? string.Empty,
                        c["endpoint"]?.GetValue<string>(),
                        c["key"]?.GetValue<string>(),
                        c["keyVersion"]?.GetValue<int>() ?? 0,
                        c["keyEnds"]?.GetValue<string>()))
                    .Where(c => c.Id.Length > 0 && Known(c.Provider)),
            ];

            Dictionary<string, AssistantUse> uses = new(StringComparer.Ordinal);

            if (value["uses"] is JsonObject named)
            {
                foreach ((string place, JsonNode? use) in named)
                {
                    if (Places.Contains(place) && use is JsonObject chosen && chosen["connection"]?.GetValue<string>() is { Length: > 0 } id)
                    {
                        uses[place] = new AssistantUse(id, chosen["model"]?.GetValue<string>());
                    }
                }
            }

            return new AssistantSettings(
                connections,
                uses.ToImmutableDictionary(StringComparer.Ordinal),
                value["admin"]?.GetValue<bool>() ?? false,
                Budget(value["monthlyTokens"]),
                Budget(value["memberMonthlyTokens"]));
        }
        catch (Exception wrong) when (wrong is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return None;
        }
    }

    /// <summary>A stored budget: a whole number in range, otherwise none, so a value written by hand cannot lock everyone out.</summary>
    private static long? Budget(JsonNode? stored)
    {
        try
        {
            return stored is JsonValue number && number.TryGetValue(out long tokens) && ValidBudget(tokens) ? tokens : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The value to store.</summary>
    /// <returns>JSON.</returns>
    public string Format()
    {
        JsonObject uses = [];

        foreach (string place in Places)
        {
            if (Uses.TryGetValue(place, out AssistantUse? use))
            {
                uses[place] = new JsonObject { ["connection"] = use.Connection, ["model"] = use.Model };
            }
        }

        return new JsonObject
        {
            ["connections"] = new JsonArray([.. Connections.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["name"] = c.Name,
                ["provider"] = c.Provider,
                ["endpoint"] = c.Endpoint,
                ["key"] = c.SealedKey,
                ["keyVersion"] = c.SealedKey is null ? null : c.KeyVersion,
                ["keyEnds"] = c.KeyEnds,
            })]),
            ["uses"] = uses,
            ["admin"] = Admin,
            ["monthlyTokens"] = MonthlyTokens,
            ["memberMonthlyTokens"] = MemberMonthlyTokens,
        }.ToJsonString();
    }
}
