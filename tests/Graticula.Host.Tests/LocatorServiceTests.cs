using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;
using Graticula.Geometries;
using Graticula.Host.Geocoding;
using Graticula.Platform.Identity;
using Authorization = Graticula.Platform.Identity.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// A point-address locator's GeocodeServer — ADR-326 §5.2 and §5.6 — through the same handlers as ADR-258's service,
/// with an index of invented addresses as the engine.
/// </summary>
/// <remarks>
/// The item, its sharing and the index built from a real layer are the conformance suite's (a fixture locator); here the
/// engine is put on the request as the locator filter puts it, so what is under test is the surface: the parameters, the
/// refusals, the scores and the shapes.
/// </remarks>
public sealed class LocatorServiceTests
{
    private static readonly AddressIndex Index = AddressIndex.Build(
    [
        new AddressPoint(1, 32.8540, 39.9200)
        {
            Street = "Atatürk Bulvarı", HouseNumber = "12", Neighborhood = "Kızılay Mahallesi", District = "Çankaya", City = "Ankara", Postal = "06420",
        },
        new AddressPoint(2, 32.8541, 39.9202)
        {
            Street = "Atatürk Bulvarı", HouseNumber = "12/A", Neighborhood = "Kızılay Mahallesi", District = "Çankaya", City = "Ankara", Postal = "06420",
        },
        new AddressPoint(3, 32.8701, 39.9151)
        {
            Street = "Tunalı Hilmi Caddesi", HouseNumber = "88", Unit = "5", Neighborhood = "Kavaklıdere Mahallesi", District = "Çankaya", City = "Ankara",
        },
        new AddressPoint(4, 27.1300, 38.4200)
        {
            Street = "Atatürk Caddesi", HouseNumber = "12", Neighborhood = "Alsancak Mahallesi", District = "Konak", City = "İzmir", Postal = "35220",
        },
        new AddressPoint(5, -1.5000, 52.4000) { Street = "Baker Street", HouseNumber = "221B", Neighborhood = "Old Town", City = "Riverton" },
    ]);

    private const string Root = "/locator/GeocodeServer";

