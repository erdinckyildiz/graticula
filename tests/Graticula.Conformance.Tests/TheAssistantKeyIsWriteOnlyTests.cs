using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-346 §5.3: the assistant's key goes in and never comes out — the setting says only that one is set and how it
/// ends — and members see an assistant only while a provider and a key are set. No provider is called: a turn that
/// would reach one is not sent, and the refusals before it are what is checked.
/// </summary>
/// <remarks>Written 2026-12-12; the setting is ADR-348 §5.1's connections and places since the same day.</remarks>
[Collection("catalogue walk")]
public sealed class TheAssistantKeyIsWriteOnlyTests : ArcGisClient
{
    private const string Key = "sk-ant-conformance-only-0000wxyz";

    private async Task<(HttpStatusCode Status, string Body)> AnonymousAsync(HttpMethod method, string url, string? json)
    {
        using HttpRequestMessage request = new(method, url);

        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await Http.SendAsync(request);

        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_key_is_never_read_back_and_the_assistant_is_offered_only_while_it_is_on()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");

        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/assistant", token, null);
        Assert.True(readStatus == HttpStatusCode.OK, before);

        // A key cannot be read back, so a setting that has connections could not be put back: this runs only where it has none.
        if (JsonNode.Parse(before)!["connections"] is JsonArray { Count: > 0 })
        {
            return;
        }

        // ADR-348 §5.1: connections, and the place that uses one.
        static string Setting(string provider) => JsonSerializer.Serialize(new
        {
            connections = new[] { new { id = "conformance", name = "Conformance", provider, key = Key } },
            uses = new Dictionary<string, object> { ["chat"] = new { connection = "conformance" } },
        });

        try
        {
            (HttpStatusCode wrong, string wrongBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/assistant", token, Setting("gemini"));
            Assert.True(wrong == HttpStatusCode.BadRequest, wrongBody);

            (HttpStatusCode set, string setBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/assistant", token, Setting("anthropic"));
            Assert.True(set == HttpStatusCode.OK, setBody);
            JsonNode written = JsonNode.Parse(setBody)!["connections"]![0]!;
            Assert.True(written["keySet"]!.GetValue<bool>());
            Assert.Equal("wxyz", written["keyEnds"]!.GetValue<string>());
            Assert.DoesNotContain("conformance-only", setBody, StringComparison.Ordinal);

            (_, string readBack) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/assistant", token, null);
            Assert.DoesNotContain("conformance-only", readBack, StringComparison.Ordinal);
            Assert.Equal("claude-opus-5-5", JsonNode.Parse(readBack)!["uses"]!["chat"]!["modelInUse"]!.GetValue<string>());

            (HttpStatusCode mine, string mineBody) = await RequestAsync(HttpMethod.Get, $"{root}/content/assistant", token, null);
            Assert.True(mine == HttpStatusCode.OK, mineBody);
            Assert.True(JsonNode.Parse(mineBody)!["available"]!.GetValue<bool>(), mineBody);
            Assert.DoesNotContain("conformance-only", mineBody, StringComparison.Ordinal);

            (_, string anyoneBody) = await AnonymousAsync(HttpMethod.Get, $"{root}/content/assistant", null);
            Assert.False(JsonNode.Parse(anyoneBody)!["available"]!.GetValue<bool>(), anyoneBody);

            (HttpStatusCode anonymous, string anonymousBody) = await AnonymousAsync(HttpMethod.Post, $"{root}/content/assistant/turn",
                JsonSerializer.Serialize(new { message = "hello" }));
            Assert.True(anonymous == HttpStatusCode.Unauthorized, anonymousBody);

            // A change waiting for an answer, and a new message instead of one: refused before any provider is asked.
            string waiting = """
                {"conversation":[{"role":"user","text":"make a form"},
                  {"role":"assistant","calls":[{"id":"c1","name":"create_form","input":{"title":"x"}}],"provider":"anthropic"}],
                 "message":"never mind"}
                """;
            (HttpStatusCode conflict, string conflictBody) = await RequestAsync(HttpMethod.Post, $"{root}/content/assistant/turn", token, waiting);
            Assert.True(conflict == HttpStatusCode.Conflict, conflictBody);
            Assert.Contains("waiting for your answer", conflictBody, StringComparison.Ordinal);
        }
        finally
        {
            (HttpStatusCode off, string offBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/assistant", token,
                JsonSerializer.Serialize(new { connections = Array.Empty<object>(), uses = new Dictionary<string, object>() }));
            Assert.True(off == HttpStatusCode.OK, offBody);
            Assert.Empty(JsonNode.Parse(offBody)!["connections"]!.AsArray());
        }

        (_, string afterBody) = await RequestAsync(HttpMethod.Get, $"{root}/content/assistant", token, null);
        Assert.False(JsonNode.Parse(afterBody)!["available"]!.GetValue<bool>(), afterBody);
    }
}
