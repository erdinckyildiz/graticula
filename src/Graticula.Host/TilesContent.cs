using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host;

/// <summary>
/// What a 3D Tiles archive's tiles hold, read far enough to say whether the map SDK can draw them — D-546, ADR-278.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> The Maps SDK's 3D tiles layer draws glTF 2.0 content, in a 3D Tiles 1.1 glb or a 1.0 b3dm (ADR-281 §4).
/// A tileset whose tiles hold <b>glTF 1.0</b> — the Métropole de Lyon's 2023 photomesh is one, its b3dm carrying glTF 1.0
/// with <c>KHR_binary_glTF</c> — loads, settles and draws nothing, with no error the viewer could report (ADR-278
/// condition 1's run of 2026-12-09). The server serves an archive as it is (ADR-278 §2) and converts nothing (§2 C); what
/// it can do is look, and say so where the person meets it.
/// </para>
/// <para>
/// <b>How far it reads.</b> The tileset, then its tiles in breadth-first order, following external tilesets, until one
/// content entry says which glTF it holds: a glb's header version, a b3dm's or an i3dm's embedded glb, a cmpt's first
/// inner tile, or a <c>.gltf</c>'s <c>asset.version</c>. The formats' layouts are the OGC 3D Tiles 1.0 specification's
/// (<see href="https://docs.ogc.org/cs/18-053r2/18-053r2.html"/>, *Batched 3D Model*, *Instanced 3D Model*, *Composite*)
/// and the Khronos glTF specifications' (glTF 1.0's <c>KHR_binary_glTF</c> header carries version 1; glTF 2.0's GLB
/// carries version 2). A tileset is assumed to hold one kind of content throughout, which is how a photogrammetry
/// tool writes one; a mixed tileset is judged by its first content (INFERRED, D-546).
/// </para>
/// </remarks>
internal static class TilesContent
{
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint B3dmMagic = 0x6D643362; // "b3dm"
    private const uint I3dmMagic = 0x6D643369; // "i3dm"
    private const uint CmptMagic = 0x74706D63; // "cmpt"

    /// <summary>The most tilesets — the root and external ones — read before giving up.</summary>
    private const int MaximumTilesets = 8;

    /// <summary>The most content entries opened before giving up.</summary>
    private const int MaximumContents = 4;

    /// <summary>
    /// The sentence a person is told when an archive's tiles hold glTF 1.0, naming the open tool that upgrades them.
    /// The tool and its command are CesiumGS's <c>3d-tiles-tools</c> (Apache-2.0), as its README documents
    /// <c>upgrade</c> and <c>convert</c> (<see href="https://github.com/CesiumGS/3d-tiles-tools"/>); ADR-278 condition 1's run
    /// of 2026-12-09 drew Lyon's tiles after exactly this upgrade.
    /// </summary>
    public const string GltfOneWarning =
        "Its tiles hold glTF 1.0, which the map SDK does not draw: added to a scene, it will show nothing. "
        + "Upgrade the tileset to 3D Tiles 1.1 with CesiumGS's open 3d-tiles-tools "
        + "(npx 3d-tiles-tools upgrade -i tileset.json -o upgraded --targetVersion 1.1), "
        + "package it again as a .3tz (npx 3d-tiles-tools convert -i upgraded -o upgraded.3tz) and replace this file.";

