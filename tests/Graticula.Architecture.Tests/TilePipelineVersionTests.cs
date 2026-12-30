using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Graticula.Tiles;
using Xunit;

namespace Graticula.Architecture.Tests;

/// <summary>
/// The tiling pipeline's declared generation cannot go stale.
/// </summary>
/// <remarks>
/// <para>
/// <b>[D-155](../../docs/architecture-debt.md), and the fix it names is the one that
/// does not work.</b> The tile cache key described the data and never the code, so an
/// upgrade that changed how a tile is drawn kept every key it had. Stamping the release
/// into the path throws away every tile on every release, including the ones that change
/// nothing about tiling — which is
/// [ADR-010](../../docs/adr/ADR-010-caching.md) §8's objection arriving from the other
/// side.
/// </para>
/// <para>
/// <b>So the generation is declared, and this is what stops the declaration lying.</b>
/// D-155 names that risk exactly: a stamp maintained by whoever changes the pipeline is
/// unmaintained the first time somebody forgets, and then it lies in the situation it
/// exists for — the same argument [Q-101](../../docs/open-questions.md) makes about a
/// hand-maintained capability vocabulary, and the same answer. The build fails when the
/// files that decide a tile's bytes change and <see cref="TilePipeline.Version"/> does
/// not.
/// </para>
/// <para>
/// <b>It hashes source text, which is coarse on purpose.</b> A comment edit trips it. The
/// alternative — hashing IL, or listing methods — is a second description of what the
/// pipeline is, and a wrong one drifts silently while this one fails loudly and is
/// answered in one line. Failing on a comment costs a moment's thought about whether the
/// bytes moved; failing to fail costs a map drawn from two generations of code.
/// </para>
/// </remarks>
public sealed class TilePipelineVersionTests
{
    /// <summary>
    /// The files whose contents decide what bytes a tile is made of.
    /// </summary>
    /// <remarks>
    /// <b>Named rather than globbed.</b> A glob over <c>src/</c> would trip on every
    /// commit and teach whoever hits it to raise the number without thinking, which is
    /// worse than no check. A file joining this list is a decision somebody takes when
    /// they add something that draws a tile.
    /// </remarks>
    private static readonly string[] Pipeline =
    [
        "src/Graticula.Core/Tiles/TileCacheKey.cs",
        "src/Graticula.Core/Tiles/TileAddress.cs",
        "src/Graticula.Core/Tiles/ITileSource.cs",
        "src/Graticula.Providers.PostGis/PostGisTileSource.cs",
        "src/Graticula.Host/VectorTileEndpoints.cs",

        // <b>A GeoParquet layer's tile left this list on 2026-10-20 with the files that drew it</b> — ADR-206 tiles
        // the datastore only, so PostGisMvtEncoder and ReadTileSource (GeoParquetTileSource until that morning) are gone.

        // <b>A service's grid, since ADR-096 (2026-09-29).</b> Where a tile is, which levels exist, when a level is
        // simplified and what the cache key says about the grid are all decided here now — for Web Mercator by
        // delegating to the code above, for any other grid by its own arithmetic.
        "src/Graticula.Core/Tiles/VectorTileScheme.cs",
    ];

