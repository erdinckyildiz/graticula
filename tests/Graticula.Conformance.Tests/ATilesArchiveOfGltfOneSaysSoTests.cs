using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// D-546, ADR-278 condition 1: a 3D Tiles archive whose tiles hold glTF 1.0 is kept and served as before, and the upload's
/// answer and the document's own say that the map SDK will not draw it and what upgrades it. One of glTF 2.0 says
/// nothing. The archives are written here: a tileset and one b3dm, the glb inside it a glTF 1.0 binary
/// (<c>KHR_binary_glTF</c>) or a glTF 2.0 GLB, each to its published header layout.
/// </summary>
[Collection("catalogue walk")]
public sealed class ATilesArchiveOfGltfOneSaysSoTests : ArcGisClient
{
    [Fact]
    public async Task An_archive_of_gltf_one_tiles_is_kept_served_and_warned_about()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");
        string? old = null, drawn = null;

        try
        {
            (HttpStatusCode made, string body) = await UploadAsync(root, token!, Archive(gltfOne: true), "zz-gltf-one.3tz");
            Assert.True(made == HttpStatusCode.Created, $"Uploading the archive answered {(int)made}: {body}");
            JsonElement answer = JsonDocument.Parse(body).RootElement;
            old = answer.GetProperty("id").GetString();
            Assert.Equal("3DTiles Service", answer.GetProperty("type").GetString());
            string warning = answer.GetProperty("contentWarning").GetString()!;
            Assert.Contains("glTF 1.0", warning, StringComparison.Ordinal);
            Assert.Contains("3d-tiles-tools upgrade", warning, StringComparison.Ordinal);

            // The item page reads the document, and is told the same.
            (HttpStatusCode got, string again) = await RequestAsync(HttpMethod.Get, $"{root}/content/documents/{old}", token!, json: null);
            Assert.Equal(HttpStatusCode.OK, got);
            Assert.Equal(warning, JsonDocument.Parse(again).RootElement.GetProperty("contentWarning").GetString());

            // Kept and served as it is: nothing is converted (ADR-278 §2).
            (HttpStatusCode tile, _) = await RequestAsync(HttpMethod.Get, $"{root}/rest/services/hosted/{old}/3DTilesServer/tiles/0.b3dm", token!, json: null);
            Assert.Equal(HttpStatusCode.OK, tile);

            (made, body) = await UploadAsync(root, token!, Archive(gltfOne: false), "zz-gltf-two.3tz");
            Assert.True(made == HttpStatusCode.Created, $"Uploading the archive answered {(int)made}: {body}");
            answer = JsonDocument.Parse(body).RootElement;
            drawn = answer.GetProperty("id").GetString();
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("contentWarning").ValueKind);
        }
        finally
        {
            foreach (string? id in new[] { old, drawn })
            {
                if (id is not null)
                {
                    await RequestAsync(HttpMethod.Delete, $"{root}/content/documents/{id}", token!, json: null);
                }
            }
        }
    }

    /// <summary>
    /// A deleted archive waits in the recycle bin as what it is: its ArcGIS type, not "document", so Studio and a portal
    /// client name it a 3D tiles layer there (UX review 2026-12-10).
    /// </summary>
    [Fact]
    public async Task A_deleted_archive_is_named_by_its_type_in_the_recycle_bin()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");

        (HttpStatusCode made, string body) = await UploadAsync(root, token!, Archive(gltfOne: false), "zz-binned.3tz");
        Assert.True(made == HttpStatusCode.Created, $"Uploading the archive answered {(int)made}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
        (HttpStatusCode deleted, string said) = await RequestAsync(HttpMethod.Delete, $"{root}/content/documents/{id}", token!, json: null);
        Assert.True(deleted == HttpStatusCode.OK, $"Deleting answered {(int)deleted}: {said}");

        (_, string bin) = await RequestAsync(HttpMethod.Get, $"{root}/admin/recycle-bin", token!, json: null);
        JsonElement? entry = null;

        foreach (JsonElement e in JsonDocument.Parse(bin).RootElement.GetProperty("entries").EnumerateArray())
        {
            if (e.GetProperty("item").GetString() == id)
            {
                entry = e.Clone();
            }
        }

        Assert.True(entry is not null, bin);
        Assert.Equal("3DTiles Service", entry!.Value.GetProperty("kind").GetString());
        await RequestAsync(HttpMethod.Delete, $"{root}/admin/recycle-bin/{entry.Value.GetProperty("id").GetString()}", token!, json: null);
    }

    private async Task<(HttpStatusCode, string)> UploadAsync(string root, string token, byte[] archive, string name)
    {
        using MultipartFormDataContent form = new();
        ByteArrayContent file = new(archive);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/content/documents") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static byte[] Archive(bool gltfOne)
    {
        const string Tileset = "{\"asset\":{\"version\":\"1.0\"},\"geometricError\":100,\"root\":{\"boundingVolume\":"
            + "{\"region\":[0.0842,0.7986,0.0844,0.7988,150,250]},\"geometricError\":50,\"refine\":\"REPLACE\","
            + "\"content\":{\"uri\":\"tiles/0.b3dm\"}}}";
        using MemoryStream zip = new();
        using (ZipArchive archive = new(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "tileset.json", Encoding.UTF8.GetBytes(Tileset));
            Write(archive, "tiles/0.b3dm", B3dm(gltfOne ? GltfOneBinary() : GlbTwo()));
        }

        return zip.ToArray();
    }

    private static void Write(ZipArchive archive, string name, byte[] bytes)
    {
        using Stream entry = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
        entry.Write(bytes);
    }

    /// <summary>A glTF 1.0 binary (KHR_binary_glTF): "glTF", version 1, length, content length, content format 0, JSON.</summary>
    private static byte[] GltfOneBinary()
    {
        byte[] json = Padded("{\"asset\":{\"version\":\"1.0\"},\"extensionsUsed\":[\"KHR_binary_glTF\"],\"scene\":\"s\",\"scenes\":{\"s\":{\"nodes\":[]}}}");
        using MemoryStream glb = new();
        using BinaryWriter w = new(glb);
        w.Write(0x46546C67u);
        w.Write(1u);
        w.Write((uint)(20 + json.Length));
        w.Write((uint)json.Length);
        w.Write(0u);
        w.Write(json);
        return glb.ToArray();
    }

    /// <summary>A glTF 2.0 GLB of one JSON chunk.</summary>
    private static byte[] GlbTwo()
    {
        byte[] json = Padded("{\"asset\":{\"version\":\"2.0\"},\"scenes\":[{\"nodes\":[]}],\"scene\":0}");
        using MemoryStream glb = new();
        using BinaryWriter w = new(glb);
        w.Write(0x46546C67u);
        w.Write(2u);
        w.Write((uint)(20 + json.Length));
        w.Write((uint)json.Length);
        w.Write(0x4E4F534Au);
        w.Write(json);
        return glb.ToArray();
    }

    /// <summary>A b3dm of 3D Tiles 1.0: its 28-byte header, a feature table of BATCH_LENGTH 0, the glb.</summary>
    private static byte[] B3dm(byte[] glb)
    {
        byte[] feature = Padded("{\"BATCH_LENGTH\":0}");
        using MemoryStream tile = new();
        using BinaryWriter w = new(tile);
        w.Write(0x6D643362u);
        w.Write(1u);
        w.Write((uint)(28 + feature.Length + glb.Length));
        w.Write((uint)feature.Length);
        w.Write(0u);
        w.Write(0u);
        w.Write(0u);
        w.Write(feature);
        w.Write(glb);
        return tile.ToArray();
    }

    private static byte[] Padded(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        byte[] padded = new byte[bytes.Length + ((8 - (bytes.Length % 8)) % 8)];
        Array.Fill(padded, (byte)' ');
        bytes.CopyTo(padded, 0);
        return padded;
    }
}
