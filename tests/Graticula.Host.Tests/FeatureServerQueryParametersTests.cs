using System;
using System.Collections.Generic;
using Graticula.Features;
using Graticula.Geometries;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// What the query endpoint accepts, and what it refuses.
/// </summary>
/// <remarks>
/// <para>
/// The refusals carry as much weight as the acceptances. ADR-008 §2's principle
/// is that we never degrade silently, and a parameter list is exactly where that
/// decays: ignoring one unknown parameter is a one-line change that turns a
/// wrong answer into the normal case.
/// </para>
/// <para>
/// <b>The acceptances now carry weight too.</b> The first version of this class
/// refused four parameters that every ArcGIS client sends, which made the
/// surface defensible on paper and unusable in practice.
/// </para>
/// </remarks>
public sealed class FeatureServerQueryParametersTests
{
    private const int Srid = 3857;

    private static readonly FieldDescription[] Fields =
    [
        new("objectid", FieldType.Integer, false, null),
        new("name", FieldType.Text, true, 255),
        new("height", FieldType.Double, true, null),
    ];

    private static QueryCollection Query(params (string Key, string Value)[] pairs)
    {
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> values = [];

        foreach ((string key, string value) in pairs)
        {
            values[key] = value;
        }

        return new QueryCollection(values);
    }

    private static FeatureQuery Parse(params (string Key, string Value)[] pairs)
    {
        Assert.True(
            FeatureServerQueryParameters.TryParse(
                Query(pairs), "objectid", Srid, Fields,
                out FeatureQuery? query, out _, out string? error),
            error);

        return query!;
    }

    private static string Refuse(params (string Key, string Value)[] pairs)
    {
        Assert.False(FeatureServerQueryParameters.TryParse(
            Query(pairs), "objectid", Srid, Fields, out _, out _, out string? error));

        Assert.False(string.IsNullOrWhiteSpace(error), "A refusal must say why.");
        return error!;
    }

    /// <summary>A field is the same field however the client writes it: ArcGIS Pro asks a utility network for <c>Status</c>.</summary>
    [Fact]
    public void A_field_is_found_whatever_its_case_and_answered_by_its_own_name()
    {
        FeatureQuery query = Parse(("where", "1=1"), ("outFields", "OBJECTID,Name,HEIGHT,name"), ("orderByFields", "Name DESC,ObjectId"));

        Assert.Equal(["objectid", "name", "height"], query.Fields);
        Assert.Equal([new SortKey("name", true), new SortKey("objectid", false)], query.OrderBy);
        Assert.Equal(["name"], Parse(("where", "1=1"), ("outFields", "NAME"), ("returnDistinctValues", "true"), ("returnGeometry", "false")).Fields);
    }

    /// <summary>ArcGIS Pro orders parcels by <c>UPPER(name)</c>.</summary>
    [Fact]
    public void Text_may_be_ordered_without_its_case_and_nothing_else_may()
    {
        SortKey[] keys = [.. Parse(("where", "1=1"), ("orderByFields", "UPPER(Name) DESC, lower(name)")).OrderBy];
        Assert.Equal([new SortKey("name", true, TextFold.Upper), new SortKey("name", false, TextFold.Lower)], keys);
        Assert.Equal("upper(\"name\")", keys[0].Over("\"name\""));

        foreach (string other in new[] { "UPPER(height)", "UPPER(nope)", "UPPER(name) x", "TRIM(name)", "UPPER(name", "UPPER(LOWER(name))", "UPPER(name);--" })
        {
            _ = Refuse(("where", "1=1"), ("orderByFields", other));
        }
    }

    [Theory]
    [InlineData("kod", "kod")]
    [InlineData("Kod", "Kod")]
    [InlineData("KOD", null)]
    [InlineData("AD", "ad")]
    [InlineData("yok", null)]
    public void Two_columns_that_differ_only_in_case_are_told_apart(string asked, string? found) =>
        Assert.Equal(found, FeatureServerQueryParameters.Named(["kod", "Kod", "ad"], asked));

    // ---------- refusals ----------

