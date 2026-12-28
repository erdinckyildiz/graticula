using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Host.Collaboration;

/// <summary>Whether two servers' rows are the same row — ADR-372 §5.7. What is the same is not written again.</summary>
internal static class CollaborationRows
{
    /// <summary>A row as text: attributes by name whatever their order or case, numbers by value, geometry without its reference.</summary>
    /// <param name="row">The feature.</param>
    /// <param name="only">The attributes compared, or null for all.</param>
    /// <param name="without">The attributes left out: the object id, and what the server writes itself.</param>
    /// <returns>The text.</returns>
    public static string Canonical(JsonObject row, IReadOnlySet<string>? only, IReadOnlySet<string> without)
    {
        StringBuilder text = new();

        foreach ((string name, JsonNode? value) in CollabJson.Object(row, "attributes")
            .Where(a => !without.Contains(a.Key) && only?.Contains(a.Key) != false && a.Value is not null)
            .OrderBy(a => a.Key.ToUpperInvariant(), StringComparer.Ordinal))
        {
            text.Append(name.ToUpperInvariant()).Append('=');
            Write(text, value);
            text.Append(';');
        }

        if (row["geometry"] is JsonObject geometry && !Empty(geometry))
        {
            foreach ((string name, JsonNode? value) in geometry
                .Where(g => g.Key is not ("spatialReference" or "hasZ" or "hasM") && g.Value is not null).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                text.Append('@').Append(name).Append('=');
                Write(text, value);
            }
        }

        return text.ToString();
    }

    private static readonly HashSet<string> Identity = new(StringComparer.OrdinalIgnoreCase) { "objectid", "fid", "globalid" };

    /// <summary>A row's hash for the ledger of what a synchronisation wrote.</summary>
    public static string Hash(JsonObject row) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(row, null, Identity))))[..24];

    private static bool Empty(JsonObject geometry) =>
        geometry.Where(g => g.Key is not ("spatialReference" or "hasZ" or "hasM"))
            .All(g => g.Value is null || (g.Value is JsonArray list && list.Count == 0)
                || (g.Value is JsonValue value && value.TryGetValue(out string? text) && text == "NaN"));

    private static void Write(StringBuilder text, JsonNode? node)
    {
        switch (node)
        {
            case null:
                text.Append('~');
                break;
            case JsonArray list:
                text.Append('[');
                foreach (JsonNode? one in list)
                {
                    Write(text, one);
                    text.Append(',');
                }

                text.Append(']');
                break;
            case JsonObject members:
                text.Append('{');
                foreach ((string name, JsonNode? value) in members.OrderBy(m => m.Key, StringComparer.Ordinal))
                {
                    text.Append(name).Append(':');
                    Write(text, value);
                    text.Append(',');
                }

                text.Append('}');
                break;
            default:
                switch (node.GetValueKind())
                {
                    case JsonValueKind.Number:
                        text.Append(node.AsValue().TryGetValue(out double number)
                            ? number.ToString("R", CultureInfo.InvariantCulture) : node.ToJsonString());
                        break;
                    case JsonValueKind.String:
                        string said = node.GetValue<string>();
                        text.Append('"').Append(CollaborationExport.IdOf(said) ?? said).Append('"');
                        break;
                    default:
                        text.Append(node.ToJsonString());
                        break;
                }

                break;
        }
    }
}
