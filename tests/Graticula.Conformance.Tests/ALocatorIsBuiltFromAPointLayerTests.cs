using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A point-address locator built from an organisation's own layer — ADR-326: made through <c>POST /content/locators</c>
/// from a point layer and a field mapping, served as a GeocodeServer at <c>/rest/services/locators/{id}</c>, private
/// until shared, named in portals/self's <c>helperServices.geocode</c> for those who can read it, and refusing the
/// documented parameters it does not implement by name.
/// </summary>
/// <remarks>
/// The addresses are invented (no point is anyone's home). The test makes its own layer and locator and removes both,
/// so it runs on any fixture.
/// </remarks>
[Collection("catalogue walk")]
public sealed class ALocatorIsBuiltFromAPointLayerTests : ArcGisClient
{
    private static readonly string[] Fields = ["kapi", "sokak", "mahalle", "ilce", "il", "unit"];

    private static readonly string[] Scopes = ["private", "group", "organization", "allorganizations", "public"];

    private static readonly (string No, string Street, string Nbhd, string District, string City, string? Unit, double X, double Y)[] Points =
    [
        ("12", "Lale Sokak", "Gülbahçe Mahallesi", "Çankaya", "Ankara", null, 32.8541, 39.9101),
        ("14", "Lale Sokak", "Gülbahçe Mahallesi", "Çankaya", "Ankara", null, 32.8543, 39.9102),
        ("3", "Işıklı Caddesi", "Gülbahçe Mahallesi", "Çankaya", "Ankara", null, 32.8561, 39.9123),
        ("5", "Işıklı Caddesi", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "Daire 4", 32.8563, 39.9124),
        ("41", "Üzümlü Caddesi", "Söğütlü Mahallesi", "Kadıköy", "İstanbul", null, 29.0301, 40.9901),
        ("221", "Maple Street", "", "Riverside", "Ashford Vale", null, -1.5101, 52.4101),
        ("10", "Fifth Avenue", "", "Riverside", "Ashford Vale", null, -1.5121, 52.4121),
    ];

