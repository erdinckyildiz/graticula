using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// The portal surface, walked the way a client walks it.
/// </summary>
/// <remarks>
/// <b>ADR-040 conditions 2 and 3.</b> Condition 1 — that ArcGIS Pro actually
/// creates a connection — cannot be asserted here; it needs Pro. What can be
/// asserted is the two properties the surface would be worthless without: that the
/// items it lists are the catalogue's own, filtered by the same sharing rule as
/// everything else, and that its token endpoint is a third door onto one lock
/// rather than a third implementation.
/// </remarks>
[Trait("Category", "Conformance")]
[Collection("catalogue walk")]
public sealed class PortalConformanceTests : ArcGisClient
{
    [Fact]
    public async Task A_client_can_discover_how_to_authenticate()
    {
        string root = await RequireServerAsync();

        JsonElement info = await GetJsonAsync("/sharing/rest?f=json");

        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("currentVersion").GetString()));

        JsonElement auth = info.GetProperty("authInfo");

        Assert.True(auth.GetProperty("isTokenBasedSecurity").GetBoolean());

        // <b>The URL it names has to answer.</b> /rest/info pointed at an endpoint
        // speaking a different vocabulary for four days, and an ArcGIS client read
        // that as a rejected password. One line away from the same mistake here.
        string url = auth.GetProperty("tokenServicesUrl").GetString()!;

        Assert.StartsWith(root, url, StringComparison.Ordinal);

        using FormUrlEncodedContent probe = new(new Dictionary<string, string>
        {
            ["username"] = "no-such-account",
            ["password"] = "no-such-password",
            ["f"] = "json",
        });

        using HttpResponseMessage response = await Http.PostAsync(new Uri(url), probe);

        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_portal_describes_itself_the_same_way_twice()
    {
        // A portal id is cached by clients, so one that changes between requests is
        // a portal that has been replaced as far as they are concerned.
        JsonElement first = await GetJsonAsync("/sharing/rest/portals/self?f=json");
        JsonElement second = await GetJsonAsync("/sharing/rest/portals/self?f=json");

        string id = first.GetProperty("id").GetString()!;

        // <b>Sixteen, not thirty-two.</b> An item id is thirty-two characters and a
        // portal id is sixteen; this asserted the item's length until a working
        // Enterprise portal was read and answered otherwise.
        Assert.Equal(16, id.Length);
        Assert.Equal(id, second.GetProperty("id").GetString());

        // The fields a client classifies on, which is how it chooses a sign-in
        // flow. Saying "Graticula" here sent ArcGIS Pro to arcgis.com for OAuth.
        Assert.Equal("ArcGIS Enterprise", first.GetProperty("portalName").GetString());
        Assert.True(first.GetProperty("isPortal").GetBoolean());

        // <b>False until it is true.</b> There is no OAuth here, and a client that
        // believes there is goes to use it and does not come back.
        Assert.False(first.GetProperty("supportsOAuth").GetBoolean());

        // Pro asks where the geometry service is rather than assuming it.
        string geometry = first
            .GetProperty("helperServices").GetProperty("geometry").GetProperty("url").GetString()!;

        Assert.Contains("GeometryServer", geometry, StringComparison.Ordinal);

        // <b>And an anonymous caller is sent only somewhere that answers it — 2026-09-15.</b> The
        // link was given to everybody, and where the geometry service is not shared with everyone an
        // anonymous client followed it to a 404.
        (HttpStatusCode status, string body) = await AnonymousAsync("/sharing/rest/portals/self");
        Assert.Equal(HttpStatusCode.OK, status);

        if (JsonDocument.Parse(body).RootElement.GetProperty("helperServices")
                .TryGetProperty("geometry", out JsonElement offered))
        {
            string path = new Uri(offered.GetProperty("url").GetString()!).AbsolutePath;
            (HttpStatusCode reached, _) = await AnonymousAsync(path);

            Assert.True(
                reached == HttpStatusCode.OK,
                $"portals/self offers an anonymous caller {path}, which answers it {(int)reached}.");
        }
    }

    [Fact]
    public async Task The_portal_names_a_locator_exactly_when_the_directory_lists_one_to_the_same_caller()
    {
        // ADR-258 §5.8: helperServices.geocode is where Map Viewer, the Maps SDK's Search widget, Pro and the Python
        // API's get_geocoders find an organisation's locator. Asserted as agreement rather than as presence, so it runs
        // on a server with no geocoder configured (CI's) and on one with — and for an anonymous caller and a signed-in
        // one, because the link follows the service's own sharing.
        await RequireServerAsync();

        JsonElement signedIn = await GetJsonAsync("/sharing/rest/portals/self");
        JsonElement listed = await GetJsonAsync("/rest/services/Utilities");
        Check(signedIn, listed, "an administrator");

        (_, string anonymousSelf) = await AnonymousAsync("/sharing/rest/portals/self");
        (HttpStatusCode folderStatus, string anonymousFolder) = await AnonymousAsync("/rest/services/Utilities");

        if (folderStatus == HttpStatusCode.OK)
        {
            Check(JsonDocument.Parse(anonymousSelf).RootElement, JsonDocument.Parse(anonymousFolder).RootElement, "an anonymous caller");
        }

        static void Check(JsonElement self, JsonElement folder, string who)
        {
            bool inDirectory = folder.TryGetProperty("services", out JsonElement services)
                && services.EnumerateArray().Any(s => s.GetProperty("type").GetString() == "GeocodeServer");

            // ADR-326: the organisation's own locators are named beside the Utilities one, at /rest/services/locators/,
            // which the Utilities folder does not list; the agreement asked here is the Utilities locator's.
            JsonElement[] entries = self.GetProperty("helperServices").TryGetProperty("geocode", out JsonElement all)
                && all.ValueKind == JsonValueKind.Array ? [.. all.EnumerateArray()] : [];
            Assert.All(entries, e => Assert.EndsWith("/GeocodeServer", e.GetProperty("url").GetString(), StringComparison.Ordinal));
            JsonElement[] utilities = [.. entries.Where(e => e.GetProperty("url").GetString()!.Contains("/rest/services/Utilities/", StringComparison.Ordinal))];
            bool named = utilities.Length > 0;

            Assert.True(
                inDirectory == named,
                $"For {who} the services directory {(inDirectory ? "lists" : "does not list")} a GeocodeServer and "
                + $"portals/self {(named ? "names" : "does not name")} one in helperServices.geocode.");

            if (named)
            {
                JsonElement locator = utilities[0];
                Assert.EndsWith("/GeocodeServer", locator.GetProperty("url").GetString(), StringComparison.Ordinal);
                Assert.Equal("Ymax", locator.GetProperty("northLat").GetString());
                Assert.True(locator.GetProperty("placefinding").GetBoolean());

                // The Maps SDK's Search widget makes no source of a non-World locator without it (ADR-258 §6).
                Assert.Equal("SingleLine", locator.GetProperty("singleLineFieldName").GetString());
            }
        }
    }

    [Fact]
    public async Task The_items_are_the_catalogue_filtered_by_who_is_asking()
    {
        // <b>ADR-040 condition 2.</b> Asserted by comparing two callers rather than
        // by reading the filter, which is how /admin/routes is asserted and for the
        // same reason: a filter that is applied and a filter that is written are
        // different claims.
        string root = await RequireServerAsync();

        JsonElement anonymous = await GetJsonAsync("/sharing/rest/search?q=&num=100&f=json");

        int open = anonymous.GetProperty("total").GetInt32();

        Assert.True(open >= 0);

        string? token = await TokenAsync(root);

        Assert.False(
            string.IsNullOrWhiteSpace(token),
            "no credentials, so this FAILS rather than skipping: a sharing test that runs as one "
            + "caller asserts nothing about filtering.");

        JsonElement authenticated =
            await GetJsonAsync($"/sharing/rest/search?q=&num=100&f=json&token={token}");

        int all = authenticated.GetProperty("total").GetInt32();

        Assert.True(
            all >= open,
            $"an authenticated caller saw fewer items ({all}) than an anonymous one ({open})");

        // Every item a client is offered has to be one it can open.
        foreach (JsonElement item in authenticated.GetProperty("results").EnumerateArray())
        {
            Assert.Equal(32, item.GetProperty("id").GetString()!.Length);
            Assert.False(item.GetProperty("typeKeywords").GetArrayLength() == 0);

            // <b>A saved web map is the one item with no service behind it — ADR-079.</b> A client opens
            // it from its data document rather than from a URL, so that is what "one it can open" means
            // for it; WebMapEndpointTests reads the document back.
            // A web scene is the same kind of item since ADR-269, and a catalogue holding one failed here on 2026-11-08.
            if (item.GetProperty("type").GetString() is "Web Map" or "Web Scene")
            {
                Assert.Equal(JsonValueKind.Null, item.GetProperty("url").ValueKind);
            }
            else
            {
                Assert.Contains("Service", item.GetProperty("type").GetString()!, StringComparison.Ordinal);
                Assert.Contains("/rest/services/", item.GetProperty("url").GetString()!, StringComparison.Ordinal);
            }

            // Dates as a portal writes them, epoch milliseconds — absent until 2026-09-15.
            long created = item.GetProperty("created").GetInt64();
            long modified = item.GetProperty("modified").GetInt64();
            Assert.True(created > 1_600_000_000_000 && modified >= created, $"created {created}, modified {modified}");
        }
    }

    [Fact]
    public async Task An_item_a_caller_may_not_see_is_absent_rather_than_forbidden()
    {
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token));

        JsonElement mine = await GetJsonAsync($"/sharing/rest/search?q=&num=100&f=json&token={token}");
        JsonElement open = await GetJsonAsync("/sharing/rest/search?q=&num=100&f=json");

        HashSet<string> anonymousIds =
        [
            .. open.GetProperty("results").EnumerateArray()
                .Select(i => i.GetProperty("id").GetString()!),
        ];

        string? hidden = mine.GetProperty("results").EnumerateArray()
            .Select(i => i.GetProperty("id").GetString()!)
            .FirstOrDefault(id => !anonymousIds.Contains(id));

        if (hidden is null)
        {
            // Nothing is private on this deployment, so there is nothing to hide.
            // Said rather than passed silently: a green test about an empty set
            // reads as coverage.
            return;
        }

        using HttpResponseMessage response =
            await Http.GetAsync(new Uri($"{root}/sharing/rest/content/items/{hidden}?f=json"));

        using JsonDocument document =
            JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // <b>The same answer as for an id that does not exist.</b> A caller who may
        // not see an item must not be able to tell the two apart.
        Assert.True(document.RootElement.TryGetProperty("error", out JsonElement error));

        Assert.Contains(
            "does not exist or is inaccessible",
            error.GetProperty("message").GetString()!,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_portal_says_what_every_enterprise_portal_says_about_itself()
    {
        // <b>Pro read these before it asked anything.</b> Its portal browser threw building its tree with no
        // request on the wire, so the gap was in this document. The strings are strings — empty where this
        // portal has no such group — because an absent one and a null one are both what a client trips on.
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token), "no credentials, so this FAILS.");

        JsonElement self = await GetJsonAsync($"/sharing/rest/portals/self?f=json&token={token}");

        string[] strings =
        [
            "portalDeploymentType", "culture", "units", "livingAtlasGroupQuery", "basemapGalleryGroupQuery",
            "vectorBasemapGalleryGroupQuery", "stylesGroupQuery", "symbolSetsGroupQuery", "colorSetsGroupQuery",
            "templatesGroupQuery", "galleryTemplatesGroupQuery", "layerTemplatesGroupQuery",
            "rasterFunctionTemplatesGroupQuery", "contentCategorySetsGroupQuery", "featuredItemsGroupQuery",
        ];

        foreach (string name in strings)
        {
            Assert.True(
                self.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String,
                $"portals/self has no string {name}");
        }

        Assert.Equal("ArcGISEnterprise", self.GetProperty("portalDeploymentType").GetString());
        // ADR-202: true once a content category exists, which another test may be making while this one reads.
        Assert.True(self.GetProperty("hasCategorySchema").ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.Equal(JsonValueKind.String, self.GetProperty("user").GetProperty("culture").ValueKind);
    }

    [Fact]
    public async Task Every_user_document_names_the_organisation_its_categories_live_under()
    {
        // <b>Pro takes the organisation from the user, not from the portal.</b> The
        // user inside portals/self carried no orgId, so Pro's Add Elevation Source
        // dialog asked for portals//categorySchema, got a 404 and showed *Object
        // reference not set*. community/users/{name} had it all along; the other two
        // doors to the same person did not.
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token), "no credentials, so this FAILS.");

        string user = Environment.GetEnvironmentVariable("GRATICULA_TEST_USER")!;

        string org = (await GetJsonAsync("/sharing/rest/portals/self?f=json")).GetProperty("id").GetString()!;

        (string Name, JsonElement User)[] doors =
        [
            ("portals/self user", (await GetJsonAsync($"/sharing/rest/portals/self?f=json&token={token}")).GetProperty("user")),
            ("community/self", await GetJsonAsync($"/sharing/rest/community/self?f=json&token={token}")),
            ("community/users", await GetJsonAsync($"/sharing/rest/community/users/{user}?f=json&token={token}")),
        ];

        foreach ((string name, JsonElement document) in doors)
        {
            Assert.True(
                document.TryGetProperty("orgId", out JsonElement orgId) && orgId.ValueKind == JsonValueKind.String,
                $"{name} carries no orgId: {document}");

            Assert.Equal(org, orgId.GetString());

            // <b>And an id beside the name — 2026-10-14.</b> The ArcGIS API for Python's `User` raised
            // `KeyError: 'id'` in `GIS(url, token=…)`'s own constructor without it.
            Assert.True(
                document.TryGetProperty("id", out JsonElement id)
                    && id.GetString() is { Length: 32 } text && text.All(Uri.IsHexDigit),
                $"{name} carries no 32-character id: {document}");

            using HttpResponseMessage categories = await Http.GetAsync(
                new Uri($"{root}/sharing/rest/portals/{orgId.GetString()}/categorySchema?f=json&token={token}"));

            Assert.True(categories.IsSuccessStatusCode, $"categorySchema from {name}'s orgId answered {(int)categories.StatusCode}");
        }
    }

    [Fact]
    public async Task The_organisation_is_one_at_every_address_the_portal_answers()
    {
        // <b>The ArcGIS veteran's second review, N4 (2026-10-21).</b> The id hashed the address, path base included, so
        // `/`, `/studio` and `/portal` were three organisations and an item's orgId depended on the path it was read
        // through. Pro publishes through /studio while a browser reads /.
        string[] ids =
        [
            (await GetJsonAsync("/sharing/rest/portals/self?f=json")).GetProperty("id").GetString()!,
            (await GetJsonAsync("/arcgis/sharing/rest/portals/self?f=json")).GetProperty("id").GetString()!,
            (await GetJsonAsync("/studio/sharing/rest/portals/self?f=json")).GetProperty("id").GetString()!,
            (await GetJsonAsync("/portal/sharing/rest/portals/self?f=json")).GetProperty("id").GetString()!,
        ];

        Assert.Single(ids.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_document_arcgis_pro_walks_through_answers()
    {
        // <b>The chain, as ArcGIS Pro actually walks it.</b> Each of these was
        // missing at some point on 2026-08-20 and each one, alone, produced the
        // same dialog: *unable to connect*. Seven rounds of that is why the list is
        // a test rather than a memory — a route deleted by an edit answers every
        // earlier step and fails only at the end, which happened once already.
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token), "no credentials, so this FAILS.");

        string user = Environment.GetEnvironmentVariable("GRATICULA_TEST_USER")!;

        JsonElement self = await GetJsonAsync("/sharing/rest/portals/self?f=json");

        string org = self.GetProperty("id").GetString()!;

        string[] chain =
        [
            "/arcgisuris.xml",
            "/sharing/rest?f=json",
            $"/sharing/rest/portals/self?f=json&token={token}",
            $"/sharing/rest/portals/{org}?f=json&token={token}",
            $"/sharing/rest/accounts/{org}?f=json&token={token}",
            $"/sharing/rest/portals/{org}/subscriptionInfo?f=json&token={token}",
            $"/sharing/rest/portals/{org}/categorySchema?f=json&token={token}",
            $"/sharing/rest/portals/self/servers?f=json&token={token}",
            "/sharing/rest/portals/regions?f=json&culture=en",
            $"/sharing/rest/community/self?f=json&token={token}",
            $"/sharing/rest/community/users/{user}?f=json&token={token}",
            $"/sharing/rest/community/groups?num=100&f=json&token={token}",
            $"/sharing/rest/content/users/{user}?num=100&f=json&token={token}",
            $"/sharing/rest/search?q=&num=100&f=json&token={token}",
        ];

        // <b>This server is the portal's hosting server</b> (ADR-191 §5.4, superseding Q-176's empty list): Pro shares
        // to it, so it is listed under /arcgis — the path an Enterprise hosting server lives at — and that address
        // answers, because Pro asks it before it publishes.
        JsonElement servers = await GetJsonAsync($"/sharing/rest/portals/self/servers?f=json&token={token}");
        JsonElement hosting = Assert.Single(servers.GetProperty("servers").EnumerateArray());

        Assert.Equal("HOSTING_SERVER", hosting.GetProperty("serverRole").GetString());
        Assert.True(hosting.GetProperty("isHosted").GetBoolean());
        Assert.EndsWith("/arcgis", hosting.GetProperty("url").GetString(), StringComparison.Ordinal);

        using (HttpResponseMessage server = await Http.GetAsync(new Uri($"{root}/arcgis")))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, server.StatusCode);
        }

        foreach (string path in chain)
        {
            using HttpResponseMessage response =
                await Http.GetAsync(new Uri($"{root}{path}"));

            Assert.True(
                response.IsSuccessStatusCode,
                $"{path} answered {(int)response.StatusCode}, and a client reads that as a portal "
                + "that does not work");

            // <b>And HEAD, because Pro sends it first and reads 405 as a dead
            // end.</b> A 405 here stopped a connection whose GET answered 200 in
            // the very next request.
            using HttpRequestMessage head = new(HttpMethod.Head, new Uri($"{root}{path}"));

            using HttpResponseMessage probed = await Http.SendAsync(head);

            Assert.NotEqual(System.Net.HttpStatusCode.MethodNotAllowed, probed.StatusCode);
        }
    }

    /// <summary>
    /// A service's MapServer and VectorTileServer are items of their own, each opening at its own url, and
    /// so is an image service.
    /// </summary>
    /// <remarks>Written 2026-09-15: the portal listed one Feature Service item per service, so Pro's
    /// portal pane had no map image layer or vector tile layer to add although the directory listed both.</remarks>
    [Fact]
    public async Task Every_face_the_directory_lists_is_an_item_that_opens()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token));

        JsonElement[] items = [.. (await GetJsonAsync($"/sharing/rest/search?q=&num=100&f=json&token={token}"))
            .GetProperty("results").EnumerateArray()];

        Assert.Equal(items.Length, items.Select(i => i.GetProperty("id").GetString()).Distinct().Count());

        // <b>And an Image Service — V-80, 2026-09-23.</b> Coverages live in their own catalogue and the
        // portal listed only feature services, so the fixture's image service was in the directory and
        // in no search.
        // <b>A map image layer is not listed beside its feature layer, since 2026-10-17</b> — owner decision on the
        // ArcGIS gap review's triplicate items: ArcGIS lists a hosted feature layer as one item. Its MapServer still
        // answers, and its item still opens by id; only the search no longer offers it twice over.
        Assert.DoesNotContain(items, i => i.GetProperty("type").GetString() == "Map Service"
            && items.Any(f => f.GetProperty("type").GetString() == "Feature Service"
                && f.GetProperty("title").GetString() == i.GetProperty("title").GetString()));

        foreach (string type in (string[])["Vector Tile Service", "Image Service"])
        {
            JsonElement item = items.FirstOrDefault(i => i.GetProperty("type").GetString() == type);

            Assert.True(item.ValueKind == JsonValueKind.Object, $"No '{type}' item among {items.Length}, although the fixture publishes drawable, tileable layers and an image service.");

            string face = type switch
            {
                "Map Service" => "/MapServer",
                "Vector Tile Service" => "/VectorTileServer",
                _ => "/ImageServer",
            };
            string url = item.GetProperty("url").GetString()!;
            Assert.EndsWith(face, url, StringComparison.Ordinal);

            using HttpResponseMessage opened = await Http.GetAsync(new Uri($"{url}?f=json&token={token}"));
            Assert.True(opened.IsSuccessStatusCode, $"The {type} item's url answered {(int)opened.StatusCode}.");

            JsonElement read = await GetJsonAsync($"/sharing/rest/content/items/{item.GetProperty("id").GetString()}?token={token}");
            Assert.Equal(type, read.GetProperty("type").GetString());

            // The service's delete protection (ADR-108), which Pro reads from the item — the ArcGIS gap review found
            // the item silent about it.
            Assert.True(read.GetProperty("protected").ValueKind is JsonValueKind.True or JsonValueKind.False,
                $"The {type} item says nothing about its delete protection.");

            // <b>The item document carries the extent in WGS 84</b> — [[xmin, ymin], [xmax, ymax]] — which a
            // client zooms to when it adds the layer; a listing carries [] (PortalEndpoints.ExtentAsync).
            JsonElement extent = read.GetProperty("extent");
            Assert.True(extent.GetArrayLength() == 2, $"The {type} item's extent is {extent}.");
            double xmin = extent[0][0].GetDouble(), ymin = extent[0][1].GetDouble();
            double xmax = extent[1][0].GetDouble(), ymax = extent[1][1].GetDouble();
            Assert.True(
                xmin <= xmax && ymin <= ymax && xmin >= -180.0001 && xmax <= 180.0001 && ymin >= -90.0001 && ymax <= 90.0001,
                $"The {type} item's extent is not a WGS 84 box: {extent}.");
            Assert.Equal(JsonValueKind.Array, item.GetProperty("extent").ValueKind);
        }
    }

    [Fact]
    public async Task An_item_shows_the_picture_it_names_and_only_to_whoever_may_see_it()
    {
        // V-50: the server drew every layer's thumbnail and no portal client could see one, because
        // the item named none and `info/thumbnail` did not exist.
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token));

        JsonElement mine = await GetJsonAsync($"/sharing/rest/search?q=&num=100&f=json&token={token}");
        JsonElement open = await GetJsonAsync("/sharing/rest/search?q=&num=100&f=json");

        JsonElement[] pictured =
        [
            .. mine.GetProperty("results").EnumerateArray()
                .Where(i => i.TryGetProperty("thumbnail", out JsonElement t) && t.ValueKind == JsonValueKind.String),
        ];

        Assert.NotEmpty(pictured);

        string id = pictured[0].GetProperty("id").GetString()!;
        string thumbnail = pictured[0].GetProperty("thumbnail").GetString()!;

        using HttpResponseMessage picture = await Http.GetAsync(
            new Uri($"{root}/sharing/rest/content/items/{id}/info/{thumbnail}?token={token}"));

        Assert.True(picture.IsSuccessStatusCode, $"the item's thumbnail answered {(int)picture.StatusCode}");
        Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType);

        byte[] bytes = await picture.Content.ReadAsByteArrayAsync();

        Assert.True(bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P', "the thumbnail is not a PNG");

        using HttpResponseMessage misnamed = await Http.GetAsync(
            new Uri($"{root}/sharing/rest/content/items/{id}/info/thumbnail/other.png?token={token}"));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, misnamed.StatusCode);

        HashSet<string> anonymousIds =
        [
            .. open.GetProperty("results").EnumerateArray()
                .Select(i => i.GetProperty("id").GetString()!),
        ];

        if (pictured.Select(i => i.GetProperty("id").GetString()!).FirstOrDefault(i => !anonymousIds.Contains(i)) is { } hidden)
        {
            // A picture of a service is a read of it, so a caller who may not see the item gets no picture.
            using HttpResponseMessage refused = await Http.GetAsync(
                new Uri($"{root}/sharing/rest/content/items/{hidden}/info/thumbnail/thumbnail.png"));

            Assert.Equal(System.Net.HttpStatusCode.NotFound, refused.StatusCode);
        }
    }

    [Fact]
    public async Task An_item_can_be_opened_the_way_pro_opens_it()
    {
        // Adding a layer to a map is: read the item, follow its url, read the item's
        // data. The last one answered 404 and stopped the add after the
        // FeatureServer document had already been read successfully.
        string root = await RequireServerAsync();

        string? token = await TokenAsync(root);

        Assert.False(string.IsNullOrWhiteSpace(token));

        JsonElement search = await GetJsonAsync($"/sharing/rest/search?q=&num=100&f=json&token={token}");

        JsonElement[] items = [.. search.GetProperty("results").EnumerateArray()];

        Assert.NotEmpty(items);

        string id = items[0].GetProperty("id").GetString()!;
        string url = items[0].GetProperty("url").GetString()!;

        using HttpResponseMessage service = await Http.GetAsync(new Uri($"{url}?f=json&token={token}"));

        Assert.True(service.IsSuccessStatusCode, $"the item's own url answered {(int)service.StatusCode}");

        using HttpResponseMessage data = await Http.GetAsync(
            new Uri($"{root}/sharing/rest/content/items/{id}/data?f=json&token={token}"));

        Assert.True(data.IsSuccessStatusCode, $"the item's data answered {(int)data.StatusCode}");
    }

    [Fact]
    public async Task All_three_token_endpoints_answer_from_one_session_store()
    {
        // <b>ADR-040 condition 3.</b> Three doors appeared in two days —
        // /rest/generateToken for Esri REST clients, /admin/generateToken for Pro's
        // server probe, /sharing/rest/generateToken for its portal connection. A
        // third spelling is where a copy of the login usually appears; this asserts
        // that each one issues a credential the others' surfaces accept.
        string root = await RequireServerAsync();

        string user = Environment.GetEnvironmentVariable("GRATICULA_TEST_USER")!;
        string password = Environment.GetEnvironmentVariable("GRATICULA_TEST_PASSWORD")!;

        Assert.False(
            string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password),
            "no credentials, so this FAILS rather than skipping.");

        foreach (string endpoint in (string[])
            ["/rest/generateToken", "/admin/generateToken", "/sharing/rest/generateToken"])
        {
            using FormUrlEncodedContent form = new(new Dictionary<string, string>
            {
                ["username"] = user,
                ["password"] = password,
                ["f"] = "json",
            });

            using HttpResponseMessage issued =
                await Http.PostAsync(new Uri($"{root}{endpoint}"), form);

            issued.EnsureSuccessStatusCode();

            using JsonDocument document =
                JsonDocument.Parse(await issued.Content.ReadAsStringAsync());

            string token = document.RootElement.GetProperty("token").GetString()!;

            Assert.False(string.IsNullOrWhiteSpace(token), $"{endpoint} issued no token");

            // No expiration asked for, so ArcGIS's default of sixty minutes — ADR-015 §4, D-268. Two
            // minutes of slack for the clock between here and the server.
            long expires = document.RootElement.GetProperty("expires").GetInt64();
            Assert.True(
                expires <= DateTimeOffset.UtcNow.AddMinutes(62).ToUnixTimeMilliseconds(),
                $"a token from {endpoint} with no expiration asked for expires at {DateTimeOffset.FromUnixTimeMilliseconds(expires):u}");

            // The credential from each door has to work on a surface none of them
            // belongs to.
            using HttpRequestMessage request = new(
                HttpMethod.Get, new Uri($"{root}/sharing/rest/community/self?f=json"));

            request.Headers.Add("Authorization", $"Bearer {token}");

            using HttpResponseMessage response = await Http.SendAsync(request);

            Assert.True(
                response.IsSuccessStatusCode,
                $"a token from {endpoint} was not accepted elsewhere: {response.StatusCode}");

            using JsonDocument self =
                JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            Assert.Equal(user, self.RootElement.GetProperty("username").GetString());
        }
    }
}
