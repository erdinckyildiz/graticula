using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A refusal of a caller signed in by <c>X-Esri-Authorization</c> is HTTP 200 with the code in the body, as ArcGIS
/// answers it; every other caller keeps the status it had — ADR-329, D-563.
/// </summary>
/// <remarks>
/// The ArcGIS API for Python sends any 400–499 again without its token, so a member's refusal came back as the refusal
/// of an anonymous request: <i>User does not exist</i> for an item update, <i>sign in</i> for an analysis.
/// </remarks>
[Collection("catalogue walk")]
public sealed class ASignedInArcGisRefusalIsAnAnswerTests : ArcGisClient
{
    private static readonly string NoItem = new('0', 32);

    private async Task<(int Status, int? Code)> AskAsync(
        string root, HttpMethod method, string path, string? token, bool esriHeader, IDictionary<string, string>? form = null)
    {
        using HttpRequestMessage request = new(method, new Uri(root + path));

        if (token is not null)
        {
            if (esriHeader)
            {
                request.Headers.Add("X-Esri-Authorization", $"Bearer {token}");
            }
            else
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
        }

        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        int? code = null;

        try
        {
            if (JsonDocument.Parse(body).RootElement is { ValueKind: JsonValueKind.Object } root1
                && root1.TryGetProperty("error", out JsonElement error)
                && error.TryGetProperty("code", out JsonElement c))
            {
                code = c.GetInt32();
            }
        }
        catch (JsonException)
        {
        }

        return ((int)response.StatusCode, code);
    }

    private static IEnumerable<(HttpMethod Method, string Path, Dictionary<string, string>? Form)> Refusals(string editable) =>
    [
        (HttpMethod.Get, $"/sharing/rest/content/items/{NoItem}?f=json", null),
        (HttpMethod.Get, "/sharing/rest/portals/self/no_such_thing_d563?f=json", null),
        (HttpMethod.Get, $"/rest/services/{editable}/FeatureServer/0/query?where=no_such_field_d563%3D1&f=json", null),
        (HttpMethod.Post, "/rest/services/System/SpatialAnalysisTools/GPServer/AggregatePoints/submitJob",
            new() { ["f"] = "json", ["pointLayer"] = "not a layer" }),
        (HttpMethod.Post, $"/rest/admin/services/{editable}/FeatureServer/addToDefinition",
            new() { ["f"] = "json", ["addToDefinition"] = "not json" }),
    ];

    [Fact]
    public async Task A_member_signed_in_by_the_esri_header_reads_the_refusal_in_a_200()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException(
            $"{UserVariable} and {PasswordVariable} are not set, so this test FAILS rather than skips.");
        string editable = Environment.GetEnvironmentVariable("GRATICULA_TEST_EDITABLE") ?? "hosted/ci_editable";

        foreach ((HttpMethod method, string path, Dictionary<string, string>? form) in Refusals(editable))
        {
            (int status, int? code) = await AskAsync(root, method, path, token, esriHeader: true, form);

            Assert.True(status == 200, $"{method} {path} answered HTTP {status} to a member signed in by X-Esri-Authorization.");
            Assert.True(code is >= 400 and <= 499, $"{method} {path} answered 200 with no refusal in its body (code {code}).");

            // Studio's channel and its response.ok keep the status: the same request by Authorization: Bearer.
            (int studio, int? studioCode) = await AskAsync(root, method, path, token, esriHeader: false, form);

            Assert.True(studio is >= 400 and <= 499, $"{method} {path} answered HTTP {studio} to a bearer header.");
            Assert.Equal(code, studioCode);
        }
    }

    [Fact]
    public async Task A_caller_with_no_identity_keeps_its_status_and_writes_nothing()
    {
        string root = await RequireServerAsync();
        string editable = Environment.GetEnvironmentVariable("GRATICULA_TEST_EDITABLE") ?? "hosted/ci_editable";

        // The Maps SDK's sign-in prompt (ADR-321 §5.5): an anonymous read of an item it may not see is 403 GWM_0003.
        (int item, int? itemCode) = await AskAsync(
            root, HttpMethod.Get, $"/sharing/rest/content/items/{NoItem}?f=json", null, esriHeader: false);
        Assert.Equal(403, item);
        Assert.Equal(403, itemCode);

        // A write with no identity is refused with its status, with or without an Esri header that names no session.
        Dictionary<string, string> adds = new()
        {
            ["f"] = "json",
            ["adds"] = "[{\"attributes\":{},\"geometry\":{\"x\":0,\"y\":0,\"spatialReference\":{\"wkid\":4326}}}]",
        };

        (int anonymous, _) = await AskAsync(
            root, HttpMethod.Post, $"/rest/services/{editable}/FeatureServer/0/applyEdits", null, esriHeader: false, adds);
        Assert.True(anonymous is >= 400 and <= 499, $"An anonymous applyEdits answered HTTP {anonymous}.");

        (int forged, int? forgedCode) = await AskAsync(
            root, HttpMethod.Post, $"/rest/services/{editable}/FeatureServer/0/applyEdits", "not-a-session-d563", esriHeader: true, adds);
        Assert.Equal(498, forged);
        Assert.Equal(498, forgedCode);
    }
}
