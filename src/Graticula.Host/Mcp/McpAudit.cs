using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;

namespace Graticula.Host.Mcp;

/// <summary>
/// Whether the work in flight is an MCP tool's — ADR-341 §5.8. Set around a tool call, so every audit row the REST
/// handlers it reaches write can say which transport asked.
/// </summary>
internal static class McpTransport
{
    private static readonly AsyncLocal<string?> Current = new();

    /// <summary>The tool running, or null outside a tool call.</summary>
    public static string? Tool => Current.Value;

    /// <summary>Marks the work that follows, on this flow, as a tool's.</summary>
    /// <param name="tool">The tool's name.</param>
    /// <returns>What ends the mark.</returns>
    public static IDisposable Enter(string tool)
    {
        string? before = Current.Value;
        Current.Value = tool;

        return new Leave(before);
    }

    private sealed class Leave(string? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}

/// <summary>
/// The audit log, which adds <c>"transport":"mcp"</c> (and the tool) to the detail of every row written during an MCP
/// tool call — ADR-341 §5.8. Outside a call it passes rows on unchanged.
/// </summary>
/// <param name="inner">The log.</param>
internal sealed class McpAuditLog(IAuditLog inner) : IAuditLog
{
    /// <summary>The detail's key naming the transport.</summary>
    public const string TransportKey = "transport";

    /// <inheritdoc/>
    public Task RecordAsync(AuditEvent entry, CancellationToken cancellationToken) =>
        inner.RecordAsync(McpTransport.Tool is { } tool ? entry with { Detail = Marked(entry.Detail, tool) } : entry, cancellationToken);

    /// <summary>The detail with the transport and the tool added; a detail that is not an object is kept under <c>detail</c>.</summary>
    /// <param name="detail">The detail as written.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>The marked detail.</returns>
    public static string Marked(string? detail, string tool)
    {
        JsonObject marked;

        try
        {
            marked = JsonNode.Parse(string.IsNullOrWhiteSpace(detail) ? "{}" : detail) is JsonObject o
                ? o
                : new JsonObject { ["detail"] = JsonNode.Parse(detail!) };
        }
        catch (JsonException)
        {
            marked = new JsonObject { ["detail"] = detail };
        }

        marked[TransportKey] = "mcp";
        marked["mcpTool"] = tool;

        return marked.ToJsonString();
    }
}
