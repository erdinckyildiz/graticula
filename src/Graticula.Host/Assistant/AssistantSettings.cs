using System;
using System.Text.Json.Nodes;
using Graticula.Platform.Secrets;

namespace Graticula.Host.Assistant;

/// <summary>
/// An organization's assistant setting (ADR-346 §5.3): the provider, the model, the sealed key and whether the
/// administration tier is offered. Stored as one JSON value under <see cref="Name"/>.
/// </summary>
/// <param name="Provider"><see cref="Off"/>, <see cref="Anthropic"/> or <see cref="OpenAi"/>.</param>
/// <param name="Model">The model's identifier, or null for the provider's default.</param>
/// <param name="SealedKey">The key as <see cref="SecretProtector"/> sealed it, base64, or null when none is set.</param>
/// <param name="KeyVersion">The protector key that sealed it.</param>
/// <param name="KeyEnds">The key's last four characters, which is all of it the setting ever shows.</param>
/// <param name="Admin">Whether the assistant is offered the administration tier.</param>
internal sealed record AssistantSettings(
    string Provider,
    string? Model,
    string? SealedKey,
    int KeyVersion,
    string? KeyEnds,
    bool Admin)
{
    /// <summary>The setting's name in the store.</summary>
    public const string Name = "assistant";

    /// <summary>No assistant.</summary>
    public const string Off = "off";

    /// <summary>Claude.</summary>
    public const string Anthropic = "anthropic";

    /// <summary>OpenAI's models.</summary>
    public const string OpenAi = "openai";

    /// <summary>The setting before an administrator has chosen anything.</summary>
    public static AssistantSettings None { get; } = new(Off, null, null, 0, null, false);

    /// <summary>Whether a provider is chosen and a key is set: the only state in which members see an assistant.</summary>
    public bool On => Provider != Off && SealedKey is not null;

    /// <summary>The model a turn uses.</summary>
    public string? ModelOrDefault => Model ?? (Provider == Anthropic ? AnthropicAssistantModel.DefaultModel : null);

    /// <summary>Whether a provider name is one this server speaks.</summary>
    /// <param name="provider">The name.</param>
    /// <returns>True for the two providers and <see cref="Off"/>.</returns>
    public static bool Known(string? provider) => provider is Off or Anthropic or OpenAi;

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

            string provider = value["provider"]?.GetValue<string>() ?? Off;

            return new AssistantSettings(
                Known(provider) ? provider : Off,
                value["model"]?.GetValue<string>(),
                value["key"]?.GetValue<string>(),
                value["keyVersion"]?.GetValue<int>() ?? 0,
                value["keyEnds"]?.GetValue<string>(),
                value["admin"]?.GetValue<bool>() ?? false);
        }
        catch (Exception wrong) when (wrong is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return None;
        }
    }

    /// <summary>The value to store.</summary>
    /// <returns>JSON.</returns>
    public string Format() => new JsonObject
    {
        ["provider"] = Provider,
        ["model"] = Model,
        ["key"] = SealedKey,
        ["keyVersion"] = SealedKey is null ? null : KeyVersion,
        ["keyEnds"] = KeyEnds,
        ["admin"] = Admin,
    }.ToJsonString();

    /// <summary>This setting with a new key sealed in it.</summary>
    /// <param name="protector">The platform's secret protector.</param>
    /// <param name="key">The key as the administrator entered it.</param>
    /// <returns>The setting.</returns>
    public AssistantSettings WithKey(SecretProtector protector, string key)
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
