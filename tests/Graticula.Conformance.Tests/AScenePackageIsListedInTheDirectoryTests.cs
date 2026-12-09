using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// D-530: a scene layer package is a document served at <c>/rest/services/hosted/{id}/SceneServer</c> (ADR-269), and the
/// hosted folder of the services directory lists it as ArcGIS's directory names a service in a folder —
/// <c>{name: "hosted/{id}", type: "SceneServer"}</c> — to whoever its door opens for, and to nobody else (ADR-031
/// condition 2): its owner while private, an anonymous caller once it is shared with everyone. JSON and HTML.
/// </summary>
[Collection("catalogue walk")]
public sealed class AScenePackageIsListedInTheDirectoryTests : ArcGisClient
{
    [Fact]
    public async Task The_hosted_folder_lists_a_scene_service_to_whoever_its_door_opens_for()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");

        (HttpStatusCode made, string body) = await RequestAsync(HttpMethod.Post, $"{root}/content/scenes", token!,
            JsonSerializer.Serialize(new { service = "ci_buildings", folder = "hosted", layer = 0, heightField = "floors", heightScale = 3, title = "zz scene directory" }));
        Assert.True(made == HttpStatusCode.Created, $"Making a scene layer answered {(int)made}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        static bool Lists(JsonElement listing, string id) => listing.TryGetProperty("services", out JsonElement services)
            && services.EnumerateArray().Any(s => s.GetProperty("name").GetString() == $"hosted/{id}"
                && s.GetProperty("type").GetString() == "SceneServer");

        try
        {
            // The owner: listed, and the listed address opens.
            (_, string owned) = await RequestAsync(HttpMethod.Get, $"{root}/rest/services/hosted?f=json", token!, json: null);
            Assert.True(Lists(JsonDocument.Parse(owned).RootElement, id),
                "The owner's hosted folder does not list the scene service.");
            (HttpStatusCode door, _) = await RequestAsync(HttpMethod.Get, $"{root}/rest/services/hosted/{id}/SceneServer?f=json", token!, json: null);
            Assert.Equal(HttpStatusCode.OK, door);

            using (HttpRequestMessage page = new(HttpMethod.Get, $"{root}/rest/services/hosted?f=html"))
            {
                page.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage html = await Http.SendAsync(page);
                Assert.Contains($"/rest/services/hosted/{id}/SceneServer", await html.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            // A stranger: private, so neither listed nor opened.
            (_, string stranger) = await AnonymousAsync("/rest/services/hosted?f=json");
            Assert.False(Lists(JsonDocument.Parse(stranger).RootElement, id), "A private scene service was listed to an anonymous caller.");
            (HttpStatusCode closed, _) = await AnonymousAsync($"/rest/services/hosted/{id}/SceneServer?f=json");
            Assert.NotEqual(HttpStatusCode.OK, closed);

            // Shared with everyone: listed to the stranger, and the door opens for them too.
            (HttpStatusCode shared, string sharedBody) = await RequestAsync(HttpMethod.Put, $"{root}/content/documents/{id}", token!,
                JsonSerializer.Serialize(new { sharing = "public" }));
            Assert.True(shared == HttpStatusCode.OK, $"Sharing the scene layer answered {(int)shared}: {sharedBody}");
            (_, stranger) = await AnonymousAsync("/rest/services/hosted?f=json");
            Assert.True(Lists(JsonDocument.Parse(stranger).RootElement, id), "A scene service shared with everyone is not listed to an anonymous caller.");
            (HttpStatusCode open, _) = await AnonymousAsync($"/rest/services/hosted/{id}/SceneServer?f=json");
            Assert.Equal(HttpStatusCode.OK, open);
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/content/documents/{id}", token!, json: null);
        }
    }
}
