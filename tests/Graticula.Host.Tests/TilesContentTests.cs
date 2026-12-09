using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-546, ADR-278 condition 1: a 3D Tiles archive whose tiles hold glTF 1.0 is told apart from one the SDK draws, by
/// reading its tileset and its first tile. Every tile here is written by the test — headers by the OGC 3D Tiles 1.0
/// layouts and the Khronos glTF 1.0 binary and glTF 2.0 GLB headers — so nothing of anyone else's is in it.
/// </summary>
public sealed class TilesContentTests
{
    [Fact]
    public void A_glb_says_its_version()
    {
        Assert.Equal(1, TilesContent.GltfVersionOf(GltfOneBinary()));
        Assert.Equal(2, TilesContent.GltfVersionOf(GlbTwo()));
    }

    [Fact]
    public void A_b3dm_says_the_version_of_the_glb_it_carries()
    {
        Assert.Equal(1, TilesContent.GltfVersionOf(B3dm(GltfOneBinary())));
        Assert.Equal(2, TilesContent.GltfVersionOf(B3dm(GlbTwo())));
        // A batch table before the glb moves it; the header's lengths say where.
        Assert.Equal(1, TilesContent.GltfVersionOf(B3dm(GltfOneBinary(), batchJson: "{\"id\":[0]}    ")));
    }

    [Fact]
    public void An_i3dm_with_an_embedded_glb_and_a_composite_say_it_too()
    {
        Assert.Equal(1, TilesContent.GltfVersionOf(I3dm(GltfOneBinary())));
        Assert.Equal(1, TilesContent.GltfVersionOf(Cmpt(B3dm(GltfOneBinary()))));
        Assert.Equal(2, TilesContent.GltfVersionOf(Cmpt(B3dm(GlbTwo()))));
    }

    [Fact]
    public void A_gltf_json_says_its_asset_version_and_a_tileset_is_not_gltf()
    {
        Assert.Equal(2, TilesContent.GltfVersionOf("{\"asset\":{\"version\":\"2.0\"},\"meshes\":[]}"u8));
        Assert.Equal(1, TilesContent.GltfVersionOf("{\"asset\":{\"version\":\"1.0\"},\"meshes\":{}}"u8));
        Assert.Equal(1, TilesContent.GltfVersionOf("{\"meshes\":{},\"nodes\":{}}"u8));
        Assert.Null(TilesContent.GltfVersionOf("{\"asset\":{\"version\":\"1.0\"},\"root\":{}}"u8));
        Assert.Null(TilesContent.GltfVersionOf("pnts\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000"u8));
    }

    [Fact]
    public void A_content_uri_resolves_against_its_tileset_and_never_outside_the_archive()
    {
        Assert.Equal("a/b/c.b3dm", TilesContent.Resolve("a/b", "c.b3dm"));
        Assert.Equal("a/c.b3dm", TilesContent.Resolve("a/b", "../c.b3dm?v=1"));
        Assert.Equal("a b/c.b3dm", TilesContent.Resolve(string.Empty, "a%20b/c.b3dm"));
        Assert.Null(TilesContent.Resolve(string.Empty, "../c.b3dm"));
        Assert.Null(TilesContent.Resolve(string.Empty, "https://elsewhere.example/c.b3dm"));
    }

