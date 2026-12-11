using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// What an MCP tool's request carries into the server's pipeline, and what comes back — ADR-341 §2 C, §5.3. The pipeline
/// here is a stand-in that reports what it was given; the real one is driven by <c>McpToolsThroughTheServerTests</c>.
/// </summary>
public sealed class McpInProcessRestTests
{
    private static DefaultHttpContext Outer(string? authorization, string? cookie = null)
    {
        DefaultHttpContext outer = new() { RequestServices = new ServiceCollection().BuildServiceProvider() };
        outer.Request.Scheme = "https";
        outer.Request.Host = new HostString("gis.example.org");
        outer.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");

        if (authorization is not null)
        {
            outer.Request.Headers.Authorization = authorization;
        }

        if (cookie is not null)
        {
            outer.Request.Headers.Cookie = cookie;
            outer.Request.Headers.Origin = "https://elsewhere.example";
        }

        return outer;
    }

    /// <summary>A pipeline that writes back what it received, as JSON.</summary>
    private static async Task EchoAsync(HttpContext inner)
    {
        string body = await new StreamReader(inner.Request.Body).ReadToEndAsync();
        string seen = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["method"] = inner.Request.Method,
            ["path"] = inner.Request.Path.Value,
            ["query"] = inner.Request.QueryString.Value,
            ["host"] = inner.Request.Host.Value,
            ["scheme"] = inner.Request.Scheme,
            ["authorization"] = inner.Request.Headers.Authorization.ToString(),
            ["cookie"] = inner.Request.Headers.Cookie.ToString(),
            ["origin"] = inner.Request.Headers.Origin.ToString(),
            ["address"] = inner.Connection.RemoteIpAddress?.ToString(),
            ["contentType"] = inner.Request.ContentType,
            ["body"] = body,
            ["hasBody"] = inner.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody.ToString(),
        });

        inner.Response.StatusCode = 201;
        inner.Response.ContentType = "application/json";
        await inner.Response.WriteAsync(seen);
    }

    [Fact]
    public async Task The_inner_request_is_the_callers_and_carries_nothing_a_browser_would_add()
    {
        InProcessRest rest = new(Outer("Bearer abc.def", cookie: "gis-session=browser"), EchoAsync);

        RestAnswer answer = await rest.SendAsync(
            new RestRequest("POST", "/rest/services/hosted/roads/FeatureServer/0/applyEdits",
                new Dictionary<string, string> { ["f"] = "json" },
                Form: new Dictionary<string, string> { ["deletes"] = "1,2" }),
            CancellationToken.None);

        Assert.Equal(201, answer.Status);
        var seen = answer.Json!;
        Assert.Equal("POST", seen["method"]!.GetValue<string>());
        Assert.Equal("/rest/services/hosted/roads/FeatureServer/0/applyEdits", seen["path"]!.GetValue<string>());
        Assert.Equal("?f=json", seen["query"]!.GetValue<string>());
        Assert.Equal("gis.example.org", seen["host"]!.GetValue<string>());
        Assert.Equal("https", seen["scheme"]!.GetValue<string>());
        Assert.Equal("Bearer abc.def", seen["authorization"]!.GetValue<string>());
        Assert.Equal(string.Empty, seen["cookie"]!.GetValue<string>());
        Assert.Equal(string.Empty, seen["origin"]!.GetValue<string>());
        Assert.Equal("203.0.113.9", seen["address"]!.GetValue<string>());
        Assert.Equal("application/x-www-form-urlencoded", seen["contentType"]!.GetValue<string>());
        Assert.Equal("deletes=1%2C2", seen["body"]!.GetValue<string>());
        Assert.Equal("True", seen["hasBody"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_name_with_a_space_reaches_the_pipeline_decoded_as_kestrel_hands_it_over()
    {
        InProcessRest rest = new(Outer("Bearer abc.def"), EchoAsync);

        RestAnswer answer = await rest.SendAsync(
            new RestRequest("GET", "/rest/services/Utilities/PrintingTools/GPServer/Get%20Layout%20Templates%20Info%20Task"), CancellationToken.None);

        Assert.Equal("/rest/services/Utilities/PrintingTools/GPServer/Get Layout Templates Info Task", answer.Json!["path"]!.GetValue<string>());
    }

    [Fact]
    public void An_escaped_slash_stays_escaped_so_one_segment_does_not_become_two()
    {
        Assert.Equal("/rest/services/a%2Fb/FeatureServer", InProcessRest.Decoded("/rest/services/a%2Fb/FeatureServer"));
        Assert.Equal("/rest/services/a%2Fb/FeatureServer", InProcessRest.Decoded("/rest/services/a%2fb/FeatureServer"));
        Assert.Equal("/x/a b/c", InProcessRest.Decoded("/x/a%20b/c"));
    }

    [Fact]
    public async Task Only_a_bearer_header_is_carried()
    {
        InProcessRest rest = new(Outer("Basic dXNlcjpwYXNz"), EchoAsync);

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/rest/whoami"), CancellationToken.None);

        Assert.Equal(string.Empty, answer.Json!["authorization"]!.GetValue<string>());
        Assert.Equal("False", answer.Json!["hasBody"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_json_body_and_a_file_arrive_whole()
    {
        InProcessRest rest = new(Outer("Bearer t"), EchoAsync);

        RestAnswer json = await rest.SendAsync(new RestRequest("PUT", "/admin/members/bob/role", Json: """{"role":"user"}"""),
            CancellationToken.None);
        Assert.Equal("""{"role":"user"}""", json.Json!["body"]!.GetValue<string>());
        Assert.StartsWith("application/json", json.Json!["contentType"]!.GetValue<string>(), StringComparison.Ordinal);

        RestAnswer file = await rest.SendAsync(new RestRequest("POST", "/a", Form: new Dictionary<string, string> { ["f"] = "json" },
            File: new RestFile("attachment", "note.txt", "text/plain", Encoding.UTF8.GetBytes("hello there"))), CancellationToken.None);
        Assert.StartsWith("multipart/form-data", file.Json!["contentType"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("hello there", file.Json!["body"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("filename=note.txt", file.Json!["body"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_past_the_ceiling_is_cut_and_says_so()
    {
        InProcessRest rest = new(Outer(null), async c => await c.Response.WriteAsync(new string('x', 5000)), ceiling: 1000);

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/big"), CancellationToken.None);

        Assert.True(answer.Truncated);
        Assert.Equal(1000, answer.Body.Length);
        Assert.Null(answer.Json);
    }

    [Fact]
    public async Task OnStarting_runs_before_the_body_as_the_listener_runs_it()
    {
        InProcessRest rest = new(Outer(null), async c =>
        {
            c.Response.OnStarting(() =>
            {
                c.Response.ContentType = "application/json";
                return Task.CompletedTask;
            });
            await c.Response.WriteAsync("{}");
        });

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/x"), CancellationToken.None);

        Assert.Equal("application/json", answer.ContentType);
    }

    [Fact]
    public async Task A_request_that_outlives_its_time_is_answered_504()
    {
        InProcessRest rest = new(Outer(null), async c => await Task.Delay(Timeout.Infinite, c.RequestAborted),
            timeout: TimeSpan.FromMilliseconds(100));

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/slow"), CancellationToken.None);

        Assert.Equal(504, answer.Status);
        Assert.True(answer.Refused);
    }

    [Fact]
    public async Task A_failure_in_front_of_the_exception_handler_is_a_500_that_names_no_internals()
    {
        InProcessRest rest = new(Outer(null), _ => throw new InvalidOperationException("connection string Password=hunter2"));

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/x"), CancellationToken.None);

        Assert.Equal(500, answer.Status);
        Assert.DoesNotContain("hunter2", answer.Text, StringComparison.Ordinal);
    }
}
