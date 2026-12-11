using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-344 condition 2: tagging a toolbox <c>mcp</c> lists its tasks as tools for a member who can see it and not for one
/// who cannot; calling one runs it; removing the tag removes it.
/// </summary>
/// <remarks>
/// <para>
/// The toolbox is run as <c>AToolboxIsPublishedAndRunTests</c> runs one: fenced on CI, and on a Windows fixture only with
/// <c>Graticula:Tools:UnsafeUnfenced</c>. Its one tool takes a number and answers it doubled, so the run needs no layer.
/// </para>
/// <para>Written 2026-12-11.</para>
/// </remarks>
[Collection("catalogue walk")]
public sealed class AToolboxTaggedMcpIsAToolTests : ArcGisClient
{
    private const string Toolbox = """
        import grapy as arcpy

        class Toolbox:
            def __init__(self):
                self.label = "Twice tools"
                self.tools = [Twice]

        class Twice:
            def __init__(self):
                self.label = "Twice"
                self.description = "A number, doubled."

            def getParameterInfo(self):
                return [arcpy.Parameter(name="n", displayName="Number", datatype="GPLong"),
                        arcpy.Parameter(name="twice", displayName="Twice", datatype="GPLong", direction="Output", parameterType="Derived")]

            def execute(self, parameters, messages):
                parameters[1].value = int(parameters[0].value) * 2
        """;

    private const string Password = "Zz-mcp-toolbox-member-9!";

    private static readonly string[] FieldAndMcp = ["field", "mcp"];

    private static readonly string[] FieldOnly = ["field"];

    private static readonly string[] McpOnly = ["mcp"];

    private int _id;

    [Fact]
    public async Task A_toolbox_tagged_mcp_is_a_tool_for_whoever_can_run_it_and_only_while_it_is_tagged()
    {
        string root = await RequireServerAsync();
        string admin = (await TokenAsync(root))!;
        string run = Guid.NewGuid().ToString("N")[..8];
        string toolbox = "zz_mcp_tb_" + run;
        string member = "zz_mcp_tb_user_" + run;
        string tool = $"{toolbox}__twice";

        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", admin, null);
        Assert.True(readStatus == HttpStatusCode.OK, $"Reading the MCP setting answered {(int)readStatus}: {before}");
        JsonNode was = JsonNode.Parse(before)!;
        (HttpStatusCode on, string onBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin,
            JsonSerializer.Serialize(new { enabled = true, edit = true, admin = false }));
        Assert.True(on == HttpStatusCode.OK, $"Turning MCP on answered {(int)on}: {onBody}");

        using MultipartFormDataContent upload = new()
        {
            { new StringContent(toolbox), "name" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(Toolbox)), "file", "twice.pyt" },
        };
        using HttpRequestMessage publish = new(HttpMethod.Post, new Uri($"{root}/content/toolboxes")) { Content = upload };
        publish.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        using HttpResponseMessage published = await Http.SendAsync(publish);
        Assert.True((int)published.StatusCode == 201, $"Publishing answered {(int)published.StatusCode}: {await published.Content.ReadAsStringAsync()}");

        await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{member}?deleteOwned=true", admin, null);

        try
        {
            string token = await NewMemberAsync(root, admin, member);

            // ---- untagged: nobody is offered it
            Assert.DoesNotContain(tool, await ListedAsync(root, admin));

            // ---- tagged, and private to its owner: the owner is offered it, a member who cannot run it is not
            (HttpStatusCode tagged, string taggedBody) = await RequestAsync(HttpMethod.Put, $"{root}/content/toolboxes/{toolbox}/tags", admin,
                JsonSerializer.Serialize(new { tags = FieldAndMcp }));
            Assert.True(tagged == HttpStatusCode.OK, $"Tagging answered {(int)tagged}: {taggedBody}");
            Assert.Equal(["field", "mcp"], JsonNode.Parse(taggedBody)!["tags"]!.AsArray().Select(t => t!.GetValue<string>()));

            Assert.Contains(tool, await ListedAsync(root, admin));
            Assert.DoesNotContain(tool, await ListedAsync(root, token));

            JsonObject refused = await RpcAsync(root, token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = new JsonObject { ["n"] = 1 } });
            Assert.True(refused["error"] is JsonObject, $"A member who cannot see the toolbox called its tool: {refused}");

            // ---- shared with the organization: the member is offered it, with its parameter as a schema, and a call runs it
            (HttpStatusCode shared, string sharedBody) = await RequestAsync(HttpMethod.Put, $"{root}/content/toolboxes/{toolbox}/sharing", admin,
                JsonSerializer.Serialize(new { sharing = "organization" }));
            Assert.True(shared == HttpStatusCode.OK, $"Sharing answered {(int)shared}: {sharedBody}");

            JsonObject listing = await RpcAsync(root, token, "tools/list");
            JsonObject described = listing["result"]!["tools"]!.AsArray().OfType<JsonObject>().Single(t => t["name"]!.GetValue<string>() == tool);
            Assert.Equal("integer", described["inputSchema"]!["properties"]!["n"]!["type"]!.GetValue<string>());
            Assert.False(described["annotations"]!["readOnlyHint"]!.GetValue<bool>());