    [Fact]
    public async Task An_archive_of_gltf_one_tiles_is_warned_about_through_an_external_tileset()
    {
        // The shape Lyon's tileset has: a root of external tilesets, the b3dm below them.
        string path = Archive(
            ("tileset.json", Encoding.UTF8.GetBytes(Tileset(null, "tiles/sub.json"))),
            ("tiles/sub.json", Encoding.UTF8.GetBytes(Tileset("0/0.b3dm", null))),
            ("tiles/0/0.b3dm", B3dm(GltfOneBinary())));
        try
        {
            ScenePackages.Package package = new(path, ScenePackages.ReadDirectory(path));
            Assert.Equal(1, await TilesContent.GltfVersionAsync(package, CancellationToken.None));
            string? warning = await TilesContent.WarningAsync(package, CancellationToken.None);
            Assert.NotNull(warning);
            Assert.Contains("glTF 1.0", warning, StringComparison.Ordinal);
            Assert.Contains("3d-tiles-tools upgrade", warning, StringComparison.Ordinal);
            Assert.Contains("--targetVersion 1.1", warning, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task An_archive_of_gltf_two_tiles_and_one_with_no_tiles_are_not_warned_about()
    {
        string drawn = Archive(
            ("tileset.json", Encoding.UTF8.GetBytes(Tileset("box.b3dm", null))),
            ("box.b3dm", B3dm(GlbTwo())));
        string empty = Archive(("tileset.json", Encoding.UTF8.GetBytes(Tileset(null, null))));
        try
        {
            Assert.Null(await TilesContent.WarningAsync(new ScenePackages.Package(drawn, ScenePackages.ReadDirectory(drawn)), CancellationToken.None));
            Assert.Equal(2, await TilesContent.GltfVersionAsync(new ScenePackages.Package(drawn, ScenePackages.ReadDirectory(drawn)), CancellationToken.None));
            Assert.Null(await TilesContent.WarningAsync(new ScenePackages.Package(empty, ScenePackages.ReadDirectory(empty)), CancellationToken.None));
        }
        finally
        {
            File.Delete(drawn);
            File.Delete(empty);
        }
    }

    // ---- the tiles, written to the formats' published layouts ----------------------------------------------------

    /// <summary>A glTF 1.0 binary (KHR_binary_glTF): "glTF", version 1, length, content length, content format 0, JSON.</summary>
    internal static byte[] GltfOneBinary()
    {
        byte[] json = Padded(Encoding.UTF8.GetBytes(
            "{\"asset\":{\"version\":\"1.0\"},\"extensionsUsed\":[\"KHR_binary_glTF\"],\"scene\":\"s\",\"scenes\":{\"s\":{\"nodes\":[]}}}"));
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

    /// <summary>A glTF 2.0 GLB with one JSON chunk.</summary>
    internal static byte[] GlbTwo()
    {
        byte[] json = Padded(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"scenes\":[{\"nodes\":[]}],\"scene\":0}"));
        using MemoryStream glb = new();
        using BinaryWriter w = new(glb);
        w.Write(0x46546C67u);
        w.Write(2u);
        w.Write((uint)(12 + 8 + json.Length));
        w.Write((uint)json.Length);
        w.Write(0x4E4F534Au);
        w.Write(json);
        return glb.ToArray();
    }

    /// <summary>A b3dm of 1.0: a 28-byte header, a feature table of BATCH_LENGTH 0, an optional batch table, the glb.</summary>
    internal static byte[] B3dm(byte[] glb, string? batchJson = null)
    {
        byte[] feature = Padded(Encoding.UTF8.GetBytes("{\"BATCH_LENGTH\":0}"));
        byte[] batch = batchJson is null ? [] : Padded(Encoding.UTF8.GetBytes(batchJson));
        using MemoryStream tile = new();
        using BinaryWriter w = new(tile);
        w.Write(0x6D643362u);
        w.Write(1u);
        w.Write((uint)(28 + feature.Length + batch.Length + glb.Length));
        w.Write((uint)feature.Length);
        w.Write(0u);
        w.Write((uint)batch.Length);
        w.Write(0u);
        w.Write(feature);
        w.Write(batch);
        w.Write(glb);
        return tile.ToArray();
    }

    private static byte[] I3dm(byte[] glb)
    {
        byte[] feature = Padded(Encoding.UTF8.GetBytes("{\"INSTANCES_LENGTH\":0}"));
        using MemoryStream tile = new();
        using BinaryWriter w = new(tile);
        w.Write(0x6D643369u);
        w.Write(1u);
        w.Write((uint)(32 + feature.Length + glb.Length));
        w.Write((uint)feature.Length);
        w.Write(0u);
        w.Write(0u);
        w.Write(0u);
        w.Write(1u);
        w.Write(feature);
        w.Write(glb);
        return tile.ToArray();
    }

    private static byte[] Cmpt(byte[] inner)
    {
        using MemoryStream tile = new();
        using BinaryWriter w = new(tile);
        w.Write(0x74706D63u);
        w.Write(1u);
        w.Write((uint)(16 + inner.Length));
        w.Write(1u);
        w.Write(inner);
        return tile.ToArray();
    }

    private static byte[] Padded(byte[] bytes)
    {
        int pad = (8 - (bytes.Length % 8)) % 8;
        byte[] padded = new byte[bytes.Length + pad];
        bytes.CopyTo(padded, 0);
        for (int i = bytes.Length; i < padded.Length; i++)
        {
            padded[i] = (byte)' ';
        }

        return padded;
    }

    /// <summary>A tileset whose root names a content, a child naming another, or neither.</summary>
    internal static string Tileset(string? content, string? childContent) =>
        "{\"asset\":{\"version\":\"1.0\"},\"geometricError\":100,\"root\":{\"boundingVolume\":{\"region\":[0.506,0.798,0.507,0.799,0,100]},"
        + "\"geometricError\":50,\"refine\":\"REPLACE\""
        + (content is null ? string.Empty : $",\"content\":{{\"uri\":\"{content}\"}}")
        + (childContent is null ? string.Empty
            : $",\"children\":[{{\"boundingVolume\":{{\"region\":[0.506,0.798,0.507,0.799,0,100]}},\"geometricError\":10,\"content\":{{\"uri\":\"{childContent}\"}}}}]")
        + "}}";

    private static string Archive(params (string Name, byte[] Bytes)[] entries)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tiles-{Guid.NewGuid():N}.3tz");
        using FileStream file = File.Create(path);
        using ZipArchive zip = new(file, ZipArchiveMode.Create);
        foreach ((string name, byte[] bytes) in entries)
        {
            using Stream entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(bytes);
        }

        return path;
    }
}
