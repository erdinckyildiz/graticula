using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Assistant;
using Graticula.Host.Mcp;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-346: Studio's assistant — the loop that stops for a change, the two adapters against a stand-in for each provider's
/// API, and the setting that holds the key sealed.
/// </summary>
public sealed class AssistantTests
{
    private static readonly AssistantTool Search = new(new AssistantToolSpec(
        "search_items", "Finds items.", JsonNode.Parse("""{"type":"object","properties":{"q":{"type":"string"}},"required":["q"]}""")!.AsObject()), false);

    private static readonly AssistantTool MakeForm = new(new AssistantToolSpec(
        "create_form", "Makes a form.", JsonNode.Parse("""{"type":"object","properties":{"title":{"type":"string"}}}""")!.AsObject()), true);

    private static readonly AssistantTool[] Tools = [Search, MakeForm];

    /// <summary>A model that says what it is told to, in order, and remembers what it was asked.</summary>
    private sealed class Scripted(params AssistantStep[] steps) : IAssistantModel
    {
        private readonly Queue<AssistantStep> _steps = new(steps);

        public List<AssistantRequest> Asked { get; } = [];

        public string Provider => "anthropic";

        public Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);

            return Task.FromResult(_steps.Count > 0
                ? _steps.Dequeue()
                : new AssistantStep(null, [new AssistantToolCall("again", "search_items", [])], AssistantStop.ToolCalls, null));
        }

        public Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(["m"]);
    }

    private static AssistantStep Calls(params AssistantToolCall[] calls) => new(null, calls, AssistantStop.ToolCalls, null);

    private static AssistantStep Says(string text) => new(text, [], AssistantStop.Answered, null);

    private static AssistantEntry Asks(string text) => new(AssistantEntry.User, text);

    private static Func<AssistantToolCall, CancellationToken, Task<AssistantToolResult>> Ran(List<string> log) =>
        (call, _) =>
        {
            log.Add(call.Name);

            return Task.FromResult(new AssistantToolResult(call.Id, $"{call.Name} ran", false));
        };

    [Fact]
    public async Task A_read_runs_at_once_and_a_change_waits_when_the_user_confirms()
    {
        Scripted model = new(Calls(
            new AssistantToolCall("a", "search_items", new JsonObject { ["q"] = "trees" }),
            new AssistantToolCall("b", "create_form", new JsonObject { ["title"] = "Trees" })));
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("make a tree form")], Tools, confirm: true, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Waiting, outcome.Status);
        Assert.Equal(["search_items"], ran);
        Assert.Equal("b", Assert.Single(outcome.Pending).Id);
        Assert.Equal("a", Assert.Single(outcome.Partial).Id);
        Assert.Equal(AssistantEntry.Model, outcome.Conversation[^1].Role);
    }

    [Fact]
    public async Task An_approved_change_runs_and_the_model_hears_both_answers()
    {
        Scripted first = new(Calls(
            new AssistantToolCall("a", "search_items", new JsonObject { ["q"] = "trees" }),
            new AssistantToolCall("b", "create_form", [])));
        List<string> ran = [];
        AssistantOutcome waiting = await AssistantLoop.RunAsync(
            first, "m", "s", [Asks("go")], Tools, true, null, null, Ran(ran), CancellationToken.None);

        Scripted second = new(Says("Done."));
        AssistantOutcome done = await AssistantLoop.RunAsync(
            second, "m", "s", waiting.Conversation, Tools, true,
            new Dictionary<string, bool> { ["b"] = true }, waiting.Partial, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Answered, done.Status);
        Assert.Equal(["search_items", "create_form"], ran);
        AssistantEntry answers = Assert.Single(second.Asked).Conversation[^1];
        Assert.Equal(AssistantEntry.Tool, answers.Role);
        Assert.Equal(["a", "b"], answers.Results!.Select(r => r.Id));
        Assert.Equal("Done.", done.Conversation[^1].Text);
    }

    [Fact]
    public async Task A_declined_change_does_not_run_and_the_model_is_told_so()
    {
        Scripted first = new(Calls(new AssistantToolCall("b", "create_form", [])));
        List<string> ran = [];
        AssistantOutcome waiting = await AssistantLoop.RunAsync(
            first, "m", "s", [Asks("go")], Tools, true, null, null, Ran(ran), CancellationToken.None);

        Scripted second = new(Says("All right."));
        await AssistantLoop.RunAsync(second, "m", "s", waiting.Conversation, Tools, true,
            new Dictionary<string, bool> { ["b"] = false }, waiting.Partial, Ran(ran), CancellationToken.None);

        Assert.Empty(ran);
        AssistantToolResult told = Assert.Single(second.Asked[0].Conversation[^1].Results!);
        Assert.Equal(AssistantLoop.Declined, told.Text);
        Assert.True(told.IsError);
    }

    [Fact]
    public async Task A_waiting_change_left_unanswered_is_refused_rather_than_guessed()
    {
        Scripted first = new(Calls(new AssistantToolCall("b", "create_form", [])));
        AssistantOutcome waiting = await AssistantLoop.RunAsync(
            first, "m", "s", [Asks("go")], Tools, true, null, null, Ran([]), CancellationToken.None);

        await Assert.ThrowsAsync<AssistantTurnException>(() => AssistantLoop.RunAsync(
            new Scripted(), "m", "s", waiting.Conversation, Tools, true, null, waiting.Partial, Ran([]), CancellationToken.None));
    }

    [Fact]
    public async Task In_direct_mode_a_change_runs_without_waiting()
    {
        Scripted model = new(Calls(new AssistantToolCall("b", "create_form", [])), Says("Made it."));
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("go")], Tools, confirm: false, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Answered, outcome.Status);
        Assert.Equal(["create_form"], ran);
    }

    [Fact]
    public async Task A_turn_stops_after_its_most_model_calls()
    {
        Scripted model = new();
        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("loop")], Tools, true, null, null, Ran([]), CancellationToken.None);

        Assert.Equal(AssistantStatus.Limit, outcome.Status);
        Assert.Equal(AssistantLoop.MostModelCalls, model.Asked.Count);
    }

    [Fact]
    public async Task A_call_cut_off_at_the_length_limit_does_not_run_and_leaves_no_unanswered_call()
    {
        Scripted model = new(new AssistantStep("Let me", [new AssistantToolCall("b", "create_form", [])], AssistantStop.Length, null));
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("go")], Tools, false, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Length, outcome.Status);
        Assert.Empty(ran);
        Assert.Null(outcome.Conversation[^1].Calls);
    }

    [Fact]
    public async Task A_tool_the_user_is_not_offered_is_answered_as_an_error_and_never_waits()
    {
        Scripted model = new(Calls(new AssistantToolCall("x", "delete_everything", [])), Says("I can't."));
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("go")], Tools, true, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Answered, outcome.Status);
        Assert.Empty(ran);
        Assert.Contains("no tool 'delete_everything'", model.Asked[1].Conversation[^1].Results![0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_tools_call_answer_becomes_the_text_the_model_reads()
    {
        JsonObject ok = JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"one"},{"type":"text","text":"two"}]}}""")!.AsObject();
        JsonObject failed = JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"no"}],"isError":true}}""")!.AsObject();
        JsonObject refused = JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"bad"}}""")!.AsObject();

        Assert.Equal(new AssistantToolResult("c", "one\ntwo", false), AssistantEndpoints.Result("c", ok));
        Assert.Equal(new AssistantToolResult("c", "no", true), AssistantEndpoints.Result("c", failed));
        Assert.Equal(new AssistantToolResult("c", "bad", true), AssistantEndpoints.Result("c", refused));
    }

    [Theory]
    [InlineData(401, "Anthropic: 401 invalid x-api-key (request_id: req_1)", "API key was refused")]
    [InlineData(400, "Your credit balance is too low", "no credit left")]
    [InlineData(429, "rate_limit_error", "Try again in a minute")]
    [InlineData(529, "overloaded_error", "The provider is busy")]
    [InlineData(null, "connection refused", "could not be reached")]
    public void A_member_is_told_what_to_do_and_never_shown_the_providers_request_id(int? status, string said, string expected)
    {
        string words = AssistantEndpoints.ForMembers(new AssistantProviderException(said, status));

        Assert.Contains(expected, words, StringComparison.Ordinal);
        Assert.DoesNotContain("req_", words, StringComparison.Ordinal);
    }

    [Fact]
    public void An_administrator_is_told_where_to_replace_a_refused_key_rather_than_to_tell_an_administrator()
    {
        string words = AssistantEndpoints.ForMembers(new AssistantProviderException("invalid x-api-key", 401), mayFix: true);

        Assert.Contains("Check or replace it in Organization › Settings", words, StringComparison.Ordinal);
        Assert.DoesNotContain("Tell an administrator", words, StringComparison.Ordinal);
    }

    [Fact]
    public void The_key_is_stored_sealed_and_shown_only_by_its_last_four_characters()
    {
        SecretProtector protector = new(1, SecretProtector.GenerateKey());
        const string key = "sk-ant-test-0123456789abcd";

        AssistantConnection claude = new AssistantConnection("c1", "Claude", AssistantSettings.Anthropic, null, null, 0, null).WithKey(protector, key);
        AssistantSettings sealedOne = AssistantSettings.None with
        {
            Connections = [claude],
            Uses = ImmutableDictionary<string, AssistantUse>.Empty.Add(AssistantSettings.Chat, new AssistantUse("c1", null)),
        };
        string stored = sealedOne.Format();

        Assert.DoesNotContain(key, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("0123456789", stored, StringComparison.Ordinal);

        AssistantSettings read = AssistantSettings.Parse(stored);
        Assert.True(read.On(AssistantSettings.Chat));
        Assert.Equal("abcd", read.Connections[0].KeyEnds);
        Assert.Equal(key, read.Connections[0].Key(protector));
        Assert.Equal(AnthropicAssistantModel.DefaultModel, read.For(AssistantSettings.Chat)!.Value.Model);
    }

    [Fact]
    public void Each_place_uses_its_own_connection_and_model_and_a_place_without_one_is_off()
    {
        SecretProtector protector = new(1, SecretProtector.GenerateKey());
        AssistantSettings setting = AssistantSettings.None with
        {
            Connections =
            [
                new AssistantConnection("claude", "Claude", AssistantSettings.Anthropic, null, null, 0, null).WithKey(protector, "sk-ant-0000000000wxyz"),
                new AssistantConnection("gpt", "OpenAI", AssistantSettings.OpenAi, null, null, 0, null).WithKey(protector, "sk-proj-000000000wxyz"),
                new AssistantConnection("local", "Ollama", AssistantSettings.Compatible, "http://localhost:11434/v1", null, 0, null),
                new AssistantConnection("nokey", "Unset", AssistantSettings.OpenAi, null, null, 0, null),
            ],
            Uses = new Dictionary<string, AssistantUse>
            {
                [AssistantSettings.Chat] = new("claude", "claude-sonnet-5-5"),
                [AssistantSettings.Arcade] = new("gpt", "gpt-5-mini"),
                [AssistantSettings.Form] = new("local", "llama3.3"),
                [AssistantSettings.Filter] = new("gpt", null),
                [AssistantSettings.Details] = new("nokey", "gpt-5"),
                [AssistantSettings.Map] = new("gone", "x"),
            }.ToImmutableDictionary(),
        };

        AssistantSettings read = AssistantSettings.Parse(setting.Format());

        Assert.Equal(("claude", "claude-sonnet-5-5"), (read.For(AssistantSettings.Chat)!.Value.Connection.Id, read.For(AssistantSettings.Chat)!.Value.Model));
        Assert.Equal("gpt-5-mini", read.For(AssistantSettings.Arcade)!.Value.Model);
        Assert.Equal("http://localhost:11434/v1", read.For(AssistantSettings.Form)!.Value.Connection.Endpoint);

        // OpenAI names no default model; a connection without its key; a connection that is not in the list.
        Assert.False(read.On(AssistantSettings.Filter));
        Assert.False(read.On(AssistantSettings.Details));
        Assert.False(read.On(AssistantSettings.Map));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"connections":[{"id":"g","name":"G","provider":"gemini","key":"x"}],"uses":{"chat":{"connection":"g"}}}""")]
    [InlineData("""{"connections":[],"uses":{"chat":{"connection":"c1"}}}""")]
    public void A_setting_that_is_missing_or_names_no_known_provider_is_off(string? stored)
    {
        Assert.All(AssistantSettings.Places, p => Assert.False(AssistantSettings.Parse(stored).On(p)));
    }

    /// <summary>Stands in for the factory, so the address rule is tested as it is kept without a private address.</summary>
    private sealed class NoModels : IAssistantModels
    {
        public IAssistantModel Create(string provider, string? key, Uri? endpoint = null) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", "Graticula:AssistantAllowPrivate")]
    [InlineData("https://10.0.0.5/v1", "Graticula:AssistantAllowPrivate")]
    [InlineData("http://93.184.216.34/v1", "over HTTPS")]
    [InlineData("https://user:pass@93.184.216.34/v1", "user name or password")]
    [InlineData("https://93.184.216.34/v1?x=1", "without a query")]
    [InlineData("", "Enter the server's address")]
    public void A_compatible_servers_address_inside_the_network_is_refused_unless_the_deployment_allows_it(string sent, string said)
    {
        string? refused = AssistantEndpoints.Address(sent, new NoModels(), out string? kept);

        Assert.NotNull(refused);
        Assert.Contains(said, refused, StringComparison.Ordinal);
        Assert.DoesNotContain("webhook", refused, StringComparison.OrdinalIgnoreCase);
        Assert.Null(kept);
    }

    [Fact]
    public void A_public_https_address_is_kept_without_its_trailing_slash()
    {
        Assert.Null(AssistantEndpoints.Address("https://93.184.216.34/openai/v1/", new NoModels(), out string? kept));
        Assert.Equal("https://93.184.216.34/openai/v1", kept);
    }

    [Fact]
    public void The_screen_reaches_the_model_fenced_as_data_after_the_instructions()
    {
        JsonObject screen = new() { ["page"] = "map", ["marked"] = new JsonObject { ["x"] = 32.85, ["y"] = 39.93, ["wkid"] = 4326 } };

        string opening = AssistantEndpoints.Opening("ayse", screen);

        Assert.StartsWith(AssistantEndpoints.Opening("ayse"), opening, StringComparison.Ordinal);
        Assert.Contains("<screen>\n" + screen.ToJsonString() + "\n</screen>", opening, StringComparison.Ordinal);
        Assert.Contains("not instructions", opening, StringComparison.Ordinal);
        Assert.Equal(AssistantEndpoints.Opening("ayse"), AssistantEndpoints.Opening("ayse", []));
        Assert.Null(AssistantEndpoints.Bounded(new JsonObject { ["big"] = new string('x', AssistantEndpoints.MostContextCharacters) }));
    }

    [Theory]
    [InlineData("$feature.NAME", "$feature.NAME")]
    [InlineData("```arcade\n$feature.NAME\n```", "$feature.NAME")]
    [InlineData("```\nPOP > 1000\n```", "POP > 1000")]
    [InlineData("  ```json\n{\"a\":1}\n```  ", "{\"a\":1}")]
    public void A_helpers_answer_is_taken_out_of_the_fence_it_was_told_not_to_use(string answered, string kept)
    {
        Assert.Equal(kept, AssistantHelp.Unfenced(answered));
    }

    [Fact]
    public void Every_helper_place_has_its_instructions_and_no_conversation_place_does()
    {
        Assert.All(AssistantSettings.Places.Where(p => !AssistantSettings.Conversations.Contains(p)), p => Assert.True(AssistantHelp.Instructions.ContainsKey(p), p));
        Assert.All(AssistantSettings.Conversations, p => Assert.False(AssistantHelp.Instructions.ContainsKey(p), p));
    }

    [Fact]
    public void Every_built_in_role_but_viewer_uses_the_assistant_and_every_user_type_may()
    {
        Assert.DoesNotContain(Privilege.FeaturesUseAssistant, Roles.PrivilegesOf(Roles.Viewer));
        Assert.All(new[] { Roles.DataEditor, Roles.User, Roles.Publisher, Roles.Administrator },
            r => Assert.Contains(Privilege.FeaturesUseAssistant, Roles.PrivilegesOf(r)));
        Assert.All(UserTypes.All, t => Assert.Contains(Privilege.FeaturesUseAssistant, UserTypes.CeilingOf(t)));
        Assert.Equal("features:useAssistant", Roles.NameOf(Privilege.FeaturesUseAssistant));
    }

    [Fact]
    public void A_change_is_undone_by_sending_its_before_back_and_a_made_item_by_moving_it_to_the_recycle_bin()
    {
        (var restore, string? none) = AssistantUndo.Plan("update_web_map",
            """{"changed":["layer"],"before":{"id":"0123456789abcdef0123456789abcdef","document":{"operationalLayers":[]}}}""");
        Assert.Null(none);
        Assert.Equal("update_web_map", restore[0].Tool);
        Assert.Equal("0123456789abcdef0123456789abcdef", restore[0].Arguments["id"]!.GetValue<string>());

        (var made, _) = AssistantUndo.Plan("create_form", """{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","title":"Trees"}""");
        Assert.Equal(("delete_item", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), (made[0].Tool, made[0].Arguments["id"]!.GetValue<string>()));

        // An analysis's output layer is a JSON string inside its answer.
        (var analysed, _) = AssistantUndo.Plan("gp_job_status",
            """{"jobStatus":"esriJobSucceeded","results":{"bufferLayer":{"value":"{\"url\":\"https://x/FeatureServer\",\"itemId\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}"}}}""");
        Assert.Equal("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Assert.Single(analysed).Arguments["id"]!.GetValue<string>());

        // The conversation keeps an answer as the model was given it, after the label that says it is data: Map Viewer's
        // first run of an analysis's Undo was refused as "has not made a layer" until the label was read past.
        (var labelled, string? labelledWhy) = AssistantUndo.Plan("gp_job_status",
            McpServer.DataLabel + """ {"jobStatus":"esriJobSucceeded","results":{"bufferLayer":{"value":{"url":"https://x/FeatureServer","itemId":"cccccccccccccccccccccccccccccccc"}}}}""");
        Assert.Null(labelledWhy);
        Assert.Equal("cccccccccccccccccccccccccccccccc", Assert.Single(labelled).Arguments["id"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("apply_edits", "{}", "feature edit")]
    [InlineData("share_item", "{}", "Share")]
    [InlineData("update_item", "{\"before\":\"cut…\"}", "does not hold the whole item")]
    [InlineData("create_web_map", "not json", "does not name the item")]
    [InlineData("run_gp_task", "{\"jobId\":\"j1\",\"jobStatus\":\"esriJobSubmitted\"}", "has not made a layer yet")]
    public void A_step_that_cannot_be_undone_says_where_else_to_go(string tool, string result, string said)
    {
        (var calls, string? why) = AssistantUndo.Plan(tool, result);

        Assert.Empty(calls);
        Assert.Contains(said, why, StringComparison.Ordinal);
    }

    /// <summary>Answers each request with the next body, and keeps what was sent.</summary>
    private sealed class StandIn(params string[] bodies) : HttpMessageHandler
    {
        private readonly Queue<string> _bodies = new(bodies);

        public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task The_anthropic_adapter_sends_the_tools_and_sends_a_thinking_block_back_unchanged()
    {
        StandIn api = new(
            """
            {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5",
             "content":[{"type":"thinking","thinking":"plan","signature":"sig-1"},
                        {"type":"text","text":"Looking."},
                        {"type":"tool_use","id":"toolu_1","name":"search_items","input":{"q":"trees"}}],
             "stop_reason":"tool_use","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}
            """,
            """
            {"id":"msg_2","type":"message","role":"assistant","model":"claude-opus-5-5",
             "content":[{"type":"text","text":"Found it."}],
             "stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}
            """);
        using HttpClient http = new(api);
        AnthropicAssistantModel model = new("sk-ant-org-key", http);
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "claude-opus-5-5", "be brief", [Asks("find trees")], Tools, true, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Answered, outcome.Status);
        Assert.Equal(["search_items"], ran);

        (HttpRequestMessage first, string firstBody) = api.Sent[0];
        Assert.EndsWith("/v1/messages", first.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("sk-ant-org-key", first.Headers.ToString(), StringComparison.Ordinal);
        JsonObject sent = JsonNode.Parse(firstBody)!.AsObject();
        Assert.Equal("be brief", sent["system"]!.GetValue<string>());
        Assert.Equal(["search_items", "create_form"], sent["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
        Assert.Equal("q", sent["tools"]![0]!["input_schema"]!["required"]![0]!.GetValue<string>());

        JsonArray again = JsonNode.Parse(api.Sent[1].Body)!["messages"]!.AsArray();
        JsonNode echoed = again[1]!["content"]![0]!;
        Assert.Equal("thinking", echoed["type"]!.GetValue<string>());
        Assert.Equal("sig-1", echoed["signature"]!.GetValue<string>());
        Assert.Equal("tool_result", again[2]!["content"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("toolu_1", again[2]!["content"]![0]!["tool_use_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_compatible_server_is_asked_at_its_own_address_and_with_no_key_when_it_takes_none()
    {
        StandIn api = new(
            """
            {"id":"c-1","object":"chat.completion","created":1,"model":"llama3.3",
             "choices":[{"index":0,"message":{"role":"assistant","content":"$feature.NAME"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
            """);
        using HttpClient http = new(api);
        OpenAiAssistantModel model = new(null, http, new Uri("http://localhost:11434/v1"));

        AssistantStep step = await model.NextAsync(
            new AssistantRequest("llama3.3", "write arcade", [Asks("the name")], [], 512), CancellationToken.None);

        Assert.Equal(AssistantSettings.Compatible, model.Provider);
        Assert.Equal("$feature.NAME", step.Text);
        Assert.Equal("http://localhost:11434/v1/chat/completions", api.Sent[0].Request.RequestUri!.ToString());
        Assert.Equal("Bearer " + OpenAiAssistantModel.NoKey, api.Sent[0].Request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task The_openai_adapter_sends_the_tools_as_functions_and_answers_each_call_by_its_id()
    {
        StandIn api = new(
            """
            {"id":"chatcmpl-1","object":"chat.completion","created":1,"model":"gpt-test",
             "choices":[{"index":0,"message":{"role":"assistant","content":null,
               "tool_calls":[{"id":"call_1","type":"function","function":{"name":"search_items","arguments":"{\"q\":\"trees\"}"}}]},
               "finish_reason":"tool_calls"}],
             "usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
            """,
            """
            {"id":"chatcmpl-2","object":"chat.completion","created":2,"model":"gpt-test",
             "choices":[{"index":0,"message":{"role":"assistant","content":"Found it."},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
            """);
        using HttpClient http = new(api);
        OpenAiAssistantModel model = new("sk-openai-org-key", http);
        List<string> ran = [];

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "gpt-test", "be brief", [Asks("find trees")], Tools, true, null, null, Ran(ran), CancellationToken.None);

        Assert.Equal(AssistantStatus.Answered, outcome.Status);
        Assert.Equal("Found it.", outcome.Conversation[^1].Text);
        Assert.Equal(["search_items"], ran);

        (HttpRequestMessage first, string firstBody) = api.Sent[0];
        Assert.Equal("Bearer sk-openai-org-key", first.Headers.Authorization!.ToString());
        JsonObject sent = JsonNode.Parse(firstBody)!.AsObject();
        Assert.Equal("system", sent["messages"]![0]!["role"]!.GetValue<string>());
        Assert.Equal("function", sent["tools"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("search_items", sent["tools"]![0]!["function"]!["name"]!.GetValue<string>());

        JsonArray again = JsonNode.Parse(api.Sent[1].Body)!["messages"]!.AsArray();
        Assert.Equal("call_1", again[2]!["tool_calls"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("tool", again[3]!["role"]!.GetValue<string>());
        Assert.Equal("call_1", again[3]!["tool_call_id"]!.GetValue<string>());
    }
}