    private async Task<(HttpStatusCode Status, JsonElement Body)> FormAsync(string url, string? token, params (string Key, string Value)[] form)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(form.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))),
        };

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        return (response.StatusCode, JsonDocument.Parse(body).RootElement.Clone());
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string url, string? token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        return (response.StatusCode, JsonDocument.Parse(body).RootElement.Clone());
    }

    [Fact]
    public async Task A_locator_is_made_from_a_point_layer_answers_every_operation_and_is_listed_by_the_portal()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";

        string layer = "zz_addresses_" + Guid.NewGuid().ToString("N")[..8];
        (HttpStatusCode defined, string design) = await RequestAsync(HttpMethod.Post, $"{root}/admin/hosted/define", token!,
            JsonSerializer.Serialize(new
            {
                name = layer,
                geometryType = "Point",
                fields = Fields.Select(n => new { name = n, type = "text", nullable = true }),
            }));
        Assert.True(defined == HttpStatusCode.Created, $"Defining a layer answered {(int)defined}: {design}");

        string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
        string[] parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? id = null;

        try
        {
            string adds = JsonSerializer.Serialize(Points.Select(p => new
            {
                geometry = new { x = p.X, y = p.Y, spatialReference = new { wkid = 4326 } },
                attributes = new { kapi = p.No, sokak = p.Street, mahalle = p.Nbhd, ilce = p.District, il = p.City, unit = p.Unit },
            }));
            (HttpStatusCode added, JsonElement edits) = await FormAsync($"{root}{feature}/applyEdits", token, ("adds", adds), ("f", "json"));
            Assert.True(added == HttpStatusCode.OK && edits.GetProperty("addResults").GetArrayLength() == Points.Length, $"applyEdits: {edits}");

            // The layer listing names each layer's geometry type, so Studio lists point layers from one read.
            (HttpStatusCode listed, string layers) = await RequestAsync(HttpMethod.Get, $"{root}/admin/layers", token!, json: null);
            Assert.True(listed == HttpStatusCode.OK, $"/admin/layers answered {(int)listed}");
            JsonElement row = JsonDocument.Parse(layers).RootElement.GetProperty("layers").EnumerateArray()
                .Single(l => l.GetProperty("name").GetString() == layer);
            Assert.Equal("esriGeometryPoint", row.GetProperty("geometryType").GetString());

            // A field that is not the layer's is refused before anything is made.
            (HttpStatusCode wrong, string why) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators", token!,
                JsonSerializer.Serialize(new { title = "zz wrong", folder = parts[2], service = parts[3], layer = int.Parse(parts[5], System.Globalization.CultureInfo.InvariantCulture), fields = new Dictionary<string, string> { ["street"] = "no_such_field", ["houseNumber"] = "kapi" } }));
            Assert.True(wrong == HttpStatusCode.BadRequest, $"A missing field answered {(int)wrong}: {why}");
            Assert.Contains("no_such_field", why, StringComparison.Ordinal);

            (HttpStatusCode made, string created) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators", token!,
                JsonSerializer.Serialize(new
                {
                    title = $"zz locator {layer}",
                    folder = parts[2],
                    service = parts[3],
                    layer = int.Parse(parts[5], System.Globalization.CultureInfo.InvariantCulture),
                    fields = new Dictionary<string, string>
                    {
                        ["houseNumber"] = "kapi", ["street"] = "sokak", ["neighborhood"] = "mahalle",
                        ["district"] = "ilce", ["city"] = "il", ["unit"] = "unit",
                    },
                }));
            Assert.True(made == HttpStatusCode.Created, $"Making a locator answered {(int)made}: {created}");
            id = JsonDocument.Parse(created).RootElement.GetProperty("locator").GetProperty("id").GetString()!;
            string url = $"{root}/rest/services/locators/{id}/GeocodeServer";

            // Private until shared: the anonymous caller is not told it exists.
            (HttpStatusCode hidden, JsonElement refused) = await GetAsync($"{url}/findAddressCandidates?SingleLine=Lale+Sokak+12&f=json", null);
            Assert.False(refused.TryGetProperty("candidates", out _), $"An anonymous caller was answered by a private locator: {refused}");
            Assert.NotEqual(HttpStatusCode.OK, hidden);

            (_, JsonElement service) = await GetAsync($"{url}?f=json", token);
            Assert.Contains(service.GetProperty("capabilities").GetString()!.Split(','), c => c == "Geocode");
            Assert.Contains(service.GetProperty("candidateFields").EnumerateArray(), f => f.GetProperty("name").GetString() == "Addr_type");

            // A misspelt, folded, abbreviated query finds the point, scored out of a hundred.
            (_, JsonElement found) = await GetAsync($"{url}/findAddressCandidates?SingleLine={Uri.EscapeDataString("lale sk no 12 gulbahce cankaya ankara")}&outFields=*&f=json", token);
            JsonElement first = found.GetProperty("candidates")[0];
            Assert.Equal("PointAddress", first.GetProperty("attributes").GetProperty("Addr_type").GetString());
            Assert.Equal("12", first.GetProperty("attributes").GetProperty("AddNum").GetString());
            Assert.True(first.GetProperty("score").GetDouble() >= 90, $"Score {first.GetProperty("score")} for an exact address.");
            Assert.Equal(32.8541, first.GetProperty("location").GetProperty("x").GetDouble(), 4);

            (_, JsonElement english) = await GetAsync($"{url}/findAddressCandidates?SingleLine={Uri.EscapeDataString("221 Mapel St, Ashford Vale")}&outFields=Match_addr,Addr_type&f=json", token);
            Assert.Equal("221 Maple Street, Riverside, Ashford Vale",
                english.GetProperty("candidates")[0].GetProperty("attributes").GetProperty("Match_addr").GetString());

            // suggest, and the suggestion's magicKey finding the same thing.
            (_, JsonElement suggested) = await GetAsync($"{url}/suggest?text=uzum&f=json", token);
            JsonElement suggestion = suggested.GetProperty("suggestions")[0];
            Assert.Contains("Üzümlü", suggestion.GetProperty("text").GetString(), StringComparison.Ordinal);
            (_, JsonElement byKey) = await GetAsync(
                $"{url}/findAddressCandidates?SingleLine={Uri.EscapeDataString(suggestion.GetProperty("text").GetString()!)}&magicKey={suggestion.GetProperty("magicKey").GetString()}&f=json", token);
            Assert.True(byKey.GetProperty("candidates").GetArrayLength() >= 1, $"magicKey found nothing: {byKey}");

            // reverseGeocode answers the nearest point.
            (_, JsonElement reverse) = await GetAsync($"{url}/reverseGeocode?location=32.85631,39.91241&f=json", token);
            Assert.Equal("5", reverse.GetProperty("address").GetProperty("AddNum").GetString());
            Assert.Equal("Daire 4", reverse.GetProperty("address").GetProperty("SubAddr").GetString());

            // geocodeAddresses, with a row that matches nothing answered U.
            string records = JsonSerializer.Serialize(new
            {
                records = new object[]
                {
                    new { attributes = new { OBJECTID = 1, SingleLine = "Işıklı Cad 3, Çankaya" } },
                    new { attributes = new { OBJECTID = 2, Address = "Fifth Ave 10", City = "Ashford Vale" } },
                    new { attributes = new { OBJECTID = 3, SingleLine = "qqqq zzzz" } },
                },
            });
            (_, JsonElement batch) = await FormAsync($"{url}/geocodeAddresses", token, ("addresses", records), ("f", "json"));
            JsonElement[] rows = batch.GetProperty("locations").EnumerateArray().OrderBy(l => l.GetProperty("attributes").GetProperty("ResultID").GetInt32()).ToArray();
            Assert.Equal(["M", "M", "U"], rows.Select(r => r.GetProperty("attributes").GetProperty("Status").GetString()));

            // A documented parameter it does not implement is refused by name.
            (HttpStatusCode refusedStatus, JsonElement refusal) = await GetAsync($"{url}/findAddressCandidates?SingleLine=Lale&sourceCountry=TUR&f=json", token);
            Assert.Equal(HttpStatusCode.BadRequest, refusedStatus);
            Assert.Contains("sourceCountry", refusal.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            // The owner's portals/self names it after whatever was there before.
            (_, JsonElement self) = await GetAsync($"{root}/sharing/rest/portals/self?f=json", token);
            string[] named = self.GetProperty("helperServices").GetProperty("geocode").EnumerateArray().Select(g => g.GetProperty("url").GetString()!).ToArray();
            Assert.Contains(named, u => u.EndsWith($"/rest/services/locators/{id}/GeocodeServer", StringComparison.Ordinal));

            (_, JsonElement anonymousSelf) = await GetAsync($"{root}/sharing/rest/portals/self?f=json", null);
            // A server with no Photon and no locator shared publicly writes no `geocode` entry at all, which is the CI fixture.
            if (anonymousSelf.GetProperty("helperServices").TryGetProperty("geocode", out JsonElement anonymousGeocode))
            {
                Assert.DoesNotContain(anonymousGeocode.EnumerateArray(),
                    g => g.GetProperty("url").GetString()!.Contains(id, StringComparison.Ordinal));
            }

            // D-528: a file put in its place through the portal's update is refused, and it is still a locator.
            using (MultipartFormDataContent upload = new())
            {
                upload.Add(new StringContent("json"), "f");
                upload.Add(new ByteArrayContent("%PDF-1.4 %%EOF"u8.ToArray()), "file", "replacement.pdf");
                using HttpRequestMessage update = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{id}/update") { Content = upload };
                update.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage updated = await Http.SendAsync(update);
                string said = await updated.Content.ReadAsStringAsync();
                Assert.Contains("locator has no file to replace", said, StringComparison.Ordinal);
            }

            (_, JsonElement still) = await GetAsync($"{root}/sharing/rest/content/items/{id}?f=json", token);
            Assert.Equal("Geocoding Service", still.GetProperty("type").GetString());

            // D-528: the definition is changed in place — the unit no longer mapped, a new title — and the same URL answers
            // from the rebuilt index; a field the layer lacks is refused and changes nothing; a stranger is not told it exists.
            var changedFields = new Dictionary<string, string>
            {
                ["houseNumber"] = "kapi", ["street"] = "sokak", ["neighborhood"] = "mahalle", ["district"] = "ilce", ["city"] = "il",
            };
            int layerIndex = int.Parse(parts[5], System.Globalization.CultureInfo.InvariantCulture);
            (HttpStatusCode refusedEdit, string refusedWhy) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators/{id}", token!,
                JsonSerializer.Serialize(new { folder = parts[2], service = parts[3], layer = layerIndex, fields = new Dictionary<string, string> { ["street"] = "nope", ["houseNumber"] = "kapi" } }));
            Assert.True(refusedEdit == HttpStatusCode.BadRequest, $"An edit naming a missing field answered {(int)refusedEdit}: {refusedWhy}");
            (HttpStatusCode strangerEdit, _) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators/{id}", null!,
                JsonSerializer.Serialize(new { folder = parts[2], service = parts[3], layer = layerIndex, fields = changedFields }));
            Assert.NotEqual(HttpStatusCode.OK, strangerEdit);
            (HttpStatusCode edited, string editedBody) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators/{id}", token!,
                JsonSerializer.Serialize(new { title = $"zz locator {layer} renamed", folder = parts[2], service = parts[3], layer = layerIndex, fields = changedFields }));
            Assert.True(edited == HttpStatusCode.OK, $"Changing the locator answered {(int)edited}: {editedBody}");
            JsonElement editedLocator = JsonDocument.Parse(editedBody).RootElement.GetProperty("locator");
            Assert.Equal(id, editedLocator.GetProperty("id").GetString());
            Assert.False(editedLocator.GetProperty("fields").TryGetProperty("unit", out _), $"The unit is still mapped: {editedLocator}");
            Assert.Equal(Points.Length, editedLocator.GetProperty("index").GetProperty("points").GetInt32());
            (_, JsonElement renamed) = await GetAsync($"{root}/sharing/rest/content/items/{id}?f=json", token);
            Assert.Equal($"zz locator {layer} renamed", renamed.GetProperty("title").GetString());
            Assert.Equal("Geocoding Service", renamed.GetProperty("type").GetString());
            (_, JsonElement afterEdit) = await GetAsync($"{url}/reverseGeocode?location=32.85631,39.91241&f=json", token);
            Assert.Equal("5", afterEdit.GetProperty("address").GetProperty("AddNum").GetString());
            Assert.True(!afterEdit.GetProperty("address").TryGetProperty("SubAddr", out JsonElement unitAfter) || string.IsNullOrEmpty(unitAfter.GetString()),
                $"The unit is still answered after it was unmapped: {afterEdit}");

            // D-529: the services directory lists it in the locators folder, and names that folder at its root, to whoever
            // may read it — its owner now, and the anonymous caller only once it is shared with everyone (below).
            (_, JsonElement rootListing) = await GetAsync($"{root}/rest/services?f=json", token);
            Assert.Contains(rootListing.GetProperty("folders").EnumerateArray(), f => f.GetString() == "locators");
            (HttpStatusCode folderStatus, JsonElement folderListing) = await GetAsync($"{root}/rest/services/locators?f=json", token);
            Assert.True(folderStatus == HttpStatusCode.OK, $"/rest/services/locators answered {(int)folderStatus}: {folderListing}");
            Assert.Contains(folderListing.GetProperty("services").EnumerateArray(),
                s => s.GetProperty("name").GetString() == $"locators/{id}" && s.GetProperty("type").GetString() == "GeocodeServer");
            (_, JsonElement strangerFolder) = await GetAsync($"{root}/rest/services/locators?f=json", null);
            Assert.False(strangerFolder.TryGetProperty("services", out JsonElement strangerSees)
                && strangerSees.EnumerateArray().Any(s => s.GetProperty("name").GetString() == $"locators/{id}"),
                $"A private locator was listed to an anonymous caller: {strangerFolder}");
            // D-529: to its owner, who its source layer is shared with, so Studio can say who the locator answers that the
            // layer does not.
            (_, JsonElement definition) = await GetAsync($"{root}/content/locators/{id}", token);
            JsonElement sourceSharing = definition.GetProperty("sourceSharing");
            Assert.Contains(sourceSharing.GetProperty("sharing").GetString(), Scopes);
            Assert.Equal(JsonValueKind.Array, sourceSharing.GetProperty("groups").ValueKind);
            Assert.True(sourceSharing.GetProperty("mayManage").GetBoolean(), "The layer's owner was not told they may share it.");

            // The layer's own page lists what is built from it (Used by): the locators of one service, with their source.
            (_, JsonElement usedBy) = await GetAsync($"{root}/content/locators?source={Uri.EscapeDataString($"{parts[2]}/{parts[3]}")}", token);
            JsonElement user0 = Assert.Single(usedBy.GetProperty("locators").EnumerateArray(), l => l.GetProperty("id").GetString() == id);
            Assert.Equal(parts[3], user0.GetProperty("source").GetProperty("service").GetString());
            (_, JsonElement usedByOther) = await GetAsync($"{root}/content/locators?source=hosted%2Fzz_no_such_layer", token);
            Assert.DoesNotContain(usedByOther.GetProperty("locators").EnumerateArray(), l => l.GetProperty("id").GetString() == id);
            using (HttpRequestMessage page = new(HttpMethod.Get, $"{root}/rest/services/locators?f=html"))
            {
                page.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage html = await Http.SendAsync(page);
                Assert.Contains($"/rest/services/locators/{id}/GeocodeServer", await html.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            // Shared with everyone, the anonymous caller is answered.
            (HttpStatusCode shared, JsonElement share) = await FormAsync($"{root}/sharing/rest/content/users/{user}/items/{id}/share", token, ("everyone", "true"), ("f", "json"));
            Assert.True(shared == HttpStatusCode.OK, $"share: {share}");
            (HttpStatusCode open, JsonElement opened) = await GetAsync($"{url}/findAddressCandidates?SingleLine=Lale+Sokak+14&f=json", null);
            Assert.True(open == HttpStatusCode.OK && opened.GetProperty("candidates").GetArrayLength() > 0, $"Shared, anonymous: {opened}");
            (_, JsonElement openFolder) = await GetAsync($"{root}/rest/services/locators?f=json", null);
            Assert.Contains(openFolder.GetProperty("services").EnumerateArray(), s => s.GetProperty("name").GetString() == $"locators/{id}");
        }
        finally
        {
            if (id is not null)
            {
                await FormAsync($"{root}/sharing/rest/content/users/{user}/items/{id}/delete", token, ("f", "json"));
            }

            await RequestAsync(HttpMethod.Delete, $"{root}/admin/featureservices/{parts[3]}?folder={parts[2]}&drop=true", token!, json: null);
        }
    }
}