    /// <summary>
    /// The glTF major version an archive's content holds — 1 or 2 — or null when no content entry said (no tiles, only
    /// point clouds, external content, or entries this reader does not recognise).
    /// </summary>
    public static async Task<int?> GltfVersionAsync(ScenePackages.Package package, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(package);
        Queue<(JsonNode Tile, string Base)> tiles = new();
        int tilesets = 0, contents = 0;

        if (await TilesetAsync(package, "tileset.json", cancellation).ConfigureAwait(false) is not { } root)
        {
            return null;
        }

        tilesets++;
        tiles.Enqueue((root, string.Empty));

        while (tiles.Count > 0 && contents < MaximumContents)
        {
            (JsonNode tile, string folder) = tiles.Dequeue();

            foreach (string uri in ContentUris(tile))
            {
                if (Resolve(folder, uri) is not { } path)
                {
                    continue;
                }

                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (tilesets < MaximumTilesets
                        && await TilesetAsync(package, path, cancellation).ConfigureAwait(false) is { } external)
                    {
                        tilesets++;
                        tiles.Enqueue((external, Folder(path)));
                    }

                    continue;
                }

                if (Entry(package, path) is not { } name)
                {
                    continue;
                }

                contents++;
                byte[] bytes = Inflated(await package.ReadAsync(name, cancellation).ConfigureAwait(false));
                if (GltfVersionOf(bytes) is { } version)
                {
                    return version;
                }

                if (contents >= MaximumContents)
                {
                    break;
                }
            }

            if (tile["children"] is JsonArray children)
            {
                foreach (JsonNode? child in children)
                {
                    if (child is not null)
                    {
                        tiles.Enqueue((child, folder));
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The warning for a document, when it is a 3D Tiles archive whose tiles hold glTF 1.0; null for every other document
    /// and for an archive whose tiles are drawn or could not be read.
    /// </summary>
    public static async Task<string?> WarningForAsync(IServiceProvider services, Graticula.Platform.Catalog.Document document, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(document);
        if (!Graticula.Platform.Catalog.Documents.IsTilesArchive(document.Kind)
            || services.GetService(typeof(Graticula.Platform.Catalog.IDocumentStore)) is not Graticula.Platform.Catalog.IDocumentStore documents
            || services.GetService(typeof(ScenePackages)) is not ScenePackages packages
            || await packages.OpenAsync(document, documents, cancellation).ConfigureAwait(false) is not { } package)
        {
            return null;
        }

        return await WarningAsync(package, cancellation).ConfigureAwait(false);
    }

    /// <summary>The warning to give for an archive, or null when its tiles are drawable or could not be read.</summary>
    public static async Task<string?> WarningAsync(ScenePackages.Package package, CancellationToken cancellation)
    {
        try
        {
            return await GltfVersionAsync(package, cancellation).ConfigureAwait(false) == 1 ? GltfOneWarning : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException)
        {
            // An archive that cannot be read this far is refused where it is served; nothing is claimed here.
            return null;
        }
    }

    /// <summary>
    /// The glTF major version a tile's bytes hold, or null when they are not a glb, b3dm, i3dm with an embedded glb,
    /// cmpt of those, or <c>.gltf</c> JSON.
    /// </summary>
    internal static int? GltfVersionOf(ReadOnlySpan<byte> bytes, int depth = 0)
    {
        if (bytes.Length < 12)
        {
            return JsonVersionOf(bytes);
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        switch (magic)
        {
            case GlbMagic:
                return GlbAt(bytes, 0);

            case B3dmMagic:
            {
                // 1.0's 28-byte header; older writers used 20 or 24 bytes, which the 3D Tiles specification notes as
                // legacy b3dm. The glb is found where the declared lengths put it, else at a legacy offset.
                if (bytes.Length >= 28)
                {
                    long at = 28L + Length(bytes, 12) + Length(bytes, 16) + Length(bytes, 20) + Length(bytes, 24);
                    if (GlbAt(bytes, at) is { } found)
                    {
                        return found;
                    }
                }

                return GlbAt(bytes, 20) ?? GlbAt(bytes, 24) ?? Scan(bytes);
            }

            case I3dmMagic:
            {
                // gltfFormat 1 is an embedded glb; 0 is a URI to one, which is not read here.
                if (bytes.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]) != 1)
                {
                    return null;
                }

                long at = 32L + Length(bytes, 12) + Length(bytes, 16) + Length(bytes, 20) + Length(bytes, 24);
                return GlbAt(bytes, at);
            }

            case CmptMagic:
            {
                if (depth > 2 || bytes.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]) == 0)
                {
                    return null;
                }

                ReadOnlySpan<byte> inner = bytes[16..];
                if (inner.Length < 12)
                {
                    return null;
                }

                long length = BinaryPrimitives.ReadUInt32LittleEndian(inner[8..]);
                return GltfVersionOf(length > 0 && length <= inner.Length ? inner[..(int)length] : inner, depth + 1);
            }

            default:
                return JsonVersionOf(bytes);
        }
    }

    private static long Length(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

    private static int? GlbAt(ReadOnlySpan<byte> bytes, long at)
    {
        if (at < 0 || at + 8 > bytes.Length || BinaryPrimitives.ReadUInt32LittleEndian(bytes[(int)at..]) != GlbMagic)
        {
            return null;
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes[((int)at + 4)..]);
        return version is 1 or 2 ? (int)version : null;
    }

    /// <summary>The first glb header in a b3dm whose header lengths did not lead to one, 4-byte aligned.</summary>
    private static int? Scan(ReadOnlySpan<byte> bytes)
    {
        for (int at = 20; at + 8 <= Math.Min(bytes.Length, 1 << 20); at += 4)
        {
            if (GlbAt(bytes, at) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A <c>.gltf</c>'s version: <c>asset.version</c> "2.x" is 2; "1.x", or no <c>asset</c> at all — glTF 1.0 made it
    /// optional and 2.0 required — is 1. A JSON that is a tileset (it has a <c>root</c>) is not glTF.
    /// </summary>
    private static int? JsonVersionOf(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> trimmed = bytes.TrimStart(" \t\r\n"u8);
        if (trimmed.IsEmpty || trimmed[0] != (byte)'{')
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(trimmed) is not JsonObject json || json.ContainsKey("root"))
            {
                return null;
            }

            if (!json.ContainsKey("asset"))
            {
                return json.ContainsKey("meshes") || json.ContainsKey("nodes") ? 1 : null;
            }

            string? version = json["asset"]?["version"]?.GetValue<string>();
            return version is null ? 1 : version.StartsWith('2') ? 2 : version.StartsWith('1') ? 1 : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>A tile's content URIs: 1.0's <c>content.uri</c> (or the pre-1.0 <c>url</c>) and 1.1's <c>contents</c>.</summary>
    private static IEnumerable<string> ContentUris(JsonNode tile)
    {
        if (tile["content"] is JsonObject content && (content["uri"] ?? content["url"]) is JsonValue one
            && one.TryGetValue(out string? uri))
        {
            yield return uri;
        }

        if (tile["contents"] is JsonArray many)
        {
            foreach (JsonNode? each in many)
            {
                if (each is JsonObject c && (c["uri"] ?? c["url"]) is JsonValue v && v.TryGetValue(out string? u))
                {
                    yield return u;
                }
            }
        }
    }

    /// <summary>A content URI as an archive path, relative to the tileset that names it; null for one outside the archive.</summary>
    internal static string? Resolve(string folder, string uri)
    {
        string bare = uri.Split('?', '#')[0];
        if (bare.Length == 0 || bare.Contains("://", StringComparison.Ordinal) || bare.StartsWith('/'))
        {
            return null;
        }

        List<string> parts = [.. folder.Split('/', StringSplitOptions.RemoveEmptyEntries)];
        foreach (string part in Uri.UnescapeDataString(bare).Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    private static string Folder(string path) => path.LastIndexOf('/') is var slash and > 0 ? path[..slash] : string.Empty;

    private static string? Entry(ScenePackages.Package package, string path) =>
        package.Find(path.ToLowerInvariant(), path.ToLowerInvariant() + ".gz");

    private static async Task<JsonNode?> TilesetAsync(ScenePackages.Package package, string path, CancellationToken cancellation)
    {
        if (Entry(package, path) is not { } name)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(Inflated(await package.ReadAsync(name, cancellation).ConfigureAwait(false)))?["root"];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An entry's bytes with gzip taken off when it is gzip by its own head, whatever its name says.</summary>
    private static byte[] Inflated(byte[] stored)
    {
        if (stored.Length < 2 || stored[0] != 0x1f || stored[1] != 0x8b)
        {
            return stored;
        }

        using MemoryStream plain = new();
        using (GZipStream gzip = new(new MemoryStream(stored), CompressionMode.Decompress))
        {
            gzip.CopyTo(plain);
        }

        return plain.ToArray();
    }
}
