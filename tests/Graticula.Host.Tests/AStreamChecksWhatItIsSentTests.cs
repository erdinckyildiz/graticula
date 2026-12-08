using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Graticula.Geometries;
using Graticula.Host.Streams;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-324 §5.1 and §5.4, condition 4: a stream's definition is checked when it is made, and what is POSTed to it is
/// checked against it all or nothing — every bad feature named by its index, nothing accepted when one is bad.
/// </summary>
public sealed class AStreamChecksWhatItIsSentTests
{
    internal static StreamDefinition Vehicles(string geometry = "esriGeometryPoint") => new(
        [
            new StreamField("track_id", "esriFieldTypeString", "Track", false),
            new StreamField("speed", "esriFieldTypeDouble", "Speed", true),
            new StreamField("heading", "esriFieldTypeSmallInteger", "Heading", true),
            new StreamField("observed", "esriFieldTypeDate", "Observed", true),
            new StreamField("unit", "esriFieldTypeGUID", "Unit", true),
        ],
        geometry, 4326, "track_id", "observed");

    private static IReadOnlyList<string> Read(string json, out IReadOnlyList<StreamIncoming> features, StreamDefinition? definition = null)
    {
        using JsonDocument body = JsonDocument.Parse(json);
        return StreamObservations.Read(body.RootElement, definition ?? Vehicles(), out features);
    }

    [Fact]
    public void A_good_definition_passes_and_round_trips_through_its_document()
    {
        StreamDefinition definition = Vehicles();
        Assert.Null(StreamDefinition.Validate(definition));

        StreamDefinition? read = StreamDefinition.FromUtf8(definition.ToUtf8());
        Assert.NotNull(read);
        Assert.Equal(definition.Fields, read!.Fields);
        Assert.Equal("track_id", read.TrackIdField);
        Assert.Equal("observed", read.StartTimeField);
    }

    [Theory]
    [InlineData("nosuch", "is not one of the stream's fields")]
    [InlineData("speed", "a track is named by text, an integer or a GUID")]
    public void The_track_must_be_a_field_that_can_name_one(string track, string said)
    {
        string? refused = StreamDefinition.Validate(Vehicles() with { TrackIdField = track });
        Assert.Contains(said, refused);
    }

    [Fact]
    public void A_definition_refuses_a_twice_named_field_an_unknown_type_the_server_s_own_object_id_and_a_bad_name()
    {
        StreamDefinition definition = Vehicles();
        Assert.Contains("named twice", StreamDefinition.Validate(definition with
        {
            Fields = [.. definition.Fields, new StreamField("SPEED", "esriFieldTypeDouble", "", true)],
        }));
        Assert.Contains("esriFieldTypeBlob", StreamDefinition.Validate(definition with
        {
            Fields = [.. definition.Fields, new StreamField("photo", "esriFieldTypeBlob", "", true)],
        }));
        Assert.Contains("object id", StreamDefinition.Validate(definition with
        {
            Fields = [.. definition.Fields, new StreamField("OBJECTID", "esriFieldTypeInteger", "", true)],
        }));
        Assert.Contains("not a field name", StreamDefinition.Validate(definition with
        {
            Fields = [.. definition.Fields, new StreamField("drop table", "esriFieldTypeString", "", true)],
        }));
        Assert.Contains("geometry type", StreamDefinition.Validate(definition with { GeometryType = "esriGeometryEnvelope" }));
        Assert.Contains("start time", StreamDefinition.Validate(definition with { StartTimeField = "speed" }));
    }

    [Fact]
    public void One_feature_an_array_and_a_feature_set_are_all_read_as_Esri_JSON()
    {
        const string one = """{"geometry":{"x":29,"y":41},"attributes":{"track_id":"a","speed":12.5}}""";
        Assert.Empty(Read(one, out IReadOnlyList<StreamIncoming> single));
        Assert.Single(single);
        Assert.Equal(4326, single[0].Srid);

        Assert.Empty(Read("[" + one + "," + one + "]", out IReadOnlyList<StreamIncoming> array));
        Assert.Equal(2, array.Count);

        Assert.Empty(Read("""{"features":[""" + one + "]}", out IReadOnlyList<StreamIncoming> set));
        Assert.Single(set);
        Assert.Equal(12.5, set[0].Attributes["speed"]);
        Assert.Null(set[0].Attributes["heading"]);
    }

