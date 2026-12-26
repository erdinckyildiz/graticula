using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Assistant;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Graticula.Platform.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Authorization = Graticula.Platform.Identity.Authorization;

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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n")]
    public async Task An_answer_with_no_words_and_no_call_is_said_to_be_empty(string? text)
    {
        // Seen from qwen2.5:3b behind Ollama given the whole tool list (ADR-348 condition 2): the panel drew nothing.
        Scripted model = new(new AssistantStep(text, [], AssistantStop.Answered, null));

        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            model, "m", "s", [Asks("make a form")], Tools, true, null, null, Ran([]), CancellationToken.None);

        Assert.Equal(AssistantStatus.Empty, outcome.Status);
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
    public void The_model_is_told_today_so_this_week_is_counted_from_it()
    {
        // The owner's first real-key test, 2026-12-13: without it the model counted "this week" back from the newest item.
        Assert.Equal("Today is Sunday, 2026-12-13 (UTC).", AssistantEndpoints.Today(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.FromHours(-3))
            .AddHours(-21)));
        Assert.Contains(AssistantEndpoints.Today(), AssistantEndpoints.Opening("ayse"), StringComparison.Ordinal);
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

    // ------------------------------------------------------------------------------------------------ the monthly budget (ADR-348 §6)

    private static AssistantSettings OnWith(long? organisation, long? member)
    {
        SecretProtector protector = Sealer;

        return AssistantSettings.None with
        {
            Connections = [new AssistantConnection("c1", "Claude", AssistantSettings.Anthropic, null, null, 0, null).WithKey(protector, "sk-ant-0000000000abcd")],
            Uses = ImmutableDictionary<string, AssistantUse>.Empty
                .Add(AssistantSettings.Chat, new AssistantUse("c1", null))
                .Add(AssistantSettings.Arcade, new AssistantUse("c1", null)),
            MonthlyTokens = organisation,
            MemberMonthlyTokens = member,
        };
    }

    [Fact]
    public void The_budgets_are_stored_and_read_back_and_a_setting_without_them_has_no_limit()
    {
        AssistantSettings read = AssistantSettings.Parse(OnWith(5_000_000, 200_000).Format());

        Assert.Equal(5_000_000, read.MonthlyTokens);
        Assert.Equal(200_000, read.MemberMonthlyTokens);

        AssistantSettings none = AssistantSettings.Parse(OnWith(null, null).Format());
        Assert.Null(none.MonthlyTokens);
        Assert.Null(none.MemberMonthlyTokens);

        // A setting written before budgets existed.
        AssistantSettings old = AssistantSettings.Parse("""{"connections":[],"uses":{},"admin":true}""");
        Assert.True(old.Admin);
        Assert.Null(old.MonthlyTokens);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10000000001")]
    [InlineData("1.5")]
    [InlineData("\"lots\"")]
    [InlineData("true")]
    public void A_stored_budget_that_is_not_a_whole_number_in_range_is_no_limit_rather_than_a_lock_out(string stored)
    {
        AssistantSettings read = AssistantSettings.Parse($$"""{"connections":[],"uses":{},"monthlyTokens":{{stored}},"memberMonthlyTokens":{{stored}}}""");

        Assert.Null(read.MonthlyTokens);
        Assert.Null(read.MemberMonthlyTokens);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1L, true)]
    [InlineData(10_000_000_000L, true)]
    [InlineData(0L, false)]
    [InlineData(-1L, false)]
    [InlineData(10_000_000_001L, false)]
    public void A_budget_is_empty_or_from_one_token_to_the_most(long? tokens, bool valid)
    {
        Assert.Equal(valid, AssistantSettings.ValidBudget(tokens));
    }

    [Fact]
    public void The_tighter_limit_is_the_one_with_least_left_and_a_limit_reached_says_which_and_when_it_resets()
    {
        DateTimeOffset now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

        Assert.Null(AssistantBudget.Tighter(OnWith(null, null), 999, 999, now));

        AssistantBudgetState organisationFirst = AssistantBudget.Tighter(OnWith(1000, 500), 100, 50, now)!;
        Assert.Equal(AssistantBudgetScope.Member, organisationFirst.Scope);   // 450 left against 900

        AssistantBudgetState org = AssistantBudget.Tighter(OnWith(1000, 500), 900, 50, now)!;
        Assert.Equal(AssistantBudgetScope.Organisation, org.Scope);           // 100 left against 450
        Assert.False(org.Exhausted);

        AssistantBudgetState spent = AssistantBudget.Tighter(OnWith(1000, null), 1000, 0, now)!;
        Assert.True(spent.Exhausted);
        Assert.Contains("Your organization has used its monthly assistant budget (1,000 of 1,000 tokens)", spent.Refusal, StringComparison.Ordinal);
        Assert.Contains("resets on 1 January 2027 (UTC)", spent.Refusal, StringComparison.Ordinal);

        AssistantBudgetState mine = AssistantBudget.Tighter(OnWith(null, 300), 5000, 301, now)!;
        Assert.Contains("You have used your monthly assistant allowance (301 of 300 tokens)", mine.Refusal, StringComparison.Ordinal);

        Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero), AssistantBudget.ResetsAfter(new DateTimeOffset(2026, 6, 30, 23, 59, 59, TimeSpan.Zero)));
    }

    [Fact]
    public async Task Usage_is_added_per_organisation_member_month_place_and_model_and_months_do_not_mix()
    {
        InMemoryAssistantUsageStore store = new();
        DateTimeOffset december = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

        await store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "claude-x", 100, 40), december, CancellationToken.None);
        await store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "claude-x", 10, 5), december, CancellationToken.None);
        await store.AddAsync(new AssistantTokenUse("can", "arcade", "openai", "gpt-y", 7, 3), december, CancellationToken.None);
        await store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "claude-x", 1000, 1000), december.AddMonths(1), CancellationToken.None);

        Assert.Equal((165L, 155L), await store.TokensAsync("ayse", new DateOnly(2026, 12, 1), CancellationToken.None));
        Assert.Equal((2000L, 2000L), await store.TokensAsync("ayse", new DateOnly(2027, 1, 1), CancellationToken.None));

        AssistantUsageReport report = await store.ReportAsync(new DateOnly(2026, 12, 1), CancellationToken.None);
        Assert.Equal(165, report.Organisation.Tokens);
        Assert.Equal(3, report.Organisation.Calls);
        Assert.Equal(["ayse", "can"], report.ByMember.Select(l => l.Name));
        Assert.Equal(["chat", "arcade"], report.ByPlace.Select(l => l.Name));
        Assert.Equal([("claude-x", "anthropic", 2L), ("gpt-y", "openai", 1L)], report.ByModel.Select(l => (l.Name, l.Provider, l.Calls)));
    }

    [Fact]
    public async Task Usage_of_one_organisation_is_not_another_organisations()
    {
        InMemoryAssistantUsageStore store = new();
        DateTimeOffset now = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
        DateOnly month = new(2026, 12, 1);

        await store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 100, 0), now, CancellationToken.None);

        using (TenantScope.Enter(new Guid("20000000-0000-0000-0000-0000000003a1")))
        {
            await store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 7, 0), now, CancellationToken.None);

            Assert.Equal((7L, 7L), await store.TokensAsync("ayse", month, CancellationToken.None));
        }

        Assert.Equal((100L, 100L), await store.TokensAsync("ayse", month, CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_additions_lose_nothing()
    {
        InMemoryAssistantUsageStore store = new();
        DateTimeOffset now = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ =>
            Task.Run(() => store.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 3, 2), now, CancellationToken.None))));

        AssistantUsageReport report = await store.ReportAsync(new DateOnly(2026, 12, 1), CancellationToken.None);
        Assert.Equal((600L, 400L, 200L), (report.Organisation.InputTokens, report.Organisation.OutputTokens, report.Organisation.Calls));
    }

    /// <summary>A model that reports what each call used.</summary>
    private sealed class Reports(long input, long output) : IAssistantModel
    {
        public string Provider => "anthropic";

        public Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new AssistantStep(request.Tools.Count == 0 ? "$feature.NAME" : null,
                request.Tools.Count == 0 ? [] : [new AssistantToolCall("x" + Guid.NewGuid().ToString("n"), "search_items", [])],
                request.Tools.Count == 0 ? AssistantStop.Answered : AssistantStop.ToolCalls, null, input, output));

        public Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Fact]
    public async Task Every_step_of_a_turn_is_counted_as_the_provider_reported_it()
    {
        InMemoryAssistantUsageStore store = new();
        MeteredAssistantModel metered = new(new Reports(100, 25), store, "ayse", "chat", "claude-x");

        // The loop stops at its most model calls, each asking for a tool: every one is a step and every step is counted.
        AssistantOutcome outcome = await AssistantLoop.RunAsync(
            metered, "claude-x", "s", [Asks("loop")], Tools, true, null, null, Ran([]), CancellationToken.None);

        Assert.Equal(AssistantStatus.Limit, outcome.Status);
        AssistantUsageReport report = await store.ReportAsync(InMemoryAssistantUsageStore.MonthOf(DateTimeOffset.UtcNow), CancellationToken.None);
        Assert.Equal(AssistantLoop.MostModelCalls, report.Organisation.Calls);
        Assert.Equal(100L * AssistantLoop.MostModelCalls, report.Organisation.InputTokens);
        Assert.Equal(25L * AssistantLoop.MostModelCalls, report.Organisation.OutputTokens);
        Assert.Equal("ayse", Assert.Single(report.ByMember).Name);
    }

    /// <summary>A usage store that cannot write.</summary>
    private sealed class BrokenUsage : IAssistantUsageStore
    {
        public Task AddAsync(AssistantTokenUse use, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("down");

        public Task<(long Organisation, long Member)> TokensAsync(string member, DateOnly month, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AssistantUsageReport> ReportAsync(DateOnly month, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_count_that_cannot_be_written_does_not_lose_the_answer()
    {
        MeteredAssistantModel metered = new(new Reports(1, 1), new BrokenUsage(), "ayse", "arcade", "m");

        AssistantStep step = await metered.NextAsync(new AssistantRequest("m", "s", [Asks("x")], [], 100), CancellationToken.None);

        Assert.Equal("$feature.NAME", step.Text);
    }

    [Fact]
    public async Task The_anthropic_adapter_reports_the_tokens_the_response_gave()
    {
        StandIn api = new(
            """
            {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"Hi."}],
             "stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1234,"output_tokens":56}}
            """);
        using HttpClient http = new(api);

        AssistantStep step = await new AnthropicAssistantModel("sk-ant-org-key", http).NextAsync(
            new AssistantRequest("claude-opus-5-5", "s", [Asks("hi")], [], 100), CancellationToken.None);

        Assert.Equal((1234L, 56L), (step.InputTokens, step.OutputTokens));
    }

    [Fact]
    public async Task The_openai_adapter_reports_its_usage_and_a_server_that_reports_none_counts_as_zero()
    {
        StandIn api = new(
            """
            {"id":"c-1","object":"chat.completion","created":1,"model":"gpt-test",
             "choices":[{"index":0,"message":{"role":"assistant","content":"Hi."},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":321,"completion_tokens":45,"total_tokens":366}}
            """,
            """
            {"id":"c-2","object":"chat.completion","created":1,"model":"llama3.3",
             "choices":[{"index":0,"message":{"role":"assistant","content":"Hi."},"finish_reason":"stop"}]}
            """);
        using HttpClient http = new(api);
        OpenAiAssistantModel model = new("sk-openai-org-key", http);
        AssistantRequest ask = new("gpt-test", "s", [Asks("hi")], [], 100);

        AssistantStep reported = await model.NextAsync(ask, CancellationToken.None);
        AssistantStep silent = await model.NextAsync(ask, CancellationToken.None);

        Assert.Equal((321L, 45L), (reported.InputTokens, reported.OutputTokens));
        Assert.Equal((0L, 0L), (silent.InputTokens, silent.OutputTokens));
        Assert.Equal("Hi.", silent.Text);
    }

    // ---- the endpoints, in a host of their own with the stores in memory

    /// <summary>The settings store, in memory.</summary>
    private sealed class Settings : IServerSettingStore
    {
        public string? Value { get; set; }

        public Task<StoredSetting?> ReadAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Value is null ? null : new StoredSetting(Value, DateTimeOffset.UtcNow));

        public Task<StoredSetting?> WriteAsync(string name, string? value, Guid? changedBy, CancellationToken cancellationToken)
        {
            StoredSetting? before = Value is null ? null : new StoredSetting(Value, DateTimeOffset.UtcNow);
            Value = value;

            return Task.FromResult(before);
        }
    }

    private sealed class Audit : IAuditLog
    {
        public Task RecordAsync(AuditEvent entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class MadeModels(IAssistantModel model) : IAssistantModels
    {
        public IAssistantModel Create(string provider, string? key, Uri? endpoint = null) => model;
    }

    private static readonly SecretProtector Sealer = new(1, SecretProtector.GenerateKey());

    private static async Task<WebApplication> ServeAsync(Settings settings, IAssistantUsageStore usage, IAssistantModel? model = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IServerSettingStore>(settings);
        builder.Services.AddSingleton(usage);
        builder.Services.AddSingleton(Sealer);
        builder.Services.AddSingleton<IAssistantModels>(new MadeModels(model ?? new Reports(10, 5)));
        builder.Services.AddSingleton<IAuditLog>(new Audit());
        builder.Services.AddSingleton(new McpPipeline());
        WebApplication app = builder.Build();

        // Who is calling, from a header: the test's stand-in for authentication.
        app.Use((context, next) =>
        {
            string who = context.Request.Headers["X-Who"].ToString();
            context.Features.Set(new RequestPrincipal(
                new Principal(Guid.NewGuid(), PrincipalKind.User, who, who, isDisabled: false), Guid.NewGuid(),
                Authorization.Resolve(UserTypes.Unrestricted, [who.StartsWith("admin", StringComparison.Ordinal) ? Roles.Administrator : Roles.User])));

            return next(context);
        });

        AssistantEndpoints.Map(app);
        await app.StartAsync();

        return app;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        WebApplication app, HttpMethod method, string path, string who, string? json = null)
    {
        using HttpClient client = app.GetTestClient();
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Who", who);

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Settings Stored(long? organisation, long? member) => new() { Value = OnWith(organisation, member).Format() };

    [Fact]
    public async Task A_member_over_the_organisations_budget_is_refused_with_429_that_names_the_limit_and_the_reset()
    {
        InMemoryAssistantUsageStore usage = new();
        await usage.AddAsync(new AssistantTokenUse("can", "chat", "anthropic", "m", 900, 100), DateTimeOffset.UtcNow, CancellationToken.None);
        await using WebApplication app = await ServeAsync(Stored(1000, null), usage);

        (HttpStatusCode status, JsonElement body) = await SendAsync(app, HttpMethod.Post, "/content/assistant/turn", "ayse", """{"message":"hello"}""");

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        string message = body.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("Your organization has used its monthly assistant budget (1,000 of 1,000 tokens)", message, StringComparison.Ordinal);
        Assert.Contains($"resets on {AssistantBudget.ResetsAfter(DateTimeOffset.UtcNow).ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)} (UTC)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_member_over_their_own_budget_is_refused_and_another_member_is_not()
    {
        InMemoryAssistantUsageStore usage = new();
        await usage.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 250, 50), DateTimeOffset.UtcNow, CancellationToken.None);
        await using WebApplication app = await ServeAsync(Stored(null, 300), usage);

        (HttpStatusCode refused, JsonElement body) = await SendAsync(app, HttpMethod.Post, "/content/assistant/turn", "ayse", """{"message":"hello"}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused);
        Assert.Contains("You have used your monthly assistant allowance (300 of 300 tokens)", body.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

        // can has used nothing: past the budget check the turn is stopped by the pipeline that this host does not have (503).
        (HttpStatusCode other, _) = await SendAsync(app, HttpMethod.Post, "/content/assistant/turn", "can", """{"message":"hello"}""");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, other);
    }

    [Fact]
    public async Task A_turn_that_only_answers_changes_already_waiting_is_let_through_at_the_limit()
    {
        InMemoryAssistantUsageStore usage = new();
        await usage.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 500, 500), DateTimeOffset.UtcNow, CancellationToken.None);
        await using WebApplication app = await ServeAsync(Stored(1000, null), usage);

        (HttpStatusCode status, _) = await SendAsync(app, HttpMethod.Post, "/content/assistant/turn", "ayse",
            """{"conversation":[{"role":"user","text":"x"}],"decisions":{"a":true}}""");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, status);
    }

    [Fact]
    public async Task A_helper_is_counted_under_its_place_and_refused_over_the_budget()
    {
        InMemoryAssistantUsageStore usage = new();
        await using WebApplication app = await ServeAsync(Stored(100, null), usage, new Reports(60, 30));

        (HttpStatusCode first, JsonElement answered) = await SendAsync(app, HttpMethod.Post, "/content/assistant/help", "ayse",
            """{"place":"arcade","request":"the name"}""");
        Assert.Equal(HttpStatusCode.OK, first);
        Assert.Equal("$feature.NAME", answered.GetProperty("text").GetString());

        AssistantUsageReport report = await usage.ReportAsync(InMemoryAssistantUsageStore.MonthOf(DateTimeOffset.UtcNow), CancellationToken.None);
        Assert.Equal("arcade", Assert.Single(report.ByPlace).Name);
        Assert.Equal(90, report.Organisation.Tokens);

        // 90 of 100: still under, so one more is let in; it takes the total past the limit, and the next is refused.
        (HttpStatusCode second, _) = await SendAsync(app, HttpMethod.Post, "/content/assistant/help", "ayse", """{"place":"arcade","request":"again"}""");
        Assert.Equal(HttpStatusCode.OK, second);
        (HttpStatusCode third, _) = await SendAsync(app, HttpMethod.Post, "/content/assistant/help", "ayse", """{"place":"arcade","request":"again"}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, third);
    }

    [Fact]
    public async Task The_availability_answer_carries_the_tighter_budget_and_none_when_no_limit_is_set()
    {
        InMemoryAssistantUsageStore usage = new();
        await usage.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "m", 80, 0), DateTimeOffset.UtcNow, CancellationToken.None);

        await using (WebApplication limited = await ServeAsync(Stored(1000, 100), usage))
        {
            (_, JsonElement body) = await SendAsync(limited, HttpMethod.Get, "/content/assistant", "ayse");
            JsonElement budget = body.GetProperty("budget");
            Assert.Equal("member", budget.GetProperty("scope").GetString());
            Assert.Equal((80L, 100L, false), (budget.GetProperty("used").GetInt64(), budget.GetProperty("limit").GetInt64(), budget.GetProperty("exhausted").GetBoolean()));
            Assert.Equal(AssistantBudget.ResetsAfter(DateTimeOffset.UtcNow), budget.GetProperty("resets").GetDateTimeOffset());
        }

        await using WebApplication free = await ServeAsync(Stored(null, null), usage);
        (_, JsonElement unlimited) = await SendAsync(free, HttpMethod.Get, "/content/assistant", "ayse");
        Assert.Equal(JsonValueKind.Null, unlimited.GetProperty("budget").ValueKind);
    }

    [Fact]
    public async Task The_usage_answer_has_the_organisation_and_its_members_places_and_models_and_is_for_administrators()
    {
        InMemoryAssistantUsageStore usage = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await usage.AddAsync(new AssistantTokenUse("ayse", "chat", "anthropic", "claude-x", 100, 40), now, CancellationToken.None);
        await usage.AddAsync(new AssistantTokenUse("can", "arcade", "openai", "gpt-y", 7, 3), now, CancellationToken.None);
        await using WebApplication app = await ServeAsync(Stored(1000, 100), usage);

        (HttpStatusCode refused, _) = await SendAsync(app, HttpMethod.Get, "/admin/settings/assistant/usage", "ayse");
        Assert.Equal(HttpStatusCode.Forbidden, refused);

        (HttpStatusCode status, JsonElement body) = await SendAsync(app, HttpMethod.Get, "/admin/settings/assistant/usage", "admin");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal($"{now.Year:D4}-{now.Month:D2}", body.GetProperty("month").GetString());
        Assert.True(body.GetProperty("current").GetBoolean());
        Assert.Equal((1000L, 100L), (body.GetProperty("monthlyTokens").GetInt64(), body.GetProperty("memberMonthlyTokens").GetInt64()));
        Assert.Equal((150L, 2L), (body.GetProperty("organization").GetProperty("tokens").GetInt64(), body.GetProperty("organization").GetProperty("calls").GetInt64()));
        Assert.Equal(["ayse", "can"], body.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        Assert.Equal(["chat", "arcade"], body.GetProperty("places").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        JsonElement model = body.GetProperty("models")[0];
        Assert.Equal(("claude-x", "anthropic", 140L), (model.GetProperty("name").GetString(), model.GetProperty("provider").GetString(), model.GetProperty("tokens").GetInt64()));

        (HttpStatusCode past, JsonElement empty) = await SendAsync(app, HttpMethod.Get, "/admin/settings/assistant/usage?month=2020-01", "admin");
        Assert.Equal(HttpStatusCode.OK, past);
        Assert.False(empty.GetProperty("current").GetBoolean());
        Assert.Equal(0, empty.GetProperty("organization").GetProperty("calls").GetInt64());

        (HttpStatusCode wrong, _) = await SendAsync(app, HttpMethod.Get, "/admin/settings/assistant/usage?month=December", "admin");
        Assert.Equal(HttpStatusCode.BadRequest, wrong);
    }

    [Fact]
    public async Task The_budgets_are_accepted_shown_cleared_and_refused_when_out_of_range()
    {
        Settings settings = new();
        await using WebApplication app = await ServeAsync(settings, new InMemoryAssistantUsageStore());

        (HttpStatusCode saved, JsonElement shown) = await SendAsync(app, HttpMethod.Put, "/admin/settings/assistant", "admin",
            """{"connections":[],"uses":{},"monthlyTokens":5000000,"memberMonthlyTokens":250000}""");
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.Equal((5_000_000L, 250_000L), (shown.GetProperty("monthlyTokens").GetInt64(), shown.GetProperty("memberMonthlyTokens").GetInt64()));
        Assert.Equal(5_000_000, AssistantSettings.Parse(settings.Value).MonthlyTokens);

        (_, JsonElement read) = await SendAsync(app, HttpMethod.Get, "/admin/settings/assistant", "admin");
        Assert.Equal(250_000L, read.GetProperty("memberMonthlyTokens").GetInt64());
        Assert.Equal(10_000_000_000L, read.GetProperty("mostMonthlyTokens").GetInt64());

        foreach (string bad in new[] { "0", "-1", "10000000001" })
        {
            (HttpStatusCode refused, JsonElement why) = await SendAsync(app, HttpMethod.Put, "/admin/settings/assistant", "admin",
                $$"""{"connections":[],"uses":{},"monthlyTokens":{{bad}}}""");
            Assert.Equal(HttpStatusCode.BadRequest, refused);
            Assert.Contains("whole number of tokens from 1 to 10,000,000,000", why.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(5_000_000, AssistantSettings.Parse(settings.Value).MonthlyTokens);

        (_, JsonElement cleared) = await SendAsync(app, HttpMethod.Put, "/admin/settings/assistant", "admin", """{"connections":[],"uses":{}}""");
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("monthlyTokens").ValueKind);
        Assert.Null(AssistantSettings.Parse(settings.Value).MemberMonthlyTokens);

        (HttpStatusCode member, _) = await SendAsync(app, HttpMethod.Put, "/admin/settings/assistant", "ayse", """{"monthlyTokens":5}""");
        Assert.Equal(HttpStatusCode.Forbidden, member);
    }
}