    /// <summary>
    /// The hash the files had when <see cref="TilePipeline.Version"/> was last raised.
    /// </summary>
    /// <remarks>
    /// <b>Recorded here rather than generated into source.</b> A file the build rewrites
    /// is a file that agrees with itself by construction, which is the check answering
    /// its own question.
    /// </remarks>
    private const string RecordedHash =
        // <b>Moved 2026-12-30 for ADR-389, and the version deliberately did not move.</b> `PostGisTileSource` reads a class of
        // an enterprise geodatabase through the relation of its current rows. Every other layer's relation is its table, as before.
        // <b>Moved 2026-12-28 with the version, to 5.</b> A tile of the first levels over a layer in a local projection is
        // filled, where it was empty.
        // <b>Moved 2026-12-25 for ADR-366, and the version deliberately did not move.</b> The services directory's
        // "ArcGIS SDK" link in VectorTileEndpoints is gone with the SDK; no tile byte moves.
        // <b>Moved again 2026-10-29 for D-267, and the version deliberately did not move.</b> A built part is counted
        // after it is made and a dense one noted on its layer; the bytes are read, never changed.
        // <b>Moved 2026-10-29 for D-287, and the version deliberately did not move.</b> `SpriteLayout.Fit` keeps a
        // generated sprite sheet within 4,096 pixels; a sheet that fitted is laid out as before, and no tile byte moves —
        // the sheet is a picture beside the tiles, not in them.
        // <b>Moved 2026-10-20 for ADR-206, and the version deliberately did not move.</b> Tiles come from the datastore
        // only: the encoder for rows read elsewhere left this list, `ITileSource`'s remarks and the tile route's refusal
        // were rewritten, and `Tileable` asks `hosted` alone. Every datastore tile is cut, keyed and encoded as before;
        // a registered layer's tiles, keyed by its source, are no longer served at all.
        // <b>Moved 2026-10-20 for ADR-205 §5c, and the version deliberately did not move.</b> GeoParquetTileSource
        // became Core's ReadTileSource so an Oracle layer's rows reach the same encoder, and it now asks its reader for
        // index-intersects where it asked envelope-intersects — which a GeoParquet reader answers with the same exact
        // box test, so not one GeoParquet tile reads a different row. An Oracle layer had no tiles before.
        // <b>Moved 2026-10-15 for D-297, and the version moved with it, to 4.</b> `PostGisTileSource` selects the
        // attributes a layer describes as doubles `::double precision`, so a `numeric` column's value in a tile is a
        // double where it was text: the bytes of every tile of such a layer change.
        // <b>Moved 2026-10-13 for credits, and the version deliberately did not move.</b> The VectorTileServer document
        // states its service's copyrightText, which every client's attribution reads; the route passes it to the writer.
        // No tile route, key, encoder or byte of a tile moved.
        // <b>Moved 2026-10-11 for a page, and the version deliberately did not move.</b> The service document route
        // answers a browser that asks for HTML with a page and its View in links, as the FeatureServer and MapServer
        // faces do; every other caller gets the document it got. No tile route, key, encoder or byte of a tile moved.
        // <b>Moved 2026-09-30 for a comment, and the version deliberately did not move.</b> D-288 derives each TUREF
        // zone's built-in grid from the whole country, and `Derive`'s worked example in `VectorTileScheme` now says
        // TM30's 1,772 km is 3460.9375 m (TUREF's area of use, offshore included). A grid is part of a tile's cache key (its fingerprint), so a service set
        // to the new grid gets new keys by that alone; no tile of any grid is cut differently.
        // <b>Moved 2026-09-30 for a size guess, and the version deliberately did not move.</b>
        // `VectorTileScheme.MercatorLevelOf` was added so a seed's or an export's size guess reads another grid's
        // level as the Mercator level of the same pixel (TM30's level 8 had been guessed at 1 MB a tile, 85 GB for
        // levels 0-8). Nothing that cuts, encodes or addresses a tile calls it; not one byte of a tile changed.
        // <b>Raised to version 3 on 2026-09-29 — ADR-085 §5.1 amended, D-284.</b> A line is no longer left out of a
        // tile for being smaller than a pixel: the showcase's province boundaries, stored as 5,433 short lines, drew
        // dashed in ArcGIS Pro at 1:10.7 million because every piece under a pixel was dropped. A low-zoom tile of a
        // line layer now holds pieces a version-2 tile left out, so every tile cached before is unreachable, which is
        // the intended effect. The same commit moved `VectorTileEndpoints` for D-285 — the generated style carries
        // the service's `name` and `resources/info` is served — which alone would not have raised it: a style and a
        // resource list are documents beside the tiles.
        // <b>Raised to version 2 on 2026-09-24 — Q-157.</b> A tile leaves out a line or polygon smaller
        // than a pixel and simplifies at half a pixel through z14 (benchmarks/tile-generalisation), which
        // changes the bytes of nearly every low-zoom tile; every tile cached before is unreachable, which is
        // the intended effect. The two GeoParquet files joined the list with it.
        // <b>Moved 2026-09-23 for a header again, and the version deliberately did not move.</b>
        // V-56's tile half: a tile with a layer somebody can edit is sent `no-cache` rather than a
        // lifetime, so a browser asks before reusing it. What a browser may do with a tile changed;
        // not one byte of the tile did.
        // <b>Moved 2026-09-15 for a header, and the version deliberately did not move.</b>
        // `VectorTileEndpoints.WriteTileAsync` stopped writing `Cache-Control: public` for every
        // tile and takes the value from `QueryResponseCaching.CacheControlFor` — private unless the
        // caller is anonymous and every layer is public. Which caches may keep a tile changed; not
        // one byte of the tile did. CI was red on this for one push, because the architecture suite
        // was not among those run before it.
        // <b>Moved 2026-09-14 for two changes, and the version deliberately did not move.</b>
        // 27e311d made GeoParquet layers tileable: their tiles are new, and a hosted layer's key is
        // unchanged because the file version it adds is null for one. ADR-070 leaves a layer out of a
        // tile outside its visible range, checked before the cache — a layer with no range builds the
        // same bytes, and a cached tile of a ranged layer is never reached at a level it is left out
        // of. CI had been red on this since 27e311d.
        // <b>Moved 2026-09-09 for a comment, and the version deliberately did not move with
        // it.</b> `VectorTileEndpoints` is in the list above and its doc comment named
        // `information_schema` as where a field's type comes from; the field list moved to
        // `pg_attribute` that day ([D-231](../../docs/architecture-debt.md)) and the sentence
        // was corrected. Not one byte of a tile is decided differently, so raising
        // `TilePipeline.Version` would have made every cached tile in every deployment
        // unreachable to fix a sentence — which is the wrong half of the choice this check
        // exists to force somebody to make.
        //
        // <b>And it caught a real miss rather than a hypothetical one.</b> The comment shipped
        // in `e7b0d09` with this guard red: four suites were run after that edit and this was
        // not one of them, and it is the only one that watches the file that changed.
        //
        // <b>Moved again 2026-09-09, and again the version deliberately did not.</b>
        // `VectorTileEndpoints` gained an `Age` response header on a tile answered from
        // the store ([D-248](../../docs/architecture-debt.md)): the cache was already
        // reading the entry's stamp on every hit to decide freshness and discarding it,
        // so a proxy in front of this server restarted the whole `max-age` from its own
        // receipt. **A header is not a byte of a tile** — the same bytes are served,
        // encoded the same way, from the same key — so raising `TilePipeline.Version`
        // would have thrown away every cached tile in every deployment to describe them
        // more accurately, which is the wrong half of the choice this check forces.
        //
        // <b>Moved 2026-09-15, and the version did not move.</b> `VectorTileEndpoints.Tileable`
        // became `internal` so the services directory asks the tile face's own rule instead of a
        // copy of it: the directory still read `IsHosted`, so a GeoParquet service answered on
        // /VectorTileServer and was never listed there. Visibility is not a byte of a tile.
        //
        // <b>Moved 2026-09-23, and the version did not move.</b> Every error envelope gained
        // `details: []` (V-60) — the tile face's refusals among them. A refusal is not a tile.
        
