using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The tools that make an item — ADR-345 — against a fake REST surface that records what they ask. That the server makes
/// them as Studio's own screens do is the conformance suite's (<c>McpMakesItemsThroughTheServerTests</c>).
/// </summary>
public sealed class McpCreateToolsTests
{
    private const string Origin = "https://gis.example.org";

    private static readonly McpServer Server = new(McpCatalog.Tools, "test");

    private static readonly McpCaller Publisher =
        new(false, false, "ayse", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Publisher]));

    private static readonly McpCaller Viewer =
        new(false, false, "veli", Authorization.Resolve(UserTypes.Viewer, [Roles.Viewer]));

    private const string Trees = """
        {"id":0,"name":"Trees","geometryType":"esriGeometryPoint","displayField":"species",
         "editFieldsInfo":{"creatorField":"created_user","creationDateField":"created_date"},
         "fields":[
          {"name":"objectid","type":"esriFieldTypeOID","alias":"OBJECTID","editable":false},
          {"name":"globalid","type":"esriFieldTypeGlobalID","editable":false},
          {"name":"species","type":"esriFieldTypeString","alias":"Species","nullable":false,"editable":true},
          {"name":"height","type":"esriFieldTypeDouble","editable":true},
          {"name":"planted","type":"esriFieldTypeDate","editable":true},
          {"name":"health","type":"esriFieldTypeSmallInteger","editable":true,
           "domain":{"type":"codedValue","codedValues":[{"code":1,"name":"Good"},{"code":2,"name":"Poor"}]}},
          {"name":"photo","type":"esriFieldTypeBlob","editable":true},
          {"name":"created_user","type":"esriFieldTypeString","editable":true},
          {"name":"created_date","type":"esriFieldTypeDate","editable":true}]}
        """;

    private sealed class FakeRest(Func<RestRequest, RestAnswer> answer) : IRestDispatcher
    {
        public List<RestRequest> Asked { get; } = [];

        public Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static RestAnswer Json(string json, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(json));

    private static (McpScope Scope, FakeRest Fake) Scope(McpCaller caller, Func<RestRequest, RestAnswer> answer)
    {
        FakeRest rest = new(answer);
        return (new McpScope(caller, McpTiers.Read | McpTiers.Edit, rest, (_, _) => Task.CompletedTask, null, Origin), rest);
    }

    private static async Task<JsonObject> CallAsync(McpScope scope, string tool, JsonObject arguments) =>
        (await Server.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        }, scope, CancellationToken.None))!;

    private static JsonObject Result(JsonObject response) =>
        response["result"]!["structuredContent"] as JsonObject
        ?? JsonNode.Parse(response["result"]!["content"]!.AsArray().Select(c => c!["text"]?.GetValue<string>()).Last(s => s is not null && s.StartsWith('{'))!)!.AsObject();

    [Fact]
    public void A_layer_becomes_a_question_for_each_field_a_person_fills_in_and_a_location()
    {
        (IReadOnlyList<McpCatalog.FormQuestionSpec> questions, IReadOnlyList<string> left) = McpCatalog.QuestionsOf(JsonNode.Parse(Trees)!.AsObject());

        Assert.Equal(["location", "species", "height", "planted", "health"], questions.Select(q => q.Name));
        Assert.Equal(["geopoint", "text", "decimal", "dateTime", "select_one"], questions.Select(q => q.Type));
        Assert.True(questions.Single(q => q.Name == "species").Required);
        Assert.Equal("Species", questions.Single(q => q.Name == "species").Label);
        Assert.Equal([("1", "Good"), ("2", "Poor")], questions.Single(q => q.Name == "health").Choices);

        // The ids, the editor tracking and the picture are not asked; the blob is said, the others are the layer's own.
        Assert.Single(left);
        Assert.Contains("photo", left[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_model_has_a_survey_a_choice_list_and_the_layer_it_writes_to()
    {
        (IReadOnlyList<McpCatalog.FormQuestionSpec> questions, _) = McpCatalog.QuestionsOf(JsonNode.Parse(Trees)!.AsObject());
        JsonObject model = McpCatalog.FormModel("Tree survey", questions, $"{Origin}/rest/services/hosted/trees/FeatureServer/0");

        Assert.Equal("xlsform/1", model["format"]!.GetValue<string>());
        JsonObject[] sheets = [.. model["sheets"]!.AsArray().OfType<JsonObject>()];
        Assert.Equal(["survey", "choices", "settings"], sheets.Select(s => s["name"]!.GetValue<string>()));
        Assert.Equal("select_one health_list", sheets[0]["rows"]![4]![0]!.GetValue<string>());
        Assert.Equal(["health_list", "2", "Poor"], sheets[1]["rows"]![1]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal($"{Origin}/rest/services/hosted/trees/FeatureServer/0", sheets[2]["rows"]![0]![1]!.GetValue<string>());
    }

    [Fact]
    public async Task Create_form_reads_the_layer_and_adds_the_form_as_the_caller()
    {
        (McpScope scope, FakeRest fake) = Scope(Publisher, r => r.Path switch
        {
            "/rest/services/hosted/trees/FeatureServer/0" => Json(Trees),
            "/admin/forms" => Json("""{"id":"0123456789abcdef0123456789abcdef","title":"Tree survey","notices":[]}""", 201),
            _ => Json("""{"error":{"code":404,"message":"no"}}""", 404),
        });

        JsonObject response = await CallAsync(scope, "create_form",
            new JsonObject { ["title"] = "Tree survey", ["service"] = "hosted/trees", ["layer"] = 0 });

        Assert.False(response["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
        RestRequest added = fake.Asked.Single(r => r.Path == "/admin/forms");
        Assert.Equal("POST", added.Method);
        JsonObject body = JsonNode.Parse(added.Json!)!.AsObject();
        Assert.Equal("Tree survey", body["title"]!.GetValue<string>());
        Assert.DoesNotContain(fake.Asked, r => r.Path.EndsWith("/publish", StringComparison.Ordinal));
        Assert.Equal("0123456789abcdef0123456789abcdef", Result(response)["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Questions_written_by_the_model_need_choices_for_a_select()
    {
        (McpScope scope, _) = Scope(Publisher, _ => Json("{}"));

        JsonObject response = await CallAsync(scope, "create_form", new JsonObject
        {
            ["title"] = "x",
            ["questions"] = new JsonArray(new JsonObject { ["type"] = "select_one", ["name"] = "kind", ["label"] = "Kind" }),
        });

        Assert.True(response["result"]?["isError"]?.GetValue<bool>() == true || response["error"] is not null, response.ToJsonString());
    }

    [Fact]
    public void A_question_written_as_json_text_is_read_as_the_object_it_holds()
    {
        FormQuestion(McpCatalog.Questions(new JsonArray("""{"type":"text","name":"species","label":"Species","required":true}""")));
        Assert.Throws<McpArgumentException>(() => McpCatalog.Questions(new JsonArray("species")));

        static void FormQuestion(IReadOnlyList<McpCatalog.FormQuestionSpec> read)
        {
            McpCatalog.FormQuestionSpec question = Assert.Single(read);
            Assert.Equal(("text", "species", "Species", true), (question.Type, question.Name, question.Label, question.Required));
        }
    }

    [Fact]
    public async Task Create_web_map_names_every_layer_of_a_service_with_a_popup()
    {
        (McpScope scope, FakeRest fake) = Scope(Publisher, r => r.Path switch
        {
            "/rest/services/hosted/trees/FeatureServer" => Json("""{"layers":[{"id":0},{"id":1}]}"""),
            "/rest/services/hosted/trees/FeatureServer/0" => Json(Trees),
            "/rest/services/hosted/trees/FeatureServer/1" => Json("""{"id":1,"name":"Parks","geometryType":"esriGeometryPolygon","fields":[]}"""),
            "/content/webmaps" => Json("""{"id":"abc"}""", 201),
            _ => Json("{}", 404),
        });

        JsonObject response = await CallAsync(scope, "create_web_map",
            new JsonObject { ["title"] = "Trees", ["layers"] = new JsonArray("hosted/trees") });

        Assert.False(response["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
        JsonObject body = JsonNode.Parse(fake.Asked.Single(r => r.Path == "/content/webmaps").Json!)!.AsObject();
        Assert.Equal("private", body["sharing"]!.GetValue<string>());
        JsonArray layers = body["document"]!["operationalLayers"]!.AsArray();

        // Named top first, so the first named is drawn last — on top.
        Assert.Equal(["Parks", "Trees"], layers.Select(l => l!["title"]!.GetValue<string>()));
        Assert.Equal($"{Origin}/rest/services/hosted/trees/FeatureServer/0", layers[1]!["url"]!.GetValue<string>());
        Assert.Equal("{species}", layers[1]!["popupInfo"]!["title"]!.GetValue<string>());
        Assert.Equal("OpenStreetMap", body["document"]!["baseMap"]!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Create_dashboard_adds_an_empty_one_owned_by_the_caller()
    {
        (McpScope scope, FakeRest fake) = Scope(Publisher, _ => Json("""{"success":true,"id":"d1"}"""));

        JsonObject response = await CallAsync(scope, "create_dashboard", new JsonObject { ["title"] = "Trees at a glance" });

        Assert.False(response["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
        RestRequest added = Assert.Single(fake.Asked);
        Assert.Equal("/sharing/rest/content/users/ayse/addItem", added.Path);
        Assert.Equal("Dashboard", added.Form!["type"]);
        JsonObject text = JsonNode.Parse(added.Form["text"])!.AsObject();
        Assert.Equal("Trees at a glance", text["desktopView"]!["header"]!["title"]!.GetValue<string>());
        Assert.Equal(14, text["numberPrefixOverrides"]!.AsArray().Count);
    }

    [Fact]
    public async Task Making_items_is_not_offered_to_a_member_who_cannot_create_content()
    {
        (McpScope scope, _) = Scope(Viewer, _ => Json("{}"));
        JsonObject? listed = await Server.HandleAsync(
            JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), scope, CancellationToken.None);
        string[] names = [.. listed!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];

        Assert.DoesNotContain("create_form", names);
        Assert.DoesNotContain("create_web_map", names);
        Assert.DoesNotContain("create_dashboard", names);
    }

    [Theory]
    [InlineData("hosted/trees", "hosted/trees", null)]
    [InlineData("hosted/trees/3", "hosted/trees", 3)]
    [InlineData("trees", "trees", null)]
    public void A_layer_is_named_as_a_service_with_or_without_its_id(string named, string service, int? layer) =>
        Assert.Equal((service, layer), McpCatalog.ServiceAndLayer(named));
}
