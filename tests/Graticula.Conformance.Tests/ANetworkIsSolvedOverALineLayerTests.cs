using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-322 condition 4: a line layer publishes as a network analysis service, and its NAServer solves a route, a service
/// area and a closest facility the way ArcGIS's REST documents them — over a grid whose answers can be worked out by hand.
/// </summary>
/// <remarks>
/// <para>
/// <b>The grid.</b> Three streets east–west ("Row 0" to "Row 2") and three north–south ("Column 0" to "Column 2"), 0.001°
/// apart at 39.92° N, each block its own line, all at 30 km/h. A step north is 111.2 m; a step east is 85.3 m. So every
/// expected length here is a sum of those two, and every time is that length at half a kilometre a minute.
/// </para>
/// <para>
/// <b>The edit is the mechanism under test, not the fixture.</b> Row 0 is published one-way westward, a route east along
/// it has to go round, and when the row is edited to two-way the same request takes the short way — which is the graph
/// noticing the layer changed rather than a cached answer.
/// </para>
/// <para>Written 2026-12-08.</para>
/// </remarks>
[Collection("catalogue walk")]
public sealed class ANetworkIsSolvedOverALineLayerTests : ArcGisClient
{
    private const double Lon0 = 32.85, Lat0 = 39.92, Step = 0.001;

    private static HttpClient Unverified() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    /// <summary>Metres along a meridian for one step, and along the parallel, by the same haversine the server uses.</summary>
    private static double North => Haversine(Lon0, Lat0, Lon0, Lat0 + Step);

    private static double East => Haversine(Lon0, Lat0, Lon0 + Step, Lat0);

    [Fact]
    public async Task A_line_layer_publishes_as_an_NAServer_that_routes_reaches_and_finds_the_closest()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string tag = Guid.NewGuid().ToString("N")[..8];
        string hosted = $"zz_net_{tag}";
        string name = $"zz_net_{tag}";
        string? layerName = null;
        bool published = false;
        string member = $"zz_netm_{tag}";
        bool memberMade = false;