        // <b>The hash moved twice on 2026-09-25 and the version did not</b> — V-63's tile map is a new route beside the
        // tiles, and ADR-028 condition 3 checks a stored style again where it is served; neither changes a byte of
        // a tile.

        // <b>Moved 2026-09-28 for a comment, and the version did not move.</b> `WebMercator`'s remarks said
        // reprojecting a tile was not implemented; it has been since 0eaf635, and the paragraph now says so.
        // CI was red on this for two pushes (eec54dd, 59266bd): the architecture suite was not run first.

        // <b>Moved 2026-09-29, and the version did not move.</b> ADR-092: the sprite routes serve the sheet a
        // publisher uploaded instead of an empty one, and a stored style is checked against that sheet's icon names
        // where it is served. A sprite sheet and a style are resources beside the tiles; not one byte of a tile is
        // decided differently.
        // <b>Moved again 2026-09-29, and the version did not move.</b> A tile's ETag became weak, because tiles are
        // compressed since ADR-068 §9 and one tag now covers three encodings. A validator is a header, not a byte.
        // <b>Moved 2026-09-29 for ADR-093, and the version did not move.</b> The tile route's per-layer loop body
        // became `VectorTileEndpoints.LayerPartAsync` and `KeyOf`, unchanged, so a seed builds and stores a tile
        // through the route's own code; the one addition is an optional permit taken around a build, which serving
        // passes as null. Same key, same source, same bytes.
        // <b>Moved again 2026-09-29 for D-277, and the version did not move.</b> Serving now passes the permit a
        // seed passes (`LayerConnections.AdmitTileBuildAsync`), and the cache-or-build half of `LayerPartAsync`
        // became `CachedOrBuiltAsync`, unchanged, so the admission can be tested without a database. Whether a
        // cold tile is built now or refused with a 503 changed; the bytes of a tile that is built did not.
        // <b>Moved again 2026-09-29 for ADR-094, and the version did not move.</b> `VectorTileEndpoints` serves a
        // service's named styles at `resources/styles/{name}.json` beside `root.json`, and checks a stored style
        // against the origins an administrator allows before serving it. Both are the style document, a resource
        // beside the tiles; the tile route is untouched and not one byte of a tile is decided differently.
        // <b>Moved again 2026-09-29 for ADR-095, and the version did not move.</b> A registered PostGIS layer is
        // tileable (`Tileable` asks `TileSources.Tiled`), and its key's fingerprint carries its database as the
        // version a GeoParquet layer's carries its file's — null for a hosted layer, so no hosted key moved, and
        // `RegisteredLayersServeTilesTests.A_hosted_layers_key_is_what_it_was_before_ADR_095` pins that. A new
        // kind of source gained tiles; the statement, the attributes and the bytes of every existing tile are the
        // same. The rest is a lifetime (`LifetimeOf`), a once-per-layer notice for an unindexed table, a refusal's
        // wording and a comment in `PostGisTileSource`.
        // <b>Moved again 2026-09-29 for ADR-096, and the version did not move.</b> A service may be cut on a grid
        // other than Web Mercator, and `VectorTileScheme` joined the list above because it now decides where a tile
        // is. For a service nobody set — every service that exists — every expression the statements build is the
        // text it was (`PostGisTileSource.BoundsSql`, `SimplifyWhen` and `FilterBox` answer the old text for Web
        // Mercator), the parameters are the same three, the envelope and the address check are `TileAddress`'s, and
        // the key's fingerprint appends nothing for Web Mercator — `TilingSchemeTests` pins that. Another grid's tiles
        // are new bytes under new keys, which is what a new grid is.
        // <b>Moved again 2026-09-29 for ADR-097, and the version did not move.</b> The tile route's body after the
        // address check became `VectorTileEndpoints.ServeTileAsync`, unchanged, so OGC API Tiles and WMTS serve a
        // tile through the route's own loop, keys, admission and headers. Which faces reach the code changed; the
        // code that decides a tile's bytes and its key did not move a character.
        // <b>Moved again 2026-09-29 for ADR-098, and the version did not move.</b> `VectorTileEndpoints` split three
        // things out, unchanged, so an exported package carries what the routes serve: the service document
        // (`ServiceDocumentAsync`), the stored style's check (`StoredStyleFitsNowAsync`) and the generated style
        // (`GeneratedStyle`); `TileableAsync` and the empty sprite sheet became internal; and the service document says
        // `exportTilesAllowed: true` with `maxExportTilesCount` only for a caller the service lets export — every other
        // caller's document is the object it was. Nothing that builds a tile, keys it or joins its parts moved.
        // <b>Moved again 2026-09-29 for ADR-010 §5.1a and §3 (D-278), and the version did not move.</b> A refused
        // build may be answered by the cache's expired copy of the same key (`PartOrStandInAsync`, `StandInAsync`),
        // marked `X-Tile-Cache: STALE` and kept a minute downstream (`max-age` = `Age` + 60); the response half of `ServeTileAsync` became
        // `RespondAsync`, unchanged but for that state; and the build carries the service's tile cache quota to the
        // write. The key, the encoder, the parts and their joining are what they were — a stale answer is bytes this
        // pipeline already wrote, under the key it already reads. Moved once more the same day when a stale tile's
        // `max-age` became its `Age` plus the minute and `WriteTileAsync` took the age from its caller: headers only.
        // <b>Moved again 2026-09-29 for ADR-099, and the version did not move.</b> The sprite route serves the sheet
        // `GeneratedSprites` builds — the uploaded sheet with the layers' picture markers packed in beneath it — and a
        // stored style is checked against the generated icons' names as well as the uploaded ones. A picture marker is
        // drawn by the style from the sprite, beside the tiles; the tile route, the key, the encoder and every byte of
        // a tile are what they were.
        // <b>Moved again 2026-10-16 for D-46 instance 19, and the version did not move.</b> The service document, its
        // styles and `resources/info` answer POST as well as GET; the tile, font and sprite routes are untouched.
        // <b>Moved again 2026-10-18, and the version did not move.</b> The service document names its portal item
        // (`serviceItemId`, ServiceItem) and its page links it; no tile byte, key or route changed.
        // <b>Moved again 2026-10-21 for ADR-213, and the version did not move.</b> A layer's geometry column and type
        // became nullable for tables, and the tile source and the style read them through `RequireGeometryColumn()` and
        // `RequireGeometryType()`, which answer the same names for every layer a tile draws; a table is never in a tile.
        // And `Tileable` answers false for a table, which only ever took a table out of tile lists it was never in.
        // <b>Moved again 2026-11-12, and the version did not move.</b> `VectorTileEndpoints` gained the root `tilemap`
        // route (Esri's quadtree of which tiles exist, `TilemapIndexAsync`) and `MayHold`, the box test the block tile map
        // already made, split out so both ask one rule. No tile, key, statement or encoder byte changed.
        // <b>Moved again 2026-11-16 for ADR-300, and the version did not move.</b> The tile statement leads with the
        // reader's `SET graticula.username` (ReaderSession), which returns no rows; and `Tileable` answers false for a
        // per-reader view, which only takes such a view out of tile lists. No tile, key or encoder byte changed.
        "53821dd710fa25efbfc828716312034a2bca253af47db55a3436281c0325329e";