            // ---- condition 1's toolbox leg: the same task described by describe_gp_task, as any GP task is
            JsonNode about = await CallAsync(root, token, "describe_gp_task", new JsonObject { ["service"] = $"Tools/{toolbox}", ["task"] = "Twice" });
            Assert.Contains(about["parameters"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "n");

            JsonNode answer = await CallAsync(root, token, tool, new JsonObject { ["n"] = 21 });

            if (answer["jobId"]?.GetValue<string>() is { } job)
            {
                for (int i = 0; i < 240 && answer["jobStatus"]?.GetValue<string>() is not ("esriJobSucceeded" or "esriJobFailed" or "esriJobCancelled"); i++)
                {
                    await Task.Delay(500);
                    answer = await CallAsync(root, token, "gp_job_status", new JsonObject
                    {
                        ["service"] = $"Tools/{toolbox}", ["task"] = "Twice", ["jobId"] = job,
                    });
                }

                Assert.True(answer["jobStatus"]?.GetValue<string>() == "esriJobSucceeded", $"The run did not succeed: {answer}");
            }

            Assert.Contains("42", answer.ToJsonString(), StringComparison.Ordinal);

            // ---- the tag taken off: the tool is gone on the next listing, for its owner too
            (HttpStatusCode untagged, string untaggedBody) = await RequestAsync(HttpMethod.Put, $"{root}/content/toolboxes/{toolbox}/tags", admin,
                JsonSerializer.Serialize(new { tags = FieldOnly }));
            Assert.True(untagged == HttpStatusCode.OK, $"Untagging answered {(int)untagged}: {untaggedBody}");
            Assert.DoesNotContain(tool, await ListedAsync(root, admin));
            Assert.DoesNotContain(tool, await ListedAsync(root, token));

            // ---- and tags are its owner's to set
            (HttpStatusCode notTheirs, _) = await RequestAsync(HttpMethod.Put, $"{root}/content/toolboxes/{toolbox}/tags", token,
                JsonSerializer.Serialize(new { tags = McpOnly }));
            Assert.Equal(HttpStatusCode.Forbidden, notTheirs);
        }
        finally
        {
            (int status, string body) = await AdminAsync(HttpMethod.Delete, $"/content/toolboxes/{toolbox}");

            if (status == 200 && JsonDocument.Parse(body).RootElement.TryGetProperty("recycled", out JsonElement entry) && entry.ValueKind == JsonValueKind.String)
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/recycle-bin/{entry.GetString()}");
            }

            await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{member}?deleteOwned=true", admin, null);
            await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new
            {
                enabled = was["enabled"]!.GetValue<bool>(),
                edit = was["edit"]!.GetValue<bool>(),
                admin = was["admin"]!.GetValue<bool>(),
            }));
        }
    }

    private async Task<string[]> ListedAsync(string root, string token)
    {
        JsonObject response = await RpcAsync(root, token, "tools/list");
        return [.. response["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    private async Task<JsonNode> CallAsync(string root, string token, string tool, JsonObject arguments)
    {
        JsonObject response = await RpcAsync(root, token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });
        Assert.True(response["result"] is JsonObject, $"{tool} answered a JSON-RPC error: {response}");
        Assert.False(response["result"]!["isError"]!.GetValue<bool>(), $"{tool} answered an error: {response}");
        return JsonNode.Parse(response["result"]!["content"]![1]!["text"]!.GetValue<string>())!;
    }

    private async Task<JsonObject> RpcAsync(string root, string token, string method, JsonObject? parameters = null)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} answered HTTP {(int)response.StatusCode}: {body}");
        return (JsonObject)JsonNode.Parse(body)!;
    }

    private async Task<string> NewMemberAsync(string root, string token, string name)
    {
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Post, $"{root}/admin/members", token,
            JsonSerializer.Serialize(new { name, role = "user", userType = "creator" }));
        Assert.True((int)status is >= 200 and < 300, $"Making the member '{name}' answered {(int)status}.");
        string generated = JsonDocument.Parse(body).RootElement.GetProperty("password").GetString()!;
        string first = await SignInAsync(root, name, generated);
        (HttpStatusCode changed, _) = await RequestAsync(HttpMethod.Post, $"{root}/rest/auth/password", first,
            JsonSerializer.Serialize(new { currentPassword = generated, newPassword = Password }));
        Assert.True(changed is HttpStatusCode.OK or HttpStatusCode.NoContent, $"Setting '{name}''s password answered {(int)changed}.");
        return await SignInAsync(root, name, Password);
    }

    private async Task<string> SignInAsync(string root, string name, string password)
    {
        using StringContent body = new(JsonSerializer.Serialize(new { name, password }), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await Http.PostAsync(new Uri($"{root}/rest/auth/login"), body);
        string said = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Signing in as '{name}' answered {(int)response.StatusCode}.");
        return JsonDocument.Parse(said).RootElement.GetProperty("token").GetString()!;
    }
}