    [Fact]
    public void GeoJSON_is_read_in_WGS84_and_a_declared_reference_is_kept_for_projection()
    {
        Assert.Empty(Read("""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[29,41]},"properties":{"track_id":"g"}}]}""",
            out IReadOnlyList<StreamIncoming> geo));
        Assert.Equal(4326, Assert.Single(geo).Srid);

        Assert.Empty(Read("""{"geometry":{"x":3228000,"y":5012000,"spatialReference":{"wkid":3857}},"attributes":{"track_id":"m"}}""",
            out IReadOnlyList<StreamIncoming> mercator));
        Assert.Equal(3857, Assert.Single(mercator).Srid);
    }

    [Fact]
    public void Values_take_their_field_s_type()
    {
        Assert.Empty(Read("""{"geometry":{"x":29,"y":41},"attributes":{"track_id":17,"observed":"2026-12-08T10:00:00Z","heading":90,"unit":"8f3c6a0e-1d3b-4e0e-9a4e-0d2f7b1c9e11"}}""",
            out IReadOnlyList<StreamIncoming> read));
        IReadOnlyDictionary<string, object?> values = Assert.Single(read).Attributes;
        Assert.Equal("17", values["track_id"]);
        Assert.Equal(1_796_724_000_000L, values["observed"]);
        Assert.Equal(90L, values["heading"]);
        Assert.Equal("{8F3C6A0E-1D3B-4E0E-9A4E-0D2F7B1C9E11}", values["unit"]);
    }

    [Fact]
    public void One_bad_feature_refuses_the_whole_POST_and_each_fault_is_named_by_its_index()
    {
        string body = """
            [
              {"geometry":{"x":29,"y":41},"attributes":{"track_id":"ok"}},
              {"geometry":{"x":29,"y":41},"attributes":{"track_id":"a","speedx":1}},
              {"geometry":{"x":29,"y":41},"attributes":{"speed":3}},
              {"geometry":{"x":29,"y":41},"attributes":{"track_id":"c","speed":"fast"}},
              {"geometry":{"paths":[[[29,41],[30,42]]]},"attributes":{"track_id":"d"}},
              {"geometry":{"x":29,"y":41},"attributes":{"track_id":"e","heading":40000}},
              {"attributes":{"track_id":"f"}}
            ]
            """;
        IReadOnlyList<string> errors = Read(body, out _);

        Assert.Equal(6, errors.Count);
        Assert.StartsWith("Feature 1: the field \"speedx\" does not exist in this Stream Service's schema", errors[0]);
        Assert.StartsWith("Feature 2: the track id field 'track_id' is missing", errors[1]);
        Assert.StartsWith("Feature 3: the field 'speed' is a esriFieldTypeDouble and was sent text", errors[2]);
        Assert.Contains("the stream's is esriGeometryPoint", errors[3]);
        Assert.Contains("from -32768 to 32767", errors[4]);
        Assert.StartsWith("Feature 6: a stream's observation needs a geometry", errors[5]);
    }

    [Fact]
    public void A_POST_of_more_than_a_thousand_features_is_refused_before_any_is_read()
    {
        string many = "[" + string.Join(",", Enumerable.Repeat("""{"geometry":{"x":29,"y":41},"attributes":{"track_id":"a"}}""", 1001)) + "]";
        IReadOnlyList<string> errors = Read(many, out _);
        Assert.Contains("at most 1000 features", Assert.Single(errors));
    }

    [Fact]
    public void A_feature_written_for_a_subscriber_reads_back_as_itself_and_sends_only_the_fields_asked()
    {
        StreamDefinition definition = Vehicles();
        StreamFeature feature = new(42, new Point(29.5, 41.25),
            new Dictionary<string, object?> { ["track_id"] = "ğüşİ", ["speed"] = 3.5, ["heading"] = 90L, ["observed"] = null, ["unit"] = null });

        byte[] written = StreamObservations.ToEsriJson(feature, 4326);
        using JsonDocument json = JsonDocument.Parse(written);
        StreamFeature? read = StreamObservations.FromEsriJson(json.RootElement, definition);
        Assert.NotNull(read);
        Assert.Equal(42, read!.ObjectId);
        Assert.Equal("ğüşİ", read.Attributes["track_id"]);
        Assert.Equal(new Point(29.5, 41.25).Envelope, read.Geometry.Envelope);

        using JsonDocument some = JsonDocument.Parse(StreamObservations.ToEsriJson(feature, 4326, new HashSet<string> { "objectid", "speed" }));
        Assert.Equal(["objectid", "speed"], some.RootElement.GetProperty("attributes").EnumerateObject().Select(p => p.Name));
    }
}