    private static async Task<WebApplication> ServeAsync(int maxBatch = 1000, AddressIndex? index = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IProjector, MercatorProjector>();
        WebApplication app = builder.Build();

        app.Use((context, next) =>
        {
            context.Features.Set(new RequestPrincipal(Principal.Anonymous, null, Authorization.Nothing));
            return next(context);
        });

        RouteGroupBuilder group = app.MapGroup(Root).AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Items[GeocodeServerEndpoints.EngineItem] = new GeocodeServerEndpoints.GeocodeEngine(
                new IndexGeocoder(index ?? Index), "Test addresses", "Test addresses", "Invented addresses.", string.Empty,
                maxBatch, Math.Min(maxBatch, 150), Strict: true, Streets: index is { SegmentCount: > 0 });
            return await next(invocation);
        });

        GeocodeServerEndpoints.MapResources(group);
        await app.StartAsync();
        return app;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(WebApplication app, string path)
    {
        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative));
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(WebApplication app, string path, Dictionary<string, string> form)
    {
        using HttpClient client = app.GetTestClient();
        using FormUrlEncodedContent content = new(form);
        using HttpResponseMessage response = await client.PostAsync(new Uri(path, UriKind.Relative), content);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task The_service_is_the_locators_own_and_carries_no_OpenStreetMap_attribution()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, JsonElement body) = await GetAsync(app, $"{Root}?f=json");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Invented addresses.", body.GetProperty("serviceDescription").GetString());
        Assert.Equal(string.Empty, body.GetProperty("copyrightText").GetString());
        Assert.Equal(1000, body.GetProperty("locatorProperties").GetProperty("MaxBatchSize").GetInt32());
        Assert.Equal("Geocode,ReverseGeocode,Suggest", body.GetProperty("capabilities").GetString());
        Assert.Contains(body.GetProperty("candidateFields").EnumerateArray(), f => f.GetProperty("name").GetString() == "SubAddr");
    }

    [Fact]
    public async Task A_single_line_finds_the_point_with_the_engines_score_and_match_type()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=*&SingleLine={Uri.EscapeDataString("Atatürk Blv. No:12/A Kızılay Çankaya Ankara")}");

        JsonElement first = body.GetProperty("candidates")[0];
        JsonElement attributes = first.GetProperty("attributes");
        Assert.Equal(100, first.GetProperty("score").GetDouble());
        Assert.Equal("PointAddress", attributes.GetProperty("Addr_type").GetString());
        Assert.Equal("12/A", attributes.GetProperty("AddNum").GetString());
        Assert.Equal("Test addresses", attributes.GetProperty("Loc_name").GetString());
        Assert.Equal("M", attributes.GetProperty("Status").GetString());
        Assert.Equal(32.8541, first.GetProperty("location").GetProperty("x").GetDouble(), 6);
    }

    [Fact]
    public async Task Multi_field_input_is_joined_and_found()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=AddNum,City&Address={Uri.EscapeDataString("Atatürk Cad. 12")}&City=Izmir");

        JsonElement attributes = body.GetProperty("candidates")[0].GetProperty("attributes");
        Assert.Equal("İzmir", attributes.GetProperty("City").GetString());
        Assert.False(attributes.TryGetProperty("Score", out _));
    }

    [Fact]
    public async Task A_unit_is_a_Subaddress_with_its_unit()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=*&SingleLine={Uri.EscapeDataString("Tunalı Hilmi Cd No:88 Daire 5")}");

        JsonElement attributes = body.GetProperty("candidates")[0].GetProperty("attributes");
        Assert.Equal("Subaddress", attributes.GetProperty("Addr_type").GetString());
        Assert.Equal("5", attributes.GetProperty("SubAddr").GetString());
        Assert.Equal("5", attributes.GetProperty("UnitName").GetString());
    }

    [Fact]
    public async Task Max_locations_location_bias_and_out_sr_are_honoured()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&maxLocations=1&outSR=3857&location=27.13,38.42&SingleLine=Atat%C3%BCrk%2012");

        JsonElement candidates = body.GetProperty("candidates");
        Assert.Equal(1, candidates.GetArrayLength());
        Assert.Equal(3857, body.GetProperty("spatialReference").GetProperty("latestWkid").GetInt32());
        Assert.True(candidates[0].GetProperty("location").GetProperty("x").GetDouble() > 3_000_000, "İzmir's Atatürk Caddesi, in metres");
    }

    [Fact]
    public async Task A_search_extent_filters()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=City&searchExtent=32,39,33,40&SingleLine=Atat%C3%BCrk%2012");

        Assert.All(body.GetProperty("candidates").EnumerateArray(),
            c => Assert.Equal("Ankara", c.GetProperty("attributes").GetProperty("City").GetString()));
    }

    [Theory]
    [InlineData("sourceCountry", "TR")]
    [InlineData("countryCode", "TR")]
    [InlineData("interpolatePointAddress", "maybe")]
    [InlineData("matchOutOfRange", "sometimes")]
    [InlineData("preferredLabelValues", "postalCity")]
    [InlineData("searchWithin", "x")]
    [InlineData("start", "1")]
    [InlineData("num", "10")]
    [InlineData("matchID", "1")]
    [InlineData("returnMatchNarrative", "true")]
    [InlineData("excludeIntersectionType", "true")]
    [InlineData("postalExt", "1234")]
    public async Task Find_refuses_what_it_does_not_implement_by_name(string name, string value)
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&SingleLine=Atat%C3%BCrk&{name}={value}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains($"'{name}'", body.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Two streets that cross, numbered on both sides, and one address point — ADR-380.</summary>
    private static readonly AddressIndex Streets = AddressIndex.Build(
        [new AddressPoint(1, 32.8505, 39.9098) { Street = "Lale Sokak", HouseNumber = "12", City = "Ankara" }, new AddressPoint(2, 32.8507, 39.9098) { Street = "Lale Sokak", HouseNumber = "16", City = "Ankara" }],
        [
            new StreetSegment(1, "Lale Sokak", [(32.850, 39.91), (32.852, 39.91)], new AddressSide("1", "49") { City = "Ankara" }, new AddressSide("2", "50") { City = "Ankara" }),
            new StreetSegment(2, "Atatürk Bulvarı", [(32.852, 39.90), (32.852, 39.91)], new AddressSide("1", "99") { City = "Ankara" }, new AddressSide("2", "100") { City = "Ankara" }),
        ]);

    [Fact]
    public async Task A_locator_with_streets_puts_a_number_on_its_range_and_finds_where_two_meet()
    {
        await using WebApplication app = await ServeAsync(index: Streets);

        async Task<JsonElement> First(string asked)
        {
            (_, JsonElement body) = await GetAsync(app, $"{Root}/findAddressCandidates?f=json&outFields=*&SingleLine={asked}");
            return body.GetProperty("candidates")[0].GetProperty("attributes");
        }

        JsonElement on = await First("Lale%20Sokak%2031");
        Assert.Equal(("StreetAddress", "1-49", "L"), (on.GetProperty("Addr_type").GetString(), on.GetProperty("AddRange").GetString(), on.GetProperty("Side").GetString()));
        Assert.Equal("PointAddress", (await First("Lale%20Sokak%2012")).GetProperty("Addr_type").GetString());
        Assert.Equal("PointAddressInt", (await First("Lale%20Sokak%2014&interpolatePointAddress=true")).GetProperty("Addr_type").GetString());
        Assert.Equal("StreetAddressExt", (await First("Lale%20Sokak%2060")).GetProperty("Addr_type").GetString());
        Assert.Equal("StreetName", (await First("Lale%20Sokak%2060&matchOutOfRange=false")).GetProperty("Addr_type").GetString());
        JsonElement meet = await First("Lale%20Sokak%20%26%20Atat%C3%BCrk%20Bulvar%C4%B1");
        Assert.Equal(("StreetInt", "Lale Sokak", "Atatürk Bulvarı"),
            (meet.GetProperty("Addr_type").GetString(), meet.GetProperty("StName1").GetString(), meet.GetProperty("StName2").GetString()));

        (_, JsonElement document) = await GetAsync(app, $"{Root}?f=json");
        Assert.Contains("&", document.GetProperty("locatorProperties").GetProperty("IntersectionConnectors").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reverse_answers_the_feature_type_asked_for_and_names_the_ones_there_are()
    {
        await using WebApplication streets = await ServeAsync(index: Streets);
        await using WebApplication points = await ServeAsync();

        (_, JsonElement one) = await GetAsync(streets, $"{Root}/reverseGeocode?f=json&location=32.8505,39.9099&featureTypes=StreetAddress");
        Assert.Equal("StreetAddress", one.GetProperty("address").GetProperty("Addr_type").GetString());
        (_, JsonElement meet) = await GetAsync(streets, $"{Root}/reverseGeocode?f=json&location=32.8505,39.9099&featureTypes=StreetInt");
        Assert.Equal("StreetInt", meet.GetProperty("address").GetProperty("Addr_type").GetString());
        (HttpStatusCode status, JsonElement refused) = await GetAsync(points, $"{Root}/reverseGeocode?f=json&location=32.854,39.92&featureTypes=StreetInt");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("'StreetInt'", refused.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_definition_keeps_both_layers_and_one_of_points_alone_reads_as_before()
    {
        LocatorSource points = new("hosted", "kapilar", 0, new Dictionary<string, string> { ["street"] = "sokak", ["houseNumber"] = "no" });
        LocatorSource streets = new(null, "yollar", 2, new Dictionary<string, string> { ["street"] = "ad", ["fromLeft"] = "a", ["toLeft"] = "b" });

        LocatorDefinition both = LocatorDefinition.Read(new LocatorDefinition(points, streets).ToJson(), out _)!;
        Assert.Equal(("hosted/kapilar", "yollar", 2), (both.Points!.QualifiedName, both.Streets!.QualifiedName, both.Streets.Layer));
        Assert.Equal("b", both.Streets.Fields["toLeft"]);
        Assert.Null(LocatorDefinition.Read(new LocatorDefinition(points, null).ToJson(), out _)!.Streets);
        Assert.Null(LocatorDefinition.Read(new LocatorDefinition(null, streets).ToJson(), out _)!.Points);
        Assert.Null(LocatorDefinition.Read("{}"u8.ToArray(), out string? why));
        Assert.NotNull(why);
    }

    [Theory]
    [InlineData("street", null)]
    [InlineData("street fromLeft toLeft", null)]
    [InlineData("street fromLeft toLeft fromRight toRight cityRight", null)]
    [InlineData("fromLeft toLeft", "street name")]
    [InlineData("street fromLeft", "left")]
    [InlineData("street toRight", "right")]
    [InlineData("street fromRight toRight", "left side")]
    [InlineData("street fromLeft toLeft cityRight", "cityRight")]
    [InlineData("street kat", "kat")]
    public void Street_fields_are_refused_with_what_is_missing(string roles, string? says)
    {
        string? refused = LocatorDefinition.RefusalOfStreets(roles.Split(' ').ToDictionary(r => r, r => "f_" + r));

        if (says is null)
        {
            Assert.Null(refused);
        }
        else
        {
            Assert.Contains(says, refused, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task What_the_ArcGIS_API_for_Python_always_sends_is_accepted()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, _) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&SingleLine=Atat%C3%BCrk&locationType=rooftop&forStorage=true&langCode=tr");

        Assert.Equal(HttpStatusCode.OK, status);

        // The ArcGIS API for Python's geocode and reverse_geocode, as observed on the wire 2026-12-08.
        (HttpStatusCode python, _) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&SingleLine=Atat%C3%BCrk&outFields=*&maxLocations=20&forStorage=False&matchOutOfRange=True&locationType=street");
        Assert.Equal(HttpStatusCode.OK, python);
        (HttpStatusCode reverse, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.85401,39.92001&locationType=street");
        Assert.Equal(HttpStatusCode.OK, reverse);
    }

    [Fact]
    public async Task Suggest_finds_by_prefix_and_misspelling_and_the_key_finds_it_again()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement prefix) = await GetAsync(app, $"{Root}/suggest?f=json&text=Tunal%C4%B1%20Hil");
        JsonElement first = prefix.GetProperty("suggestions")[0];
        Assert.StartsWith("Tunalı Hilmi Caddesi", first.GetProperty("text").GetString(), StringComparison.Ordinal);

        (_, JsonElement fuzzy) = await GetAsync(app, $"{Root}/suggest?f=json&text=tunali%20hlmi");
        Assert.StartsWith("Tunalı Hilmi Caddesi", fuzzy.GetProperty("suggestions")[0].GetProperty("text").GetString(), StringComparison.Ordinal);

        string key = first.GetProperty("magicKey").GetString()!;
        string text = first.GetProperty("text").GetString()!;
        (_, JsonElement found) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=*&SingleLine={Uri.EscapeDataString(text)}&magicKey={Uri.EscapeDataString(key)}");
        Assert.Equal(100, found.GetProperty("candidates")[0].GetProperty("score").GetDouble());
    }

    [Fact]
    public async Task Suggest_refuses_a_country()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, _) = await GetAsync(app, $"{Root}/suggest?f=json&text=Atat&countryCode=TR");
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Reverse_finds_the_nearest_address_point_within_the_distance()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, JsonElement body) = await GetAsync(app,
            $"{Root}/reverseGeocode?f=json&location=32.85401,39.92001&returnInputLocation=true");

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement address = body.GetProperty("address");
        Assert.Equal("12", address.GetProperty("AddNum").GetString());
        Assert.Equal("PointAddress", address.GetProperty("Addr_type").GetString());
        Assert.Equal("Test addresses", address.GetProperty("Loc_name").GetString());
        Assert.Equal(32.85401, body.GetProperty("inputLocation").GetProperty("x").GetDouble(), 6);

        (status, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.95,39.92");
        Assert.Equal(HttpStatusCode.BadRequest, status);

        (status, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.95,39.92&distance=20000");
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Reverse_refuses_another_feature_type_and_a_distance_past_its_ceiling()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.854,39.92&featureTypes=StreetInt");
        Assert.Equal(HttpStatusCode.BadRequest, status);

        (status, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.854,39.92&featureTypes=PointAddress");
        Assert.Equal(HttpStatusCode.OK, status);

        (status, _) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.854,39.92&distance=60000");
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Reverse_out_fields_choose_the_address_fields()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app, $"{Root}/reverseGeocode?f=json&location=32.85401,39.92001&outFields=Match_addr");
        JsonElement address = body.GetProperty("address");
        Assert.True(address.TryGetProperty("Match_addr", out _));
        Assert.False(address.TryGetProperty("City", out _));
    }

    [Fact]
    public async Task A_batch_answers_each_record_in_order_and_stops_at_the_ceiling()
    {
        await using WebApplication app = await ServeAsync(maxBatch: 3);
        string addresses = JsonSerializer.Serialize(new
        {
            records = new object[]
            {
                new { attributes = new { OBJECTID = 10, SingleLine = "221b baker st riverton" } },
                new { attributes = new { OBJECTID = 11, SingleLine = "xqzzvw" } },
                new { attributes = new { OBJECTID = 12, Address = "Atatürk Bulvarı 12", City = "Ankara" } },
                new { attributes = new { OBJECTID = 13, SingleLine = "Atatürk Caddesi 12 İzmir" } },
            },
        });

        (HttpStatusCode status, JsonElement body) = await PostAsync(app, $"{Root}/geocodeAddresses",
            new Dictionary<string, string> { ["f"] = "json", ["addresses"] = addresses });

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement[] locations = [.. body.GetProperty("locations").EnumerateArray()];
        Assert.Equal(3, locations.Length);
        Assert.Equal(10, locations[0].GetProperty("attributes").GetProperty("ResultID").GetInt32());
        Assert.Equal("M", locations[0].GetProperty("attributes").GetProperty("Status").GetString());
        Assert.Equal("U", locations[1].GetProperty("attributes").GetProperty("Status").GetString());
        Assert.False(locations[1].TryGetProperty("location", out _));
        Assert.Equal("Ankara", locations[2].GetProperty("attributes").GetProperty("City").GetString());
    }

    [Fact]
    public async Task A_batch_refuses_a_country()
    {
        await using WebApplication app = await ServeAsync();
        (HttpStatusCode status, _) = await PostAsync(app, $"{Root}/geocodeAddresses", new Dictionary<string, string>
        {
            ["f"] = "json",
            ["sourceCountry"] = "TR",
            ["addresses"] = "{\"records\":[{\"attributes\":{\"OBJECTID\":1,\"SingleLine\":\"x\"}}]}",
        });
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task A_category_narrows_to_its_kinds()
    {
        await using WebApplication app = await ServeAsync();
        (_, JsonElement body) = await GetAsync(app,
            $"{Root}/findAddressCandidates?f=json&outFields=Addr_type&category=Street%20Name&SingleLine=Atat%C3%BCrk%20Bulvar%C4%B1%2012");

        Assert.NotEqual(0, body.GetProperty("candidates").GetArrayLength());
        Assert.All(body.GetProperty("candidates").EnumerateArray(),
            c => Assert.Equal("StreetName", c.GetProperty("attributes").GetProperty("Addr_type").GetString()));
    }

    /// <summary>Spherical Web Mercator both ways, and nothing else.</summary>
    private sealed class MercatorProjector : IProjector
    {
        private const double R = 6378137.0;

        public Task<(IReadOnlyList<Geometry> Projected, ProjectionProvenance Provenance)> ProjectAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, CancellationToken cancellationToken)
        {
            List<Geometry> moved = [];

            foreach (Point p in geometries.Cast<Point>())
            {
                moved.Add((fromSrid, toSrid) switch
                {
                    (4326, 3857) => new Point(R * p.X * Math.PI / 180, R * Math.Log(Math.Tan(Math.PI / 4 + (p.Y * Math.PI / 360)))),
                    (3857, 4326) => new Point(p.X / R * 180 / Math.PI, (2 * Math.Atan(Math.Exp(p.Y / R)) - (Math.PI / 2)) * 180 / Math.PI),
                    _ => throw new ArgumentException($"no transformation {fromSrid} to {toSrid}"),
                });
            }

            return Task.FromResult<(IReadOnlyList<Geometry>, ProjectionProvenance)>((moved, new ProjectionProvenance("mercator stub", null)));
        }

        public Task<IReadOnlyList<Geometry>?> ProjectToDefinitionAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, string definition, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Geometry>?>(null);

        public Task<IReadOnlyList<Geometry>> GeneralizeAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, double tolerance, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> KnowsAsync(int srid, CancellationToken cancellationToken) => Task.FromResult(srid is 4326 or 3857);

        public Task<Envelope?> DomainOfAsync(int srid, CancellationToken cancellationToken) => Task.FromResult<Envelope?>(null);

        public Task<IReadOnlyList<KnownReference>> ReferencesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownReference>>([]);

        public Task<ProjectionProvenance> DescribeAsync(int fromSrid, int toSrid, CancellationToken cancellationToken) =>
            Task.FromResult(new ProjectionProvenance("mercator stub", null));
    }
}