        try
        {
            // ---- a hosted line layer with the grid
            JsonElement created = await FormAsync(http, token, $"{root}/sharing/rest/content/users/{await UserAsync(http, token, root)}/createService", new()
            {
                ["createParameters"] = JsonSerializer.Serialize(new { name = hosted, capabilities = "Create,Delete,Query,Update,Editing" }),
                ["outputType"] = "featureService",
            });
            Assert.True(created.TryGetProperty("success", out JsonElement ok) && ok.GetBoolean(), created.ToString());

            layerName = $"streets_{tag}";
            await FormAsync(http, token, $"{root}/rest/admin/services/hosted/{hosted}/FeatureServer/addToDefinition", new()
            {
                ["addToDefinition"] = JsonSerializer.Serialize(new
                {
                    layers = new[]
                    {
                        new
                        {
                            name = layerName, type = "Feature Layer", geometryType = "esriGeometryPolyline", objectIdField = "OBJECTID",
                            extent = new { xmin = 32.84, ymin = 39.91, xmax = 32.86, ymax = 39.93, spatialReference = new { wkid = 4326 } },
                            fields = new object[]
                            {
                                new { name = "OBJECTID", type = "esriFieldTypeOID" },
                                new { name = "street", type = "esriFieldTypeString", length = 64 },
                                new { name = "oneway", type = "esriFieldTypeString", length = 4 },
                                new { name = "kmh", type = "esriFieldTypeDouble" },
                            },
                        },
                    },
                }),
                ["async"] = "false",
            });

            string layer = $"{root}/rest/services/hosted/{hosted}/FeatureServer/0";
            JsonElement edits = await FormAsync(http, token, $"{layer}/applyEdits", new() { ["adds"] = JsonSerializer.Serialize(Grid()) });
            Assert.Equal(12, edits.GetProperty("addResults").GetArrayLength());

            // ---- publishing: a polygon layer is refused, the line layer builds
            JsonElement publish = await SendJsonAsync(http, token, HttpMethod.Post, $"{root}/content/network-services", new
            {
                name, layer, mapping = new { speedField = "kmh", oneWayField = "oneway", nameField = "street" },
            }, HttpStatusCode.Created);
            published = true;
            JsonElement report = publish.GetProperty("report");
            Assert.Equal(12, report.GetProperty("edges").GetInt32());
            Assert.Equal(9, report.GetProperty("junctions").GetInt32());
            Assert.Equal(1, report.GetProperty("parts").GetInt32());
            Assert.True(report.GetProperty("hasTime").GetBoolean());

            await SendJsonAsync(http, token, HttpMethod.Post, $"{root}/content/network-services", new
            {
                name, layer, mapping = new { speedField = "kmh" },
            }, HttpStatusCode.Conflict);
            JsonElement wrongField = await SendJsonAsync(http, token, HttpMethod.Post, $"{root}/content/network-services", new
            {
                name = name + "x", layer, mapping = new { speedField = "street" },
            }, HttpStatusCode.BadRequest);
            Assert.Contains("street", wrongField.ToString(), StringComparison.Ordinal);

            // ---- the service and its three layers
            string na = $"{root}/rest/services/Network/{name}/NAServer";
            JsonElement service = await GetAsync(http, token, $"{na}?f=json");
            Assert.Equal(["Route"], service.GetProperty("routeLayers").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(["ServiceArea"], service.GetProperty("serviceAreaLayers").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(["ClosestFacility"], service.GetProperty("closestFacilityLayers").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal("esriNAServerRouteLayer", (await GetAsync(http, token, $"{na}/Route?f=json")).GetProperty("layerType").GetString());
            Assert.Equal("esriNAServerServiceAreaLayer", (await GetAsync(http, token, $"{na}/ServiceArea?f=json")).GetProperty("layerType").GetString());
            Assert.Equal("esriNAServerClosestFacilityLayer", (await GetAsync(http, token, $"{na}/ClosestFacility?f=json")).GetProperty("layerType").GetString());
            JsonElement folder = await GetAsync(http, token, $"{root}/rest/services/Network?f=json");
            Assert.Contains(folder.GetProperty("services").EnumerateArray(),
                s => s.GetProperty("name").GetString() == $"Network/{name}" && s.GetProperty("type").GetString() == "NAServer");

            // ---- a route corner to corner: two steps north, two east
            JsonElement route = await FormAsync(http, token, $"{na}/Route/solve", new()
            {
                ["stops"] = Points((Lon0, Lat0, "Depot"), (Lon0 + 2 * Step, Lat0 + 2 * Step, "Clinic")),
                ["returnDirections"] = "true",
                ["returnStops"] = "true",
                ["outSR"] = "4326",
            });
            JsonElement drawn = route.GetProperty("routes").GetProperty("features")[0];
            double meters = 2 * North + 2 * East;
            // To the metre: a step east is a few millimetres shorter on Row 2 than on Row 0.
            Metres(meters, drawn.GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);
            Assert.Equal(meters / 500, drawn.GetProperty("attributes").GetProperty("Total_Minutes").GetDouble(), 3);
            Assert.Equal("Depot - Clinic", drawn.GetProperty("attributes").GetProperty("Name").GetString());
            Assert.Equal(2, route.GetProperty("stops").GetProperty("features").GetArrayLength());
            string[] said = [.. route.GetProperty("directions")[0].GetProperty("features").EnumerateArray()
                .Select(f => f.GetProperty("attributes").GetProperty("text").GetString()!)];
            Assert.Equal("Start at Depot", said[0]);
            Assert.Equal("Finish at Clinic", said[^1]);
            Assert.Equal(4, said.Length);

            // ---- one-way: east along Row 0 goes round, west along it does not
            Dictionary<string, string> eastward = new()
            {
                ["stops"] = Points((Lon0, Lat0, "West"), (Lon0 + 2 * Step, Lat0, "East")),
                ["outSR"] = "4326",
            };
            Metres(2 * East + 2 * North, await KilometersAsync(http, token, na, eastward) * 1000);
            Metres(2 * East, await KilometersAsync(http, token, na, new()
            {
                ["stops"] = Points((Lon0 + 2 * Step, Lat0, "East"), (Lon0, Lat0, "West")),
                ["outSR"] = "4326",
            }) * 1000);

            // ---- an edit makes Row 0 two-way, and the same request takes it
            JsonElement row0 = await GetAsync(http, token, $"{layer}/query?where=street%3D%27Row%200%27&returnIdsOnly=true&f=json");
            string oid = row0.GetProperty("objectIdFieldName").GetString()!;
            object[] updates = [.. row0.GetProperty("objectIds").EnumerateArray()
                .Select(id => (object)new Dictionary<string, object> { ["attributes"] = new Dictionary<string, object> { [oid] = id.GetInt64(), ["oneway"] = "B" } })];
            Assert.Equal(2, updates.Length);
            JsonElement updated = await FormAsync(http, token, $"{layer}/applyEdits", new() { ["updates"] = JsonSerializer.Serialize(updates) });
            Assert.All(updated.GetProperty("updateResults").EnumerateArray(), u => Assert.True(u.GetProperty("success").GetBoolean(), u.ToString()));
            double after = 0;

            for (int attempt = 0; attempt < 40 && Math.Abs(after * 1000 - 2 * East) > 1; attempt++)
            {
                // The graph that answered before the edit answers while the new one is built (ADR-322 §5.2).
                after = await KilometersAsync(http, token, na, eastward);

                if (Math.Abs(after * 1000 - 2 * East) > 1)
                {
                    await Task.Delay(250);
                }
            }

            Metres(2 * East, after * 1000);

            // ---- a barrier on Row 0 sends the route round again
            JsonElement barred = await FormAsync(http, token, $"{na}/Route/solve", new(eastward)
            {
                ["barriers"] = Points((Lon0 + Step / 2, Lat0, "Roadworks")),
            });
            Metres(2 * East + 2 * North,
                barred.GetProperty("routes").GetProperty("features")[0].GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);

            // ---- an area over Row 0, and a line across it, send it round too (ADR-322 §5.6, amended 2026-12-24)
            double q = Step / 4;
            JsonElement fenced = await FormAsync(http, token, $"{na}/Route/solve", new(eastward)
            {
                ["polygonBarriers"] = JsonSerializer.Serialize(new { features = new[] { new { geometry = new { rings = new[] { new[]
                {
                    new[] { Lon0 + q, Lat0 - q }, new[] { Lon0 + 3 * q, Lat0 - q }, new[] { Lon0 + 3 * q, Lat0 + q }, new[] { Lon0 + q, Lat0 + q }, new[] { Lon0 + q, Lat0 - q },
                } } } } } }),
            });
            Metres(2 * East + 2 * North,
                fenced.GetProperty("routes").GetProperty("features")[0].GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);
            JsonElement crossed = await FormAsync(http, token, $"{na}/Route/solve", new(eastward)
            {
                ["polylineBarriers"] = JsonSerializer.Serialize(new { features = new[] { new { geometry = new { paths = new[] { new[] { new[] { Lon0 + 2 * q, Lat0 - q }, new[] { Lon0 + 2 * q, Lat0 + q } } } } } } }),
            });
            Metres(2 * East + 2 * North,
                crossed.GetProperty("routes").GetProperty("features")[0].GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);
            // A line that meets no street closes nothing.
            JsonElement aside = await FormAsync(http, token, $"{na}/Route/solve", new(eastward)
            {
                ["polylineBarriers"] = JsonSerializer.Serialize(new { features = new[] { new { geometry = new { paths = new[] { new[] { new[] { Lon0 + 2 * q, Lat0 - 3 * q }, new[] { Lon0 + 2 * q, Lat0 - q } } } } } } }),
            });
            Metres(2 * East, aside.GetProperty("routes").GetProperty("features")[0].GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);

            // ---- a service area from the middle junction: 0.2 minutes is 100 m
            JsonElement area = await FormAsync(http, token, $"{na}/ServiceArea/solveServiceArea", new()
            {
                ["facilities"] = Points((Lon0 + Step, Lat0 + Step, "Station")),
                ["defaultBreaks"] = "0.2,0.4",
                ["outSR"] = "4326",
            });
            JsonElement[] polygons = [.. area.GetProperty("saPolygons").GetProperty("features").EnumerateArray()];
            Assert.Equal(2, polygons.Length);
            JsonElement inner = polygons.Single(p => p.GetProperty("attributes").GetProperty("ToBreak").GetDouble() == 0.2);
            JsonElement outer = polygons.Single(p => p.GetProperty("attributes").GetProperty("ToBreak").GetDouble() == 0.4);
            Assert.Equal(0, inner.GetProperty("attributes").GetProperty("FromBreak").GetDouble());
            Assert.Equal(0.2, outer.GetProperty("attributes").GetProperty("FromBreak").GetDouble());
            Assert.Equal(1, inner.GetProperty("attributes").GetProperty("FacilityID").GetInt32());
            Assert.True(Inside(inner, Lon0 + Step, Lat0 + Step), "The 0–0.2 polygon leaves out its own facility.");
            Assert.False(Inside(inner, Lon0 + 4.5 * Step, Lat0 + Step), "The 0–0.2 polygon reaches 300 m beyond the last street it reached.");
            Assert.False(Inside(outer, Lon0 + Step, Lat0 + Step), "The 0.2–0.4 ring covers the facility, which is the inner polygon's.");

            // ---- the closest of two facilities, and both when asked for two
            JsonElement closest = await FormAsync(http, token, $"{na}/ClosestFacility/solveClosestFacility", new()
            {
                ["facilities"] = Points((Lon0, Lat0, "Southwest"), (Lon0 + 2 * Step, Lat0 + 2 * Step, "Northeast")),
                ["incidents"] = Points((Lon0 + 1.5 * Step, Lat0 + 2 * Step, "Caller")),
                ["defaultTargetFacilityCount"] = "2",
                ["returnCFRoutes"] = "true",
                ["outSR"] = "4326",
            });
            JsonElement[] found = [.. closest.GetProperty("routes").GetProperty("features").EnumerateArray()];
            Assert.Equal(2, found.Length);
            JsonElement first = found.Single(f => f.GetProperty("attributes").GetProperty("FacilityRank").GetInt32() == 1);
            Assert.Equal(2, first.GetProperty("attributes").GetProperty("FacilityID").GetInt32());
            Metres(East / 2, first.GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000);

            // ---- a documented parameter that is not modelled is refused by name
            JsonElement refused = await FormAsync(http, token, $"{na}/Route/solve", new(eastward) { ["restrictUTurns"] = "esriNFSBNoBacktrack" }, expectError: true);
            Assert.Equal(400, refused.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Contains("'restrictUTurns'", refused.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            // ---- every refusal of ADR-322 §5.6, each by its name
            (string Operation, string Parameter, string Value)[] refusals =
            [
                ("Route/solve", "polygonBarriers", JsonSerializer.Serialize(new { features = new[] { new { attributes = new { BarrierType = 1 }, geometry = new { rings = new[] { new[] { new[] { Lon0, Lat0 }, new[] { Lon0 + Step, Lat0 }, new[] { Lon0, Lat0 + Step }, new[] { Lon0, Lat0 } } } } } } })),
                ("Route/solve", "findBestSequence", "true"),
                ("Route/solve", "useTimeWindows", "true"),
                ("Route/solve", "restrictionAttributeNames", "Oneway,HeightRestriction"),
                ("Route/solve", "attributeParameterValues", "[{\"attributeName\":\"Height\",\"parameterName\":\"Vehicle\",\"value\":4}]"),
                ("Route/solve", "outputLines", "esriNAOutputLineTrueShapeWithMeasure"),
                ("Route/solve", "returnTraversedEdges", "true"),
                ("Route/solve", "returnTraversedJunctions", "true"),
                ("Route/solve", "returnTraversedTurns", "true"),
                ("Route/solve", "directionsOutputType", "esriDOTFeatureSets"),
                ("Route/solve", "returnEmptyResults", "true"),
                ("Route/solve", "impedanceAttributeName", "Height"),
                ("Route/solve", "accumulateAttributeNames", "Kilometers,Tolls"),
                ("ClosestFacility/solveClosestFacility", "timeOfDay", "1796740000000"),
                ("ServiceArea/solveServiceArea", "mergeSimilarPolygonRanges", "true"),
                ("ServiceArea/solveServiceArea", "excludeSourcesFromPolygons", "Streets"),
            ];

            foreach ((string operation, string parameter, string value) in refusals)
            {
                Dictionary<string, string> form = operation switch
                {
                    "Route/solve" => new(eastward),
                    "ClosestFacility/solveClosestFacility" => new()
                    {
                        ["facilities"] = Points((Lon0, Lat0, "F")), ["incidents"] = Points((Lon0 + Step, Lat0 + Step, "I")),
                    },
                    _ => new() { ["facilities"] = Points((Lon0 + Step, Lat0 + Step, "S")) },
                };
                form[parameter] = value;
                JsonElement answer = await FormAsync(http, token, $"{na}/{operation}", form, expectError: true);
                Assert.True(answer.GetProperty("error").GetProperty("code").GetInt32() == 400
                    && answer.GetProperty("error").GetProperty("message").GetString()!.Contains($"'{parameter}'", StringComparison.Ordinal),
                    $"{operation} with {parameter}={value} answered {answer}");
            }

            // ---- what the two ArcGIS clients send by default is answered, not refused (found by their probes)
            await FormAsync(http, token, $"{na}/Route/solve", new(eastward) { ["useHierarchy"] = "true", ["returnZ"] = "true" });
            JsonElement sdkArea = await FormAsync(http, token, $"{na}/ServiceArea/solveServiceArea", new()
            {
                ["facilities"] = Points((Lon0 + Step, Lat0 + Step, "Station")),
                ["defaultBreaks"] = "0.2,0.4",
                ["overlapPolygons"] = "false", ["overlapLines"] = "false", ["splitPolygonsAtBreaks"] = "false",
                ["trimOuterPolygon"] = "false", ["mergeSimilarPolygonRanges"] = "false",
            });
            JsonElement[] disks = [.. sdkArea.GetProperty("saPolygons").GetProperty("features").EnumerateArray()];
            Assert.All(disks, d => Assert.Equal(0, d.GetProperty("attributes").GetProperty("FromBreak").GetDouble()));
            Assert.True(Inside(disks.Single(d => d.GetProperty("attributes").GetProperty("ToBreak").GetDouble() == 0.4), Lon0 + Step, Lat0 + Step),
                "Unsplit, the 0–0.4 polygon is a disk that covers its facility.");
            Assert.Contains("trimmed", sdkArea.GetProperty("messages")[0].GetProperty("description").GetString(), StringComparison.Ordinal);
            JsonElement lines = await FormAsync(http, token, $"{na}/Route/solve", new(eastward)
            {
                ["polylineBarriers"] = JsonSerializer.Serialize(new { features = new[] { new { attributes = new { BarrierType = 1 }, geometry = new { paths = new[] { new[] { new[] { Lon0, Lat0 }, new[] { Lon0, Lat0 + Step } } } } } } }),
            }, expectError: true);
            Assert.Contains("'polylineBarriers'", lines.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            // ---- an item like any other (D-511): searched, listed, opened, shared — ArcGIS's Network Analysis Service
            string item = publish.GetProperty("id").GetString()!;
            string owner = await UserAsync(http, token, root);
            JsonElement described = await GetAsync(http, token, $"{root}/sharing/rest/content/items/{item}?f=json");
            Assert.Equal("Network Analysis Service", described.GetProperty("type").GetString());
            Assert.Equal(["Tool", "Service", "Network Analysis Service", "ArcGIS Server"],
                described.GetProperty("typeKeywords").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(na, described.GetProperty("url").GetString());
            Assert.Equal("private", described.GetProperty("access").GetString());
            JsonElement searched = await GetAsync(http, token, $"{root}/sharing/rest/search?q={name}&num=100&f=json");
            Assert.Contains(searched.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("id").GetString() == item && r.GetProperty("type").GetString() == "Network Analysis Service");
            JsonElement typed = await GetAsync(http, token,
                $"{root}/sharing/rest/search?q={Uri.EscapeDataString($"{name} type:\"Network Analysis Service\"")}&num=100&f=json");
            Assert.Contains(typed.GetProperty("results").EnumerateArray(), r => r.GetProperty("id").GetString() == item);
            JsonElement mine = await GetAsync(http, token, $"{root}/sharing/rest/content/users/{owner}?num=100&f=json");
            Assert.Contains(mine.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == item);

            // Another member: refused while it is private, solving once it is shared with the organisation.
            await AdminAsync(HttpMethod.Delete, $"/admin/members/{member}?deleteOwned=true");
            (int made, string madeBody) = await AdminAsync(HttpMethod.Post, "/admin/members",
                JsonSerializer.Serialize(new { name = member, role = "user", userType = "creator" }));
            Assert.True(made is 200 or 201, $"The probe member was not created: {made} {madeBody}");
            memberMade = true;
            string theirs = await MemberTokenAsync(http, root, member, JsonDocument.Parse(madeBody).RootElement.GetProperty("password").GetString()!);
            string solve = $"{na}/Route/solve?stops={Uri.EscapeDataString(Points((Lon0, Lat0, "A"), (Lon0 + Step, Lat0 + Step, "B")))}&f=json";
            (HttpStatusCode refusedStatus, string refusedBody) = await RawGetAsync(http, theirs, solve);
            Assert.True(refusedStatus is HttpStatusCode.NotFound or HttpStatusCode.Forbidden || refusedBody.Contains("\"error\"", StringComparison.Ordinal),
                $"A member was answered {(int)refusedStatus} on a private network service: {refusedBody}");
            Assert.DoesNotContain("\"routes\"", refusedBody, StringComparison.Ordinal);
            (_, string unseen) = await RawGetAsync(http, theirs, $"{root}/sharing/rest/content/items/{item}?f=json");
            Assert.DoesNotContain("Network Analysis Service", unseen, StringComparison.Ordinal);
            JsonElement shared = await FormAsync(http, token, $"{root}/sharing/rest/content/users/{owner}/items/{item}/share", new()
            {
                ["everyone"] = "false", ["org"] = "true", ["groups"] = string.Empty,
            });
            Assert.True(shared.GetProperty("notSharedWith").GetArrayLength() == 0, shared.ToString());
            Assert.Equal("org", (await GetAsync(http, token, $"{root}/sharing/rest/content/items/{item}?f=json")).GetProperty("access").GetString());
            JsonElement solved = await GetAsync(http, theirs, solve);
            Assert.Equal(1, solved.GetProperty("routes").GetProperty("features").GetArrayLength());
            Assert.Equal("Network Analysis Service", (await GetAsync(http, theirs, $"{root}/sharing/rest/content/items/{item}?f=json")).GetProperty("type").GetString());

            // ---- a stranger is not told it exists
            (HttpStatusCode anonymous, string anonymousBody) = await AnonymousAsync($"/rest/services/Network/{name}/NAServer/Route/solve?f=json");
            Assert.True(anonymous is HttpStatusCode.NotFound || (int)anonymous == 499 || anonymousBody.Contains("\"code\":404", StringComparison.Ordinal)
                || anonymousBody.Contains("\"code\":499", StringComparison.Ordinal), $"An anonymous caller was answered {(int)anonymous}: {anonymousBody}");
            Assert.DoesNotContain("routes", anonymousBody, StringComparison.Ordinal);

            // ---- chosen by an administrator, the portal names it beside its other helpers
            await SendJsonAsync(http, token, HttpMethod.Put, $"{root}/admin/settings/network-service", new { name }, HttpStatusCode.OK);
            JsonElement helpers = (await GetAsync(http, token, $"{root}/sharing/rest/portals/self?f=json")).GetProperty("helperServices");
            Assert.Equal($"{na}/Route", helpers.GetProperty("route").GetProperty("url").GetString());
            Assert.Equal($"{na}/ServiceArea", helpers.GetProperty("serviceArea").GetProperty("url").GetString());
            Assert.Equal($"{na}/ClosestFacility", helpers.GetProperty("closestFacility").GetProperty("url").GetString());
            Assert.True(helpers.TryGetProperty("printTask", out _), "Choosing a route service took another helper's place.");
            await SendJsonAsync(http, token, HttpMethod.Put, $"{root}/admin/settings/network-service", new { name = (string?)null }, HttpStatusCode.OK);
            Assert.False((await GetAsync(http, token, $"{root}/sharing/rest/portals/self?f=json")).GetProperty("helperServices").TryGetProperty("route", out _));
        }
        finally
        {
            if (memberMade)
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/members/{member}?deleteOwned=true");
            }

            if (published)
            {
                using HttpRequestMessage delete = new(HttpMethod.Delete, new Uri($"{root}/content/network-services/{name}"));
                delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(delete);
            }

            if (layerName is not null)
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/layers/{Uri.EscapeDataString(layerName)}");
            }

            await AdminAsync(HttpMethod.Delete, $"/admin/featureservices/{Uri.EscapeDataString(hosted)}?folder=hosted");
        }
    }

    /// <summary>The twelve blocks; Row 0 one-way against its digitised direction, so only westward.</summary>
    private static List<object> Grid()
    {
        List<object> adds = [];

        for (int j = 0; j < 3; j++)
        {
            for (int i = 0; i < 2; i++)
            {
                adds.Add(Line(Lon0 + i * Step, Lat0 + j * Step, Lon0 + (i + 1) * Step, Lat0 + j * Step, $"Row {j}", j == 0 ? "TF" : "B"));
            }
        }

        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 2; j++)
            {
                adds.Add(Line(Lon0 + i * Step, Lat0 + j * Step, Lon0 + i * Step, Lat0 + (j + 1) * Step, $"Column {i}", "B"));
            }
        }

        return adds;
    }

    private static object Line(double x1, double y1, double x2, double y2, string street, string oneway) => new
    {
        geometry = new { paths = new[] { new[] { new[] { x1, y1 }, new[] { x2, y2 } } }, spatialReference = new { wkid = 4326 } },
        attributes = new { street, oneway, kmh = 30.0 },
    };

    private static string Points(params (double X, double Y, string Name)[] points) => JsonSerializer.Serialize(new
    {
        features = points.Select(p => new { geometry = new { x = p.X, y = p.Y }, attributes = new { Name = p.Name } }),
        spatialReference = new { wkid = 4326 },
    });

    private static async Task<double> KilometersAsync(HttpClient http, string token, string na, Dictionary<string, string> form) =>
        (await FormAsync(http, token, $"{na}/Route/solve", new(form)))
            .GetProperty("routes").GetProperty("features")[0].GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble();

    /// <summary>Whether a point falls inside a polygon feature's rings, by the even–odd rule.</summary>
    private static bool Inside(JsonElement feature, double x, double y)
    {
        bool inside = false;

        foreach (JsonElement ring in feature.GetProperty("geometry").GetProperty("rings").EnumerateArray())
        {
            double[][] v = [.. ring.EnumerateArray().Select(p => new[] { p[0].GetDouble(), p[1].GetDouble() })];

            for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
            {
                if ((v[i][1] > y) != (v[j][1] > y) && x < (v[j][0] - v[i][0]) * (y - v[i][1]) / (v[j][1] - v[i][1]) + v[i][0])
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    /// <summary>Equal to the metre, which is what a hand-worked length can promise.</summary>
    private static void Metres(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1, $"Expected {expected:0.000} m, and the answer was {actual:0.000} m.");

    private static double Haversine(double lon1, double lat1, double lon2, double lat2)
    {
        const double R = 6_371_008.8;
        double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Sqrt(a));
    }

    private static async Task<string> UserAsync(HttpClient http, string token, string root) =>
        (await GetAsync(http, token, $"{root}/sharing/rest/community/self?f=json")).GetProperty("username").GetString()!;

    private static async Task<JsonElement> GetAsync(HttpClient http, string token, string url)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Signs a new member in with the password its creation returned, and sets one it may keep.</summary>
    private static async Task<string> MemberTokenAsync(HttpClient http, string root, string name, string generated)
    {
        string first = await SignInAsync(http, root, name, generated);
        string wanted = $"Zz-{Guid.NewGuid():N}!";
        using HttpRequestMessage change = new(HttpMethod.Post, new Uri($"{root}/rest/auth/password"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { currentPassword = generated, newPassword = wanted }), Encoding.UTF8, "application/json"),
        };
        change.Headers.Authorization = new AuthenticationHeaderValue("Bearer", first);
        using HttpResponseMessage changed = await http.SendAsync(change);
        Assert.True(changed.IsSuccessStatusCode, $"The probe member's password was not changed: {(int)changed.StatusCode}");
        return await SignInAsync(http, root, name, wanted);
    }

    private static async Task<string> SignInAsync(HttpClient http, string root, string name, string password)
    {
        using HttpRequestMessage login = new(HttpMethod.Post, new Uri($"{root}/rest/auth/login"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { name, password }), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage response = await http.SendAsync(login);
        Assert.True(response.IsSuccessStatusCode, $"The probe member could not sign in: {(int)response.StatusCode}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<(HttpStatusCode Status, string Body)> RawGetAsync(HttpClient http, string token, string url)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> FormAsync(HttpClient http, string token, string url, Dictionary<string, string> form, bool expectError = false)
    {
        form.TryAdd("f", "json");
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(url)) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        JsonElement parsed = JsonDocument.Parse(body).RootElement.Clone();
        Assert.True(expectError == parsed.TryGetProperty("error", out _), $"POST {url} answered {(int)response.StatusCode}: {body}");
        return parsed;
    }

    private static async Task<JsonElement> SendJsonAsync(HttpClient http, string token, HttpMethod method, string url, object body, HttpStatusCode expected)
    {
        using HttpRequestMessage request = new(method, new Uri(url))
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string said = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{method} {url} answered {(int)response.StatusCode}, not {(int)expected}: {said}");
        return said.Length == 0 ? default : JsonDocument.Parse(said).RootElement.Clone();
    }
}
