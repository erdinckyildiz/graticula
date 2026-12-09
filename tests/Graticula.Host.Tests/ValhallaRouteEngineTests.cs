using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Routing;
using Graticula.Network;
using Graticula.Platform.Identity;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-323 condition 1: the Valhalla adapter against a stub Valhalla that answers in the shapes of its public API
/// reference — what is asked, what is read back, and which refusals are <i>no solution</i> rather than a broken engine.
/// The real Valhalla is condition 2's, measured over a VPS container.
/// </summary>
public sealed class ValhallaRouteEngineTests
{
    private static readonly RoutingSettings Settings = new(new Uri("http://valhalla.test/"), "auto", TimeSpan.FromSeconds(5), SharingScope.Organization);

    private sealed class Stub(Func<string, JsonObject, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(string Action, JsonObject Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string action = request.RequestUri!.AbsolutePath.Trim('/');
            JsonObject body = (JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Asked.Add((action, body));
            (HttpStatusCode code, string text) = answer(action, body);
            return new HttpResponseMessage(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }

    [Fact]
    public void A_polyline_at_six_places_decodes_latitude_first()
    {
        // The reference string of the encoded-polyline format, read at six places instead of five: every value a tenth.
        List<RoutePosition> points = ValhallaRouteEngine.DecodePolyline6("_p~iF~ps|U_ulLnnqC_mqNvxq`@");

        Assert.Equal(3, points.Count);
        Assert.Equal(-12.02, points[0].Lon, 6);
        Assert.Equal(3.85, points[0].Lat, 6);
        Assert.Equal(-12.095, points[1].Lon, 6);
        Assert.Equal(4.07, points[1].Lat, 6);
        Assert.Equal(-12.6453, points[2].Lon, 6);
        Assert.Equal(4.3252, points[2].Lat, 6);
    }

    [Theory]
    [InlineData(1, "esriDMTDepart")]
    [InlineData(4, "esriDMTStop")]
    [InlineData(10, "esriDMTTurnRight")]
    [InlineData(15, "esriDMTTurnLeft")]
    [InlineData(26, "esriDMTRoundabout")]
    [InlineData(8, "esriDMTStraight")]
    [InlineData(99, "esriDMTStraight")]
    public void Valhallas_manoeuvre_types_are_ArcGISs(int type, string expected) =>
        Assert.Equal(expected, ValhallaRouteEngine.ManeuverType(type));

    [Fact]
    public async Task A_route_is_asked_with_its_stops_and_read_back_in_metres_and_minutes()
    {
        Stub valhalla = new((action, body) => (HttpStatusCode.OK, """
            {"trip":{"summary":{"length":1.5,"time":180},"legs":[{"shape":"_p~iF~ps|U_ulLnnqC_mqNvxq`@","maneuvers":[
              {"type":1,"instruction":"Drive south.","length":1.0,"time":120,"begin_shape_index":0,"end_shape_index":1},
              {"type":10,"instruction":"Turn right.","length":0.5,"time":60,"begin_shape_index":1,"end_shape_index":2},
              {"type":4,"instruction":"You have arrived.","length":0,"time":0,"begin_shape_index":2,"end_shape_index":2}]}]}}
            """));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        EngineRoute? route = await engine.RouteAsync(
            [new RoutePosition(7.42, 43.73), new RoutePosition(7.43, 43.74)], RouteMetric.Minutes, [new RoutePosition(7.425, 43.735)], "tr",
            CancellationToken.None);

        Assert.NotNull(route);
        Assert.Equal(1500, route.Meters, 6);
        Assert.Equal(3, route.Minutes, 6);
        Assert.Equal(3, route.Shape.Count);
        Assert.Equal(["esriDMTDepart", "esriDMTTurnRight", "esriDMTStop"], route.Maneuvers.Select(m => m.Type));
        Assert.Equal(1000, route.Maneuvers[0].Meters, 6);
        Assert.Equal(2, route.Maneuvers[1].Shape.Count);

        (string action, JsonObject asked) = valhalla.Asked.Single();
        Assert.Equal("route", action);
        Assert.Equal("auto", asked["costing"]!.GetValue<string>());
        Assert.Equal("tr-TR", asked["directions_options"]!["language"]!.GetValue<string>());
        Assert.Equal(43.73, asked["locations"]![0]!["lat"]!.GetValue<double>());
        Assert.Equal(7.425, asked["exclude_locations"]![0]!["lon"]!.GetValue<double>());
        Assert.Null(asked["costing_options"]);
    }

    [Fact]
    public async Task A_distance_impedance_asks_for_the_shortest_route()
    {
        Stub valhalla = new((_, _) => (HttpStatusCode.OK, """{"trip":{"summary":{"length":1,"time":60},"legs":[]}}"""));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        await engine.RouteAsync([new RoutePosition(0, 0), new RoutePosition(1, 1)], RouteMetric.Meters, [], null, CancellationToken.None);

        Assert.True(valhalla.Asked.Single().Body["costing_options"]!["auto"]!["shortest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task No_path_is_no_solution_and_anything_else_is_an_engine_that_cannot_answer()
    {
        using ValhallaRouteEngine noPath = new(Settings, new Stub((_, _) => (HttpStatusCode.BadRequest, """{"error_code":442,"error":"No path could be found for input"}""")));
        Assert.Null(await noPath.RouteAsync([new RoutePosition(0, 0), new RoutePosition(1, 1)], RouteMetric.Minutes, [], null, CancellationToken.None));

        using ValhallaRouteEngine broken = new(Settings, new Stub((_, _) => (HttpStatusCode.InternalServerError, """{"error":"secret detail from inside"}""")));
        RouteEngineUnavailableException refused = await Assert.ThrowsAsync<RouteEngineUnavailableException>(
            () => broken.RouteAsync([new RoutePosition(0, 0), new RoutePosition(1, 1)], RouteMetric.Minutes, [], null, CancellationToken.None));
        Assert.DoesNotContain("secret", refused.Message, StringComparison.Ordinal);

        using ValhallaRouteEngine down = new(Settings, new Down());
        await Assert.ThrowsAsync<RouteEngineUnavailableException>(
            () => down.MatrixAsync([new RoutePosition(0, 0)], [new RoutePosition(1, 1)], RouteMetric.Minutes, [], CancellationToken.None));
    }

    [Fact]
    public async Task An_answer_over_two_megabytes_is_not_read()
    {
        string huge = "{\"trip\":{\"summary\":{\"length\":1,\"time\":60},\"note\":\"" + new string('x', ValhallaRouteEngine.MaximumResponseBytes) + "\"}}";
        using ValhallaRouteEngine engine = new(Settings, new Stub((_, _) => (HttpStatusCode.OK, huge)));

        await Assert.ThrowsAsync<RouteEngineUnavailableException>(
            () => engine.RouteAsync([new RoutePosition(0, 0), new RoutePosition(1, 1)], RouteMetric.Minutes, [], null, CancellationToken.None));
    }

    [Fact]
    public async Task Isochrones_are_asked_as_contours_and_come_back_in_the_breaks_order()
    {
        Stub valhalla = new((_, _) => (HttpStatusCode.OK, """
            {"type":"FeatureCollection","features":[
              {"type":"Feature","properties":{"contour":10,"metric":"time"},"geometry":{"type":"Polygon","coordinates":[[[0,0],[2,0],[2,2],[0,0]]]}},
              {"type":"Feature","properties":{"contour":5,"metric":"time"},"geometry":{"type":"Polygon","coordinates":[[[0,0],[1,0],[1,1],[0,0]]]}}]}
            """));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        IReadOnlyList<EngineIsochrone>? areas = await engine.IsochronesAsync(
            new RoutePosition(0, 0), [5, 10], RouteMetric.Minutes, reverse: true, [], CancellationToken.None);

        Assert.Equal([5.0, 10.0], areas!.Select(a => a.Break));
        Assert.Equal(4, areas![0].Rings[0].Count);
        JsonObject asked = valhalla.Asked.Single().Body;
        Assert.True(asked["reverse"]!.GetValue<bool>());
        Assert.True(asked["polygons"]!.GetValue<bool>());
        Assert.Equal(10, asked["contours"]![1]!["time"]!.GetValue<double>());
    }

    [Fact]
    public async Task Distance_breaks_go_to_Valhalla_in_kilometres_and_come_back_in_metres()
    {
        Stub valhalla = new((_, _) => (HttpStatusCode.OK, """
            {"features":[{"properties":{"contour":1.5},"geometry":{"type":"Polygon","coordinates":[[[0,0],[1,0],[1,1],[0,0]]]}}]}
            """));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        IReadOnlyList<EngineIsochrone>? areas = await engine.IsochronesAsync(
            new RoutePosition(0, 0), [1500], RouteMetric.Meters, reverse: false, [], CancellationToken.None);

        Assert.Equal(1.5, valhalla.Asked.Single().Body["contours"]![0]!["distance"]!.GetValue<double>());
        Assert.Equal(1500, areas!.Single().Break, 6);
    }

    [Fact]
    public async Task A_matrix_reads_each_cell_and_leaves_an_unreached_one_unreached()
    {
        Stub valhalla = new((_, _) => (HttpStatusCode.OK, """
            {"sources_to_targets":[[{"from_index":0,"to_index":0,"distance":1.2,"time":90},{"from_index":0,"to_index":1,"distance":null,"time":null}]]}
            """));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        EngineCost[,] costs = await engine.MatrixAsync(
            [new RoutePosition(0, 0)], [new RoutePosition(1, 1), new RoutePosition(2, 2)], RouteMetric.Minutes, [], CancellationToken.None);

        Assert.True(costs[0, 0].Reached);
        Assert.Equal(1200, costs[0, 0].Meters, 6);
        Assert.Equal(1.5, costs[0, 0].Minutes, 6);
        Assert.False(costs[0, 1].Reached);
        Assert.Null(costs[0, 0].Shape);
        Assert.False(valhalla.Asked[0].Body.ContainsKey("shape_format"), "costs alone do not ask for shapes");
    }

    /// <summary>
    /// D-512: asked for shapes, the matrix sends the documented <c>shape_format</c> and decodes each cell's <c>shape</c>;
    /// a cell without one (an older release) has none, and the caller draws it by <c>/route</c>.
    /// </summary>
    [Fact]
    public async Task A_matrix_asked_for_shapes_decodes_each_cells_shape()
    {
        Stub valhalla = new((_, _) => (HttpStatusCode.OK, """
            {"sources_to_targets":[[{"from_index":0,"to_index":0,"distance":1.2,"time":90,"shape":"_p~iF~ps|U_ulLnnqC_mqNvxq`@"},
              {"from_index":0,"to_index":1,"distance":2.0,"time":120}]]}
            """));
        using ValhallaRouteEngine engine = new(Settings, valhalla);

        EngineCost[,] costs = await engine.MatrixAsync(
            [new RoutePosition(0, 0)], [new RoutePosition(1, 1), new RoutePosition(2, 2)], RouteMetric.Minutes, [], CancellationToken.None,
            shapes: true);

        Assert.Equal("polyline6", valhalla.Asked[0].Body["shape_format"]!.GetValue<string>());
        Assert.Equal<RoutePosition>(ValhallaRouteEngine.DecodePolyline6("_p~iF~ps|U_ulLnnqC_mqNvxq`@"), costs[0, 0].Shape!);
        Assert.True(costs[0, 1].Reached);
        Assert.Null(costs[0, 1].Shape);
    }

    [Fact]
    public void No_Valhalla_configured_is_no_service()
    {
        Assert.Null(RoutingSettings.Read(new ConfigurationBuilder().Build()));
    }

    [Theory]
    [InlineData("ValhallaUrl", "ftp://router/")]
    [InlineData("ValhallaUrl", "http://router/?key=1")]
    [InlineData("Costing", "motorcycle")]
    [InlineData("TimeoutSeconds", "0")]
    [InlineData("Sharing", "group")]
    public void A_setting_that_cannot_work_refuses_to_start_with_its_key_named(string key, string value)
    {
        Dictionary<string, string?> values = new() { ["Graticula:Routing:ValhallaUrl"] = "http://127.0.0.1:8002", [$"Graticula:Routing:{key}"] = value };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => RoutingSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()));
        Assert.Contains($"Graticula:Routing:{key}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_defaults_are_auto_ten_seconds_and_the_organisation()
    {
        RoutingSettings read = RoutingSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Graticula:Routing:ValhallaUrl"] = "http://127.0.0.1:8002" }).Build())!;

        Assert.Equal("http://127.0.0.1:8002/", read.ValhallaUrl.ToString());
        Assert.Equal("auto", read.Costing);
        Assert.Equal(TimeSpan.FromSeconds(10), read.Timeout);
        Assert.Equal(SharingScope.Organization, read.Sharing);
    }
}