    [Theory]
    [InlineData("fullText")]
    [InlineData("uniqueIds")]
    [InlineData("returnUniqueIdsOnly")]
    public void A_parameter_that_changes_the_answer_is_refused_rather_than_ignored(string parameter)
    {
        // <b>What is left, and each is absent for a reason that is not
        // effort.</b> outStatistics, returnIdsOnly and objectIds were all on this
        // list until 2026-08-15 and are now implemented; these four need something
        // the product does not have — a tsvector index, a version tree. (`time` was
        // here as "a time-aware layer" until 2026-10-17: a layer without a time field
        // now ignores it, as ArcGIS does — TimeQueryTests, V-84.) **havingClause was also called implemented and was not:**
        // it was accepted and appended to the SQL statement unparsed, so it is
        // refused again as of 2026-08-16 (D-41) and returns when it is parsed
        // (Q-109). Its refusal is asserted separately below, because the message
        // has to explain the absence rather than name a missing feature.
        Assert.Contains(parameter, Refuse((parameter, "anything")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_", "1729000000000")]
    [InlineData("dojo.preventCache", "1729000000000")]
    [InlineData("lang", "tr")]
    [InlineData("locale", "tr-TR")]
    [InlineData("text", "")]
    [InlineData("fullText", "")]
    [InlineData("uniqueIds", "")]
    [InlineData("returnUniqueIdsOnly", "false")]
    [InlineData("applyVCSProjection", "false")]
    [InlineData("timeRelation", "esriTimeRelationOverlaps")]
    [InlineData("outTimeReference", "")]
    [InlineData("Where", "1=1")]
    [InlineData("OUTFIELDS", "*")]
    public void What_ArcGIS_ignores_or_sends_at_its_default_is_answered(string parameter, string value)
    {
        // <b>The ArcGIS veteran's second review, N3 (2026-10-21).</b> Each was a 400 here and an answer on Esri's
        // sampleserver6: a cache-buster from JS 3.x or jQuery, a default written out, a name in another case.
        Parse((parameter, value));
    }

    [Theory]
    [InlineData("text", "Ankara")]
    [InlineData("returnUniqueIdsOnly", "true")]
    [InlineData("timeRelation", "esriTimeRelationAfterStartOverlapsEnd")]
    public void A_value_that_would_change_the_answer_is_still_refused(string parameter, string value)
    {
        Assert.Contains(parameter, Refuse((parameter, value)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_having_clause_is_parsed_and_a_subquery_in_one_is_refused()
    {
        // <b>D-41's regression test at the boundary, kept now the clause is parsed (Q-109).</b> The clause reached
        // `PostGisFeatureSource` and was appended to the statement with no parsing at all, on a surface a public layer
        // exposes anonymously. The payload below is the harmless shape of the problem: an aggregate predicate followed
        // by a subquery, which the old path would have run and the having grammar refuses.
        const string Statistics = """[{"statisticType":"count","onStatisticField":"objectid","outStatisticFieldName":"n"}]""";
        string error = Refuse(
            ("outStatistics", Statistics),
            ("havingClause", "count(objectid) > 0 and (select count(*) from pg_authid) > 0"));

        Assert.Contains("having clause", error, StringComparison.OrdinalIgnoreCase);

        // Refused on its own too, without outStatistics: there is no grouped statement for it to filter.
        Assert.Contains("havingClause", Refuse(("havingClause", "count(objectid) > 0")), StringComparison.Ordinal);

        // And a clause that is an aggregate predicate is read, bound and carried.
        FeatureQuery read = Parse(("outStatistics", Statistics), ("havingClause", "COUNT(objectid) > 0"));
        Assert.Contains("count(", read.Having!.Value.Sql, StringComparison.Ordinal);
        Assert.Single(read.Having.Value.Parameters);
    }

    /// <summary>
    /// <c>returnTrueCurves</c> is accepted either way, because no answer here can hold a curve.
    /// </summary>
    /// <remarks>
    /// It was accepted only when false until 2026-11-08, and ArcGIS Field Maps sends true on the query that fills a
    /// map's task list: the list read "Assigned to me (0)". A curve geometry is refused on read (ADR-005 §3.3c), so true
    /// asks for nothing the answer does not already give.
    /// </remarks>
    [Fact]
    public void ReturnTrueCurves_is_accepted_either_way()
    {
        Parse(("returnTrueCurves", "false"));
        Parse(("returnTrueCurves", "true"));
        Parse(("returnTrueCurves", "TRUE"));
    }

    /// <summary>
    /// <c>returnZ</c> and <c>returnM</c> ask for the ordinates the model can carry now — ADR-077, step 3.
    /// </summary>
    [Fact]
    public void ReturnZ_and_returnM_are_carried_to_the_source()
    {
        Assert.Equal(GeometryOrdinates.None, Parse(("returnZ", "false"), ("returnM", "false")).KeepOrdinates);
        Assert.Equal(GeometryOrdinates.Z, Parse(("returnZ", "true")).KeepOrdinates);
        Assert.Equal(GeometryOrdinates.Z | GeometryOrdinates.M, Parse(("returnZ", "true"), ("returnM", "true")).KeepOrdinates);

        // Z survives simplifying and rounding in PostGIS, so they combine.
        Assert.Equal(GeometryOrdinates.Z, Parse(("returnZ", "true"), ("maxAllowableOffset", "10")).KeepOrdinates);
    }

    /// <summary>
    /// A measure through a generalization is refused, because PostGIS drops it there in silence.
    /// </summary>
    /// <remarks>
    /// Measured 2026-09-16 on PostGIS 3.4.3 / GEOS 3.11.1: ST_SimplifyPreserveTopology and ST_ReducePrecision
    /// keep Z and return no M.
    /// </remarks>
    [Theory]
    [InlineData("maxAllowableOffset", "10")]
    [InlineData("geometryPrecision", "2")]
    public void ReturnM_with_a_generalization_is_refused(string name, string value)
    {
        Assert.Contains(
            "discards its measures",
            Refuse(("returnM", "true"), (name, value)),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A format this server does not produce is refused, not answered as JSON.
    /// </summary>
    /// <remarks>
    /// Written 2026-09-15: <c>f=geojson</c> and <c>f=pbf</c> came back as Esri JSON, which a caller
    /// that asked for either parses as the wrong document. Both are produced now (ADR-073, V-55).
    /// </remarks>
    [Theory]
    [InlineData("kmz")]
    [InlineData("csv")]
    public void A_format_that_is_not_produced_is_refused(string format)
    {
        Assert.Contains($"'f={format}' is not produced", Refuse(("f", format)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("pjson")]
    [InlineData("JSON")]
    [InlineData("pbf")]
    [InlineData("geojson")]
    public void The_formats_that_are_produced_are_accepted(string format)
    {
        Parse(("f", format));
    }

    [Fact]
    public void A_format_sent_twice_is_read_value_by_value()
    {
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> values = new()
        {
            ["f"] = new Microsoft.Extensions.Primitives.StringValues(["json", "json"]),
        };

        Assert.True(
            FeatureServerQueryParameters.TryParse(
                new QueryCollection(values), "objectid", Srid, Fields, out _, out _, out string? error),
            error);
    }

    [Fact]
    public void A_refusal_says_what_is_missing_rather_than_that_it_is_unsupported()
    {
        // "Not supported" sends somebody to file an issue. Naming the thing that
        // is absent answers the question in the message.
        Assert.Contains(
            "tsvector", Refuse(("fullText", "x")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_real_where_clause_is_parsed_rather_than_refused()
    {
        // <b>Refused with "ADR-008's query AST does not exist yet" until
        // 2026-08-15.</b> It exists now — WhereClause — and it is what makes the
        // most-used parameter of the query API usable without handing user text
        // to the database.
        FeatureQuery query = Parse(("where", "name = 'x'"));

        Assert.NotNull(query.Where);
        Assert.Equal("\"name\" = @w0", query.Where!.Value.Sql);
        Assert.Equal("x", Assert.Single(query.Where.Value.Parameters));
    }

    [Fact]
    public void A_where_clause_that_is_not_in_the_grammar_is_still_refused()
    {
        // The parser is the boundary, and the boundary has to hold: anything it
        // cannot rebuild is refused rather than forwarded.
        Assert.Contains(
            "could not be parsed",
            Refuse(("where", "1=1; drop table x")),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("esriSpatialRelIntersects")]
    [InlineData("esriSpatialRelContains")]
    [InlineData("esriSpatialRelCrosses")]
    [InlineData("esriSpatialRelEnvelopeIntersects")]
    [InlineData("esriSpatialRelIndexIntersects")]
    [InlineData("esriSpatialRelOverlaps")]
    [InlineData("esriSpatialRelTouches")]
    [InlineData("esriSpatialRelWithin")]
    public void Every_spatial_relationship_but_relate_is_understood(string relation)
    {
        // All nine are implemented; relate is the one that also needs a pattern
        // and has its own test.
        Parse(("geometry", "0,0,1,1"), ("spatialRel", relation));
    }

    /// <summary>
    /// ArcGIS reads a relation with the query geometry first, and the providers with the feature first — V-68.
    /// </summary>
    [Theory]
    [InlineData("esriSpatialRelContains", SpatialRelation.Within)]
    [InlineData("esriSpatialRelWithin", SpatialRelation.Contains)]
    [InlineData("esriSpatialRelIntersects", SpatialRelation.Intersects)]
    [InlineData("esriSpatialRelTouches", SpatialRelation.Touches)]
    public void Contains_and_within_are_read_from_the_query_geometrys_side(string arcgis, SpatialRelation provider)
    {
        FeatureQuery query = Parse(
            ("geometry", "{\"rings\":[[[0,0],[0,1],[1,1],[1,0],[0,0]]]}"),
            ("geometryType", "esriGeometryPolygon"),
            ("spatialRel", arcgis));

        Assert.Equal(provider, query.Spatial!.Relation);
    }

    [Theory]
    [InlineData("T********", "T********")]
    [InlineData("T*****FF*", "T*F**F***")]
    [InlineData("012TF*012", "0T01F12*2")]
    public void A_relation_pattern_is_transposed_to_the_features_side(string arcgis, string provider)
    {
        FeatureQuery query = Parse(
            ("geometry", "0,0,1,1"),
            ("spatialRel", "esriSpatialRelRelation"),
            ("relationParam", arcgis));

        Assert.Equal(provider, query.Spatial!.RelatePattern);
    }

    /// <summary>
    /// A grouped statistic may be ordered by its own output name — V-71, the fourth ArcGIS review.
    /// </summary>
    [Fact]
    public void A_statistic_is_ordered_by_its_output_name()
    {
        FeatureQuery query = Parse(
            ("outStatistics", """[{"statisticType":"count","onStatisticField":"objectid","outStatisticFieldName":"value"}]"""),
            ("groupByFieldsForStatistics", "name"),
            ("orderByFields", "value DESC"));

        Graticula.Features.SortKey key = Assert.Single(query.OrderBy);
        Assert.Equal("value", key.Field);
        Assert.True(key.Descending);

        // Not without the statistic that names it: an unknown name is still refused.
        Assert.Contains("Cannot order by 'value'", Refuse(("orderByFields", "value DESC")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_invented_spatial_relationship_is_refused()
    {
        Assert.Contains(
            "nine",
            Refuse(("geometry", "0,0,1,1"), ("spatialRel", "esriSpatialRelSortOfNear")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Relate_needs_a_pattern_and_a_pattern_needs_relate()
    {
        // Each without the other is a request that cannot be honoured as
        // written, and accepting either would let a caller believe a relation
        // was applied that was not.
        Assert.Contains(
            "relationParam",
            Refuse(("geometry", "0,0,1,1"), ("spatialRel", "esriSpatialRelRelation")),
            StringComparison.Ordinal);

        Assert.Contains(
            "esriSpatialRelRelation",
            Refuse(("geometry", "0,0,1,1"), ("relationParam", "T********")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_relate_pattern_must_be_nine_characters_of_the_right_alphabet()
    {
        Assert.Contains(
            "nine characters",
            Refuse(
                ("geometry", "0,0,1,1"),
                ("spatialRel", "esriSpatialRelRelation"),
                ("relationParam", "nonsense")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Esri_spells_web_mercator_102100_and_that_is_the_same_system()
    {
        // Not a typo for 3857 — it is Esri's own code for Web Mercator Auxiliary
        // Sphere, and every ArcGIS client sends it. Comparing the numbers alone
        // refused the SDK on every request against a 3857 layer, which is
        // exactly what happened the first time one was pointed at this.
        Parse(("outSR", "102100"));
        Parse(("outSR", "102113"));
    }

    [Fact]
    public void An_order_by_is_parsed_with_its_direction()
    {
        Assert.Equal(
            [new Graticula.Features.SortKey("name", false), new Graticula.Features.SortKey("height", true)],
            Parse(("orderByFields", "name, height DESC")).OrderBy);
    }

    [Fact]
    public void Ordering_by_a_column_that_does_not_exist_is_refused()
    {
        // The one place a client-supplied identifier reaches an ORDER BY, and an
        // identifier cannot be a parameter — so the whitelist is the safety.
        Assert.Contains("not a field", Refuse(("orderByFields", "nope")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_parameter_is_refused_rather_than_passing_in_silence()
    {
        // The hole this closes: anything absent from the refused list used to
        // pass unnoticed, so returnCentroid was accepted and ignored without
        // anybody deciding it should be.
        string error = Refuse(("somethingNew", "1"));

        Assert.Contains("somethingNew", error, StringComparison.Ordinal);
        Assert.Contains("refused rather than ignored", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_polygon_filter_is_read_from_ArcGIS_geometry_JSON()
    {
        // Only an envelope was accepted until 2026-08-15, on the grounds that a
        // bounding box is what the index answers. The index still answers the
        // box; the predicate that follows it is what the geometry engine does,
        // and PostGIS has had one all along.
        FeatureQuery query = Parse(
            ("geometry", "{\"rings\":[[[0,0],[0,1],[1,1],[1,0],[0,0]]]}"),
            ("geometryType", "esriGeometryPolygon"),
            ("spatialRel", "esriSpatialRelWithin"));

        // ArcGIS's Within is the query geometry within the feature, which is the feature containing it — V-68.
        Assert.NotNull(query.Spatial);
        Assert.Equal(SpatialRelation.Contains, query.Spatial!.Relation);
    }

    [Fact]
    public void A_point_filter_is_read_from_the_short_syntax()
    {
        FeatureQuery query = Parse(
            ("geometry", "10,20"),
            ("geometryType", "esriGeometryPoint"),
            ("distance", "5"));

        Assert.NotNull(query.Spatial);
        Assert.Equal(5, query.Spatial!.Distance);
    }

    /// <summary>
    /// A distance is accepted on a layer stored in degrees, in metres, for its provider to measure
    /// on the ellipsoid.
    /// </summary>
    /// <remarks>
    /// Written 2026-09-15: it was refused on 4326, which on the showcase refused a *near me* query
    /// against most layers.
    /// </remarks>
    [Fact]
    public void A_distance_on_a_geographic_layer_is_accepted_in_metres()
    {
        Assert.True(
            FeatureServerQueryParameters.TryParse(
                Query(("geometry", "29,41"), ("geometryType", "esriGeometryPoint"), ("inSR", "4326"),
                    ("distance", "10"), ("units", "esriSRUnit_Kilometer")),
                "objectid", 4326, Fields,
                out FeatureQuery? query, out _, out string? error),
            error);

        Assert.Equal(10_000, query!.Spatial!.Distance);
    }

    [Fact]
    public void The_short_syntax_is_only_defined_for_envelopes_and_points()
    {
        // Four numbers and geometryType=polygon is a client mistake worth naming
        // rather than guessing at.
        Assert.Contains(
            "must be ArcGIS geometry JSON",
            Refuse(("geometry", "0,0,1,1"), ("geometryType", "esriGeometryPolygon")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_envelope_carrying_its_own_reference_is_transformed_not_refused()
    {
        // <b>This is the request an ArcGIS JS FeatureLayer actually makes.</b> The
        // SDK puts the reference inside the geometry, so refusing it — which this
        // did until 2026-08-16 — meant no ArcGIS JS map in Web Mercator could draw
        // a layer stored in anything else, whoever wrote the client. Ignoring it
        // would be worse than either: a box stated in one system and compared in
        // another returns the wrong features rather than none.
        FeatureQuery query = Parse(("geometry", "{\"xmin\":1,\"ymin\":2,\"xmax\":3,\"ymax\":4,"
            + "\"spatialReference\":{\"wkid\":4326}}"));

        Assert.Equal(4326, query.FilterSrid);
        Assert.NotNull(query.BoundingBox);
    }

    /// <summary>
    /// An envelope filter is read for every relation ArcGIS allows with one — [D-265](../../docs/architecture-debt.md).
    /// </summary>
    /// <remarks>
    /// <b>Measured on the showcase 2026-09-13 and refused.</b> `esriSpatialRelEnvelopeIntersects` is the cheapest
    /// spatial question a client can ask, and with a JSON envelope it fell through to the feature-geometry reader,
    /// which answered *the geometry has none of 'rings', 'paths', 'points' or 'x'* — a sentence about a request
    /// nobody made.
    /// </remarks>
    [Theory]
    [InlineData("esriSpatialRelEnvelopeIntersects")]
    [InlineData("esriSpatialRelIndexIntersects")]
    public void An_envelope_with_the_index_relations_is_the_bounding_box(string relation)
    {
        foreach (string geometry in (string[])["1,2,3,4", "{\"xmin\":1,\"ymin\":2,\"xmax\":3,\"ymax\":4}"])
        {
            FeatureQuery query = Parse(
                ("geometry", geometry), ("geometryType", "esriGeometryEnvelope"), ("spatialRel", relation));

            Assert.Null(query.Spatial);
            Assert.Equal(new Envelope(1, 2, 3, 4), query.BoundingBox);
        }
    }

    /// <summary>And with a relation that is not a rectangle test, the envelope becomes its rectangle.</summary>
    [Fact]
    public void An_envelope_with_another_relation_becomes_the_rectangle_it_describes()
    {
        FeatureQuery query = Parse(
            ("geometry", "{\"xmin\":1,\"ymin\":2,\"xmax\":3,\"ymax\":4}"),
            ("geometryType", "esriGeometryEnvelope"),
            ("spatialRel", "esriSpatialRelContains"));

        Assert.Equal(SpatialRelation.Within, query.Spatial!.Relation);
        Polygon rectangle = Assert.IsType<Polygon>(query.Spatial.Geometry);
        Assert.Equal(5, rectangle.Shell.Coordinates.Count);
        Assert.Null(query.BoundingBox);
    }

    [Fact]
    public void The_geometrys_own_reference_wins_over_inSR()
    {
        // ArcGIS's rule: inSR exists for geometry that does not declare a
        // reference. When both are present and disagree, the geometry is the one
        // carrying the coordinates.
        Assert.Equal(
            4326,
            Parse(
                ("geometry", "{\"xmin\":1,\"ymin\":2,\"xmax\":3,\"ymax\":4,"
                    + "\"spatialReference\":{\"wkid\":4326}}"),
                ("inSR", "102100")).FilterSrid);
    }

    [Fact]
    public void An_outSR_is_carried_into_the_query_for_the_database_to_apply()
    {
        // Refused until 2026-08-15 on the grounds that this server does not
        // reproject. It does now, in the database, on the way out — and the
        // response reports the reference the geometry is actually in, which is
        // the half that matters.
        Assert.Equal(4326, Parse(("outSR", "4326")).OutSrid);
    }

    [Fact]
    public void An_outSR_that_matches_the_layer_costs_nothing()
    {
        // Transforming into the reference the data is already in changes no
        // coordinate and costs a function call per row.
        Assert.Null(Parse(("outSR", Srid.ToString(System.Globalization.CultureInfo.InvariantCulture))).OutSrid);
    }

    [Fact]
    public void An_inSR_that_needs_reprojection_is_carried_for_the_database_to_apply()
    {
        // <b>Refused until 2026-08-16, and the reasoning behind the refusal was
        // right while the conclusion was wrong.</b> Comparing a filter in one
        // reference against data in another yields zero features and no error —
        // the defect that made every 4326 tile silently empty. So something must
        // transform. Declining the request makes the caller do it, and the caller
        // is usually an ArcGIS client that cannot: its view is Web Mercator and
        // the layer may be registered data belonging to somebody else, which we
        // are not entitled to reproject. The filter now carries its reference and
        // ST_Transform brings it to the layer's, symmetric with outSR.
        Assert.Equal(4326, Parse(("geometry", "0,0,1,1"), ("inSR", "4326")).FilterSrid);
    }

    [Fact]
    public void An_inSR_that_matches_the_layer_carries_nothing()
    {
        // Same shape as outSR: transforming into the reference the filter is
        // already in is a function call per query answering nothing.
        Assert.Null(
            Parse(
                ("geometry", "0,0,1,1"),
                ("inSR", Srid.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .FilterSrid);
    }

    [Fact]
    public void A_field_that_does_not_exist_is_refused_rather_than_dropped()
    {
        Assert.Contains("not a field", Refuse(("outFields", "nosuch")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("many")]
    public void A_record_count_that_is_not_a_positive_integer_is_refused(string value) =>
        Refuse(("resultRecordCount", value));

    [Fact]
    public void A_negative_offset_is_refused() => Refuse(("resultOffset", "-1"));

    [Fact]
    public void A_geometry_that_is_not_a_shape_at_all_is_refused_with_the_reason()
    {
        // An empty ring list is not a polygon; the reader says so rather than
        // producing a geometry with nothing in it.
        Refuse(("geometry", "{\"rings\":[]}"), ("geometryType", "esriGeometryPolygon"));
    }

    // ---------- what every ArcGIS client sends ----------

    [Fact]
    public void The_always_true_predicate_is_accepted_in_the_spellings_clients_use()
    {
        // Refusing this refuses every ArcGIS client for no safety gained.
        foreach (string where in (string[])["1=1", "1 = 1", "", "0=0"])
        {
            Assert.Null(Parse(("where", where)).Where);
        }
    }

    /// <summary>
    /// The idiom's joined form — <c>(1=1) AND (…)</c> — is the filter after it, and nothing else — V-45.
    /// </summary>
    /// <remarks>
    /// <b>Measured on the showcase 2026-09-23</b>: <c>1=1</c> answered and <c>(1=1)</c>, <c>1=1 AND il='Ankara'</c>
    /// and <c>il='Ankara' AND 1=1</c> were all refused with <em>'1' is not a field of this layer</em>. That joined
    /// form is what a client writes when it combines a definition expression with a user's filter.
    /// </remarks>
    [Theory]
    [InlineData("(1=1) AND (name = 'x')")]
    [InlineData("1=1 AND name = 'x'")]
    [InlineData("name = 'x' AND 1=1")]
    [InlineData("name = 'x' and (1 = 1)")]
    [InlineData("(1=1) AND name = 'x' AND 1=1")]
    public void A_constant_conjunct_is_taken_off_and_the_rest_is_the_filter(string where)
    {
        ParsedWhere parsed = Parse(("where", where)).Where!.Value;

        Assert.Contains("\"name\" = @w0", parsed.Sql, StringComparison.Ordinal);
        Assert.Equal("x", Assert.Single(parsed.Parameters));
    }

    [Theory]
    [InlineData("(1=1)", false)]
    [InlineData("(1=0)", true)]
    [InlineData("1=0 AND name = 'x'", true)]
    public void A_constant_alone_or_a_false_one_decides_the_answer(string where, bool nothing)
    {
        ParsedWhere? parsed = Parse(("where", where)).Where;

        if (nothing)
        {
            Assert.Equal("false", parsed!.Value.Sql);
        }
        else
        {
            Assert.Null(parsed);
        }
    }

    /// <summary>
    /// A constant beside an OR is not the clause's partner, so it is not taken off — V-65.
    /// </summary>
    /// <remarks>
    /// <b>Measured on the showcase 2026-09-23, after V-45 shipped</b>: <c>kod='TR-06' OR kod='TR-34' AND 1=0</c>
    /// answered 0 where 248 was right, because the trailing <c>AND 1=0</c> was read as the whole clause's and
    /// decided that nothing matched. AND binds tighter than OR; the constant belongs to the last term. A wrong
    /// answer with a 200 is worse than the refusal it replaced, so these go back to the grammar, which refuses
    /// them with a sentence.
    /// </remarks>
    [Theory]
    [InlineData("name = 'x' OR name = 'y' AND 1=0")]
    [InlineData("1=0 AND name = 'x' OR name = 'y'")]
    [InlineData("name = 'x' or name = 'y' AND 1=1")]
    [InlineData("(1=1) OR name = 'x'")]
    public void A_constant_beside_an_or_is_not_taken_off(string where)
    {
        Assert.Contains("'1'", Refuse(("where", where)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(name = 'x' OR name = 'y') AND 1=1")]
    [InlineData("1=1 AND (name = 'x' OR name = 'y')")]
    public void An_or_inside_parentheses_leaves_the_constant_the_clauses(string where)
    {
        ParsedWhere parsed = Parse(("where", where)).Where!.Value;

        Assert.Equal(2, parsed.Parameters.Count);
    }

    [Theory]
    [InlineData("name = 'x OR y' AND 1=1", false)]
    [InlineData("ORIGIN = 'x' AND 1=1", false)]
    [InlineData("color = 'x' AND 1=1", false)]
    [InlineData("a = 1 OR b = 2", true)]
    [InlineData("(a = 1 OR b = 2)", false)]
    public void An_or_is_found_only_at_the_top_level_and_as_a_word(string clause, bool found)
    {
        Assert.Equal(found, FeatureServerQueryParameters.HasTopLevelOr(clause));
    }

    /// <summary>
    /// A constant inside a quoted value is the value, not a conjunct: the anchors keep the shape from reaching
    /// into a string.
    /// </summary>
    [Fact]
    public void A_constant_inside_a_string_is_left_alone()
    {
        ParsedWhere parsed = Parse(("where", "name = 'x AND 1=1'")).Where!.Value;

        Assert.Equal("x AND 1=1", Assert.Single(parsed.Parameters));
    }

    /// <summary>
    /// The other half of the same idiom: two literals that do not match.
    /// </summary>
    /// <remarks>
    /// <b><c>where=1=0</c> answered 400 until 2026-08-18, and it is how a client asks for
    /// a layer's schema without its rows.</b> Only the literal <c>1=1</c> was recognised,
    /// so its opposite fell through to the grammar and was refused with <em>'1' is not a
    /// field of this layer</em> — a true sentence about a request that was not asking for a
    /// field. Esri's own documentation uses this form, and it is the cheapest metadata
    /// request there is. Measured against the running server before the fix: <c>1=1</c>
    /// returned twelve features and <c>1=0</c>, <c>1=2</c> and
    /// <c>1=0&amp;returnCountOnly=true</c> were all refused.
    /// </remarks>
    [Fact]
    public void The_always_false_predicate_is_a_predicate_rather_than_a_refusal()
    {
        foreach (string where in (string[])["1=0", "1 = 0", "1=2", "0=1"])
        {
            ParsedWhere? parsed = Parse(("where", where)).Where;

            // Not null: null means *no filter*, which would return every row — the exact
            // opposite of what was asked, and a far worse answer than the 400 it replaces.
            Assert.NotNull(parsed);
            Assert.Equal("false", parsed!.Value.Sql);
            Assert.Empty(parsed.Value.Parameters);
        }
    }

    /// <summary>
    /// And the grammar stays closed to everything that is not that idiom.
    /// </summary>
    /// <remarks>
    /// <b>The pair, and it is the one that matters.</b> Recognising a shape before the
    /// grammar sees it is exactly how a parser gets widened by accident: the reason the
    /// grammar has no rule for comparing two literals is that it is the shape every
    /// injection attempt starts with. So this pins the boundary — one <c>=</c>, an integer
    /// either side, nothing else — rather than trusting the implementation to be narrow.
    /// </remarks>
    [Theory]
    [InlineData("1<2")]
    [InlineData("1<>2")]
    [InlineData("'a'='a'")]
    [InlineData("1=1 or 1=1")]
    [InlineData("1=1--")]
    [InlineData("1=1; drop table x")]
    [InlineData("1=1=1")]
    [InlineData("1=1.0")]
    [InlineData("=1")]
    [InlineData("1=")]
    public void Only_two_integers_compared_with_equals_are_answered_without_the_grammar(
        string where) =>
        Refuse(("where", where));

    [Fact]
    public void outFields_star_expands_to_every_column()
    {
        // Refused until the catalogue could describe columns. The stated reason
        // expired when DescribeAsync arrived, and a refusal whose reason has
        // expired is just an obstacle.
        FeatureQuery query = Parse(("outFields", "*"));

        Assert.Contains("name", query.Fields);
        Assert.Contains("height", query.Fields);
        Assert.Contains("objectid", query.Fields);
    }

    [Fact]
    public void The_object_id_is_requested_even_when_outFields_omits_it()
    {
        // A response whose objectIdFieldName names a field the features do not
        // carry is one a client cannot page or select against.
        Assert.Contains("objectid", Parse(("outFields", "name")).Fields);
    }

    [Fact]
    public void The_object_id_is_not_requested_twice_when_outFields_names_it()
    {
        Assert.Equal(["objectid", "name"], Parse(("outFields", "objectid,name")).Fields);
    }

    [Fact]
    public void An_offset_is_carried_through_for_paging()
    {
        Assert.Equal(250, Parse(("resultOffset", "250")).Offset);
    }

    [Fact]
    public void returnGeometry_false_is_honoured_and_the_default_is_true()
    {
        Assert.False(Parse(("returnGeometry", "false")).IncludeGeometry);
        Assert.True(Parse(("outFields", "name")).IncludeGeometry);
    }

    [Fact]
    public void The_response_shape_is_reported_separately_from_the_query()
    {
        // <b>An enum, not a boolean, since 2026-08-15.</b> Four parameters each
        // replace the response with something different, and they are mutually
        // exclusive — so the parser reports which one rather than a flag per
        // parameter that could be set in combinations with no meaning.
        Assert.Equal(QueryShape.Count, Shape(("returnCountOnly", "true")));
        Assert.Equal(QueryShape.Ids, Shape(("returnIdsOnly", "true")));
        Assert.Equal(QueryShape.Extent, Shape(("returnExtentOnly", "true")));
        Assert.Equal(QueryShape.Features, Shape(("outFields", "*")));

        Assert.Equal(
            QueryShape.Statistics,
            Shape(("outStatistics",
                "[{\"statisticType\":\"count\",\"onStatisticField\":\"objectid\"}]")));
    }

    [Fact]
    public void A_count_supersedes_ids_because_the_specification_says_so()
    {
        // What the ArcGIS Maps SDK sends when it opens a point layer; refusing it drew nothing.
        Assert.Equal(QueryShape.Count, Shape(("returnIdsOnly", "true"), ("returnCountOnly", "true")));
    }

    [Fact]
    public void A_count_with_an_extent_is_answered_with_both()
    {
        Assert.Equal(QueryShape.Extent, Shape(("returnCountOnly", "true"), ("returnExtentOnly", "true")));
        Assert.Equal(
            QueryShape.Extent,
            Shape(("returnCountOnly", "true"), ("returnIdsOnly", "true"), ("returnExtentOnly", "true")));
    }

    [Theory]
    [InlineData("returnIdsOnly", "returnExtentOnly")]
    [InlineData("returnExtentOnly", "outStatistics")]
    public void Shapes_the_specification_does_not_rank_are_still_refused(string first, string second)
    {
        // Guessing a precedence means answering one question and silently dropping the other.
        static (string, string) Pair(string name) => name == "outStatistics"
            ? (name, "[{\"statisticType\":\"count\",\"onStatisticField\":\"objectid\"}]")
            : (name, "true");

        Assert.False(FeatureServerQueryParameters.TryParse(
            Query(Pair(first), Pair(second)),
            "objectid", Srid, Fields, out _, out _, out string? error));

        Assert.Contains("Ask for one", error!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, "Count")]
    [InlineData(false, true, "Ids")]
    [InlineData(true, true, "Count")]
    public void Statistics_give_way_to_a_count_or_ids_as_ArcGIS_Servers_do(bool count, bool ids, string expected)
    {
        // ArcGIS Dashboards' count of a chart's groups (observed 2026-12-26), which a production ArcGIS Server
        // answered with the count of distinct values, dropping the statistics, the grouping and their order.
        List<(string, string)> asked =
        [
            ("outStatistics", "[{\"statisticType\":\"count\",\"onStatisticField\":\"objectid\",\"outStatisticFieldName\":\"COUNT_OBJECTID\"}]"),
            ("groupByFieldsForStatistics", "name"),
            ("orderByFields", "COUNT_OBJECTID DESC"),
            ("outFields", "name"),
            ("returnDistinctValues", "true"),
            ("returnGeometry", "false"),
        ];
        if (count) { asked.Add(("returnCountOnly", "true")); }
        if (ids) { asked.Add(("returnIdsOnly", "true")); }

        Assert.True(FeatureServerQueryParameters.TryParse(
            Query([.. asked]), "objectid", Srid, Fields, out FeatureQuery? query, out QueryShape shape, out string? error), error);

        Assert.Equal(expected, shape.ToString());
        Assert.Empty(query!.Statistics);
        Assert.Empty(query.GroupBy);
        Assert.Empty(query.OrderBy);
        Assert.True(query.Distinct);
    }

    private static QueryShape Shape(params (string Key, string Value)[] parameters)
    {
        Assert.True(
            FeatureServerQueryParameters.TryParse(
                Query(parameters), "objectid", Srid, Fields, out _, out QueryShape shape,
                out string? error),
            error);

        return shape;
    }

    [Fact]
    public void An_envelope_is_parsed_in_both_the_forms_clients_send()
    {
        // Comma-separated from a hand-built URL, JSON from the ArcGIS SDKs.
        // Supporting one is a compatibility surface that works for half of them.
        foreach (string geometry in (string[])
            ["1,2,3,4", "{\"xmin\":1,\"ymin\":2,\"xmax\":3,\"ymax\":4}"])
        {
            Envelope box = Parse(("geometry", geometry)).BoundingBox!.Value;

            Assert.Equal(1, box.MinX);
            Assert.Equal(2, box.MinY);
            Assert.Equal(3, box.MaxX);
            Assert.Equal(4, box.MaxY);
        }
    }

    [Fact]
    public void A_matching_outSR_is_accepted()
    {
        Parse(("outSR", Srid.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// A request for more than the page size gets the page size, clamped rather than refused.
    /// </summary>
    /// <remarks>
    /// <b>The page size, not the deployment's ceiling, since V-70 (ADR-084).</b> This asserted the ceiling
    /// while a query naming no number got a thousand — the two numbers a document could not both give. The
    /// page size is one number now, ArcGIS's <c>maxRecordCount</c>, and it bounds both.
    /// </remarks>
    [Fact]
    public void A_request_for_more_than_the_page_size_is_clamped_rather_than_refused()
    {
        Assert.Equal(
            FeatureServerQueryParameters.DefaultRecordCount,
            Parse(("resultRecordCount", "999999999")).Limit);
    }

    [Fact]
    public void ReturnCentroid_is_read_where_the_layer_answers_it_and_accepted_where_it_does_not()
    {
        // Ignored until the ArcGIS gap review of 2026-10-17; refusing it broke every polygon layer in the Maps SDK.
        Assert.True(FeatureServerQueryParameters.TryParse(
            Query(("returnCentroid", "true")), "objectid", Srid, Fields, out FeatureQuery? read, out _, out string? error,
            centroids: true), error);
        Assert.True(read!.ReturnCentroid);

        Assert.True(FeatureServerQueryParameters.TryParse(
            Query(("returnCentroid", "true")), "objectid", Srid, Fields, out FeatureQuery? plain, out _, out error), error);
        Assert.False(plain!.ReturnCentroid);
    }

    // ---------- the ignored set ----------

    [Theory]
    [InlineData("quantizationParameters")]
    [InlineData("cacheHint")]
    // `f` left this set on 2026-09-15: a format other than json or html is refused rather than
    // answered as json, which is `A_format_that_is_not_produced_is_refused`.
    public void A_parameter_that_cannot_lose_data_is_accepted_and_declares_itself_ignored(string name)
    {
        Parse((name, "whatever"));

        Assert.True(
            FeatureServerQueryParameters.IsIgnored(name, out string reason),
            $"'{name}' is accepted but not declared as ignored, so nothing logs it.");

        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void Nothing_is_both_refused_and_ignored()
    {
        // The two lists are the whole policy, and a name in both would make the
        // behaviour depend on evaluation order rather than on a decision.
        foreach (string refused in (string[])
            ["outStatistics", "orderByFields", "returnIdsOnly", "objectIds", "havingClause",
             "returnDistinctValues", "returnExtentOnly", "time", "distance", "relationParam",
             "groupByFieldsForStatistics"])
        {
            Assert.False(
                FeatureServerQueryParameters.IsIgnored(refused, out _),
                $"'{refused}' is listed as both refused and ignored.");
        }
    }
}