    /// <summary>The generation that hash belongs to.</summary>
    private const int RecordedVersion = 5;

    private static string Root
    {
        get
        {
            DirectoryInfo? at = new(AppContext.BaseDirectory);

            while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src")))
            {
                at = at.Parent;
            }

            Assert.True(at is not null, "Could not find the repository root from the test assembly.");

            return at!.FullName;
        }
    }

    private static string HashOf(out List<string> missing)
    {
        StringBuilder all = new();
        missing = [];

        foreach (string file in Pipeline)
        {
            string path = Path.Combine(Root, file.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(path))
            {
                missing.Add(file);
                continue;
            }

            // Line endings normalised: this repository checks out CRLF on Windows and LF
            // in CI, and a hash that changed with the working copy would fail on one of
            // them for a reason that has nothing to do with tiles.
            all.Append(file).Append('\n')
               .Append(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal))
               .Append('\n');
        }

        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString())));
    }

    [Fact]
    public void The_pipeline_has_not_changed_without_its_generation_changing()
    {
        string actual = HashOf(out List<string> missing);

        Assert.True(
            missing.Count == 0,
            $"These files are in the pipeline list and not on disk: {string.Join(", ", missing)}. "
            + "A renamed or deleted file must leave the list, and whoever moves it is the person "
            + "who knows whether the bytes moved with it.");

        Assert.Equal(RecordedVersion, TilePipeline.Version);

        Assert.True(
            string.Equals(actual, RecordedHash, StringComparison.Ordinal),
            "The tiling pipeline's source has changed and `TilePipeline.Version` has not.\n\n"
            + $"  recorded: {RecordedHash}\n"
            + $"  now:      {actual}\n\n"
            + "If the change alters what bytes a tile is made of, raise `TilePipeline.Version` "
            + "and `RecordedVersion` together — every cached tile in every deployment becomes "
            + "unreachable, which is the intended effect and is why it is a decision rather than "
            + "a side effect of shipping (ADR-010 §8, D-155).\n\n"
            + "If it does not — a comment, a rename, a refusal message — leave the version alone "
            + "and update `RecordedHash` to the value above. Both answers are deliberate; what "
            + "this check exists to prevent is neither being given.");
    }

    [Fact]
    public void A_tile_path_carries_the_generation_that_built_it()
    {
        // <b>Under the layer id, not above it.</b> `FileSystemTileCache.Purge` matches
        // index keys by the layer id as a prefix and deletes `{root}/{layerId}` as a
        // directory, so a version segment in front would make every purge match nothing
        // and delete nothing — silently, which is how an unpublished layer's tiles would
        // survive and be served under a republished name.
        TileCacheKey key = new(
            new Guid("11111111-2222-3333-4444-555555555555"),
            "abcd1234",
            new TileAddress(5, 6, 7));

        string path = key.Path();

        Assert.StartsWith(
            "11111111222233334444555555555555/",
            path,
            StringComparison.Ordinal);

        Assert.Contains(
            $"/v{TilePipeline.Version.ToString(CultureInfo.InvariantCulture)}/",
            path,
            StringComparison.Ordinal);
    }
}
