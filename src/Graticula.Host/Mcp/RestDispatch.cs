using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Mcp;

/// <summary>A file sent as one part of a multipart form — an attachment.</summary>
/// <param name="Field">The form field's name.</param>
/// <param name="FileName">The file's name.</param>
/// <param name="ContentType">Its media type.</param>
/// <param name="Bytes">Its content.</param>
internal sealed record RestFile(string Field, string FileName, string ContentType, byte[] Bytes);

/// <summary>
/// One request an MCP tool makes of this server's own REST surface — ADR-341 §5.4: a tool is a REST call, never a read
/// or a write of the store.
/// </summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path from the server's root, already escaped segment by segment.</param>
/// <param name="Query">Query parameters, or null.</param>
/// <param name="Form">Form fields, sent <c>application/x-www-form-urlencoded</c> (or multipart with <paramref name="File"/>), or null.</param>
/// <param name="Json">A JSON body, or null.</param>
/// <param name="File">A file, which makes the form multipart, or null.</param>
internal sealed record RestRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string>? Query = null,
    IReadOnlyDictionary<string, string>? Form = null,
    string? Json = null,
    RestFile? File = null);

/// <summary>What the REST surface answered.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="ContentType">The media type, or null.</param>
/// <param name="Body">The body, at most the dispatcher's ceiling.</param>
/// <param name="Truncated">Whether the body was longer than the ceiling and was cut.</param>
internal sealed record RestAnswer(int Status, string? ContentType, byte[] Body, bool Truncated = false)
{
    /// <summary>The body as text.</summary>
    public string Text => Encoding.UTF8.GetString(Body);

    /// <summary>The body as JSON, or null when it is not JSON (or was cut).</summary>
    public JsonNode? Json
    {
        get
        {
            if (Truncated || Body.Length == 0)
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(Body);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Whether REST refused: a status of 400 or more, or an ArcGIS error envelope in a 200 (ArcGIS faces answer some
    /// refusals that way — ADR-329).
    /// </summary>
    public bool Refused => Status >= 400 || (Json is JsonObject o && o["error"] is JsonObject);
}

/// <summary>Sends a <see cref="RestRequest"/> through this server's REST surface as the MCP caller.</summary>
internal interface IRestDispatcher
{
    /// <summary>Sends it.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The answer. Never throws for a refusal; a refusal is an answer.</returns>
    Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken);
}
