using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// An anonymous read of an item it may not see is answered 403 <c>GWM_0003</c>, the same for an item that is not there —
/// ADR-321 §5.5.
/// </summary>
/// <remarks>
/// <b>Measured 2026-11-24 with Experience Builder Developer Edition 1.17</b>: a published experience on a private web
/// map, opened by somebody not signed in, was answered 400 <i>Item does not exist or is inaccessible</i> and drew
/// "Creating map failed" without offering sign-in. The Maps SDK offers it for an answer that says permission is missing.
/// </remarks>
[Collection("catalogue walk")]
public sealed class AnAnonymousReaderIsAskedToSignInTests : ArcGisClient
{
    [Fact]
    public async Task A_private_web_map_and_a_missing_one_answer_an_anonymous_reader_the_same_permission_refusal()
    {
        string root = await RequireServerAsync();
        string? administrator = await TokenAsync(root);
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        Assert.False(administrator is null || user is null, "No administrator credential.");

        string? made = null;

        try
        {
            using (HttpRequestMessage add = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{Uri.EscapeDataString(user!)}/addItem"))
            {
                add.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", administrator);
                add.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["type"] = "Web Map",
                    ["title"] = "zz_adr321 private map",
                    ["text"] = "{\"operationalLayers\":[],\"baseMap\":{\"baseMapLayers\":[],\"title\":\"none\"},\"version\":\"2.31\"}",
                    ["f"] = "json",
                });

                using HttpResponseMessage added = await Http.SendAsync(add);
                JsonElement body = JsonDocument.Parse(await added.Content.ReadAsStringAsync()).RootElement;
                Assert.True(body.TryGetProperty("id", out JsonElement id), $"addItem answered {body}");
                made = id.GetString();
            }

            string missing = Guid.NewGuid().ToString("N");

            foreach (string path in (string[])[
                         $"/sharing/rest/content/items/{made}", $"/sharing/rest/content/items/{made}/data",
                         $"/sharing/rest/content/items/{missing}", $"/sharing/rest/content/items/{missing}/data"])
            {
                (HttpStatusCode status, string raw) = await AnonymousAsync(path);
                JsonElement error = JsonDocument.Parse(raw).RootElement.GetProperty("error");

                Assert.True(status == HttpStatusCode.Forbidden && error.GetProperty("code").GetInt32() == 403,
                    $"{path} answered an anonymous reader {(int)status}: {raw}");
                Assert.Equal("GWM_0003", error.GetProperty("messageCode").GetString());
            }

            // A signed-in caller who may not see it is not helped by signing in again: the 400 stays.
            JsonElement signedIn = await GetJsonOrErrorAsync(root, administrator!, $"/sharing/rest/content/items/{missing}?f=json");
            Assert.Equal(400, signedIn.GetProperty("error").GetProperty("code").GetInt32());
        }
        finally
        {
            if (made is not null)
            {
                using HttpRequestMessage delete = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{Uri.EscapeDataString(user!)}/items/{made}/delete");
                delete.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", administrator);
                delete.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["f"] = "json" });
                using HttpResponseMessage _ = await Http.SendAsync(delete);
            }
        }
    }

    private async Task<JsonElement> GetJsonOrErrorAsync(string root, string token, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, root + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }
}
