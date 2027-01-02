using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Graticula.Platform.Catalog;
using Xunit;

namespace Graticula.Platform.Tests;

/// <summary>ADR-387 §5.1 and §5.2: what a workflow is held to, and how a job moves through one.</summary>
public sealed class WorkflowEngineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static WorkflowTemplate Template(string steps, string paths, string fields = "[]") => Read(steps, paths, fields).Workflow!.Templates[0];

    private static (WorkflowDefinition? Workflow, string? Why) Read(string steps, string paths, string fields = "[]") => WorkflowDefinition.Read(
        $$"""{ "templates": [ { "id": "t", "name": "Inspect", "fields": {{fields}}, "steps": {{steps}}, "paths": {{paths}} } ] }""");

    private static WorkflowJobState Job() => new(
        7, "Hydrant 12", "open", "medium", "ayse", WorkflowAssignee.Anyone, null, ImmutableDictionary<string, string>.Empty, ImmutableDictionary<string, string>.Empty, null, []);

    private static string At(WorkflowJobState job) => string.Join(",", job.At.Select(a => $"{a.Step}:{a.State}"));

    private static WorkflowJobState Finish(WorkflowTemplate t, WorkflowJobState job, string step, string? answer = null) =>
        WorkflowEngine.Finish(t, job, step, answer, "ayse", false, false, Now).Job;

    [Fact]
    public void Two_ways_run_side_by_side_and_a_step_that_joins_them_waits_for_both()
    {
        WorkflowTemplate t = Template(
            """[{"id":"a","name":"A","kind":"manual"},{"id":"b","name":"B","kind":"manual"},{"id":"c","name":"C","kind":"manual"},{"id":"d","name":"D","kind":"manual","join":true}]""",
            """[{"from":"a","to":"b"},{"from":"a","to":"c"},{"from":"b","to":"d"},{"from":"c","to":"d"}]""");
        WorkflowJobState job = Finish(t, WorkflowEngine.Start(t, Job(), "ayse", Now).Job, "a");
        Assert.Equal("b:active,c:active", At(job));
        job = Finish(t, job, "b");
        Assert.Equal("c:active,d:waiting", At(job));
        Assert.Throws<WorkflowException>(() => Finish(t, job, "d"));
        job = Finish(t, job, "c");
        Assert.Equal("d:active", At(job));
        Assert.Equal("done", Finish(t, job, "d").Status);
    }

    [Fact]
    public void A_joining_step_does_not_wait_for_a_way_that_was_not_taken()
    {
        WorkflowTemplate t = Template(
            """[{"id":"q","name":"Leaking?","kind":"question"},{"id":"fix","name":"Repair","kind":"manual"},{"id":"end","name":"Report","kind":"manual","join":true}]""",
            """[{"from":"q","to":"fix","label":"Yes"},{"from":"q","to":"end","label":"No"},{"from":"fix","to":"end"}]""");
        WorkflowJobState job = WorkflowEngine.Start(t, Job(), "ayse", Now).Job;
        Assert.Throws<WorkflowException>(() => Finish(t, job, "q", "Perhaps"));
        job = Finish(t, job, "q", "No");
        Assert.Equal("end:active", At(job));
        Assert.Equal("No", job.Answers["q"]);
    }

    [Fact]
    public void An_answer_that_names_no_step_ends_the_job()
    {
        WorkflowTemplate t = Template(
            """[{"id":"a","name":"Do","kind":"manual"},{"id":"q","name":"Good?","kind":"question"}]""",
            """[{"from":"a","to":"q"},{"from":"q","label":"Yes"},{"from":"q","to":"a","label":"No"}]""");
        WorkflowJobState job = Finish(t, WorkflowEngine.Start(t, Job(), "ayse", Now).Job, "a");
        Assert.Equal("a:active", At(Finish(t, job, "q", "No")));
        Assert.Equal("done", Finish(t, job, "q", "Yes").Status);
    }

    [Fact]
    public void The_server_decides_and_sets_by_itself_and_stops_at_a_persons_step()
    {
        WorkflowTemplate t = Template(
            """
            [{"id":"a","name":"A","kind":"manual","needs":["pressure"]},{"id":"d","name":"Which","kind":"decide"},
             {"id":"s","name":"Raise","kind":"set","settings":{"values":{"job.priority":"critical","job.title":"{{job.title}}: {{field.pressure}} bar","job.due":"2"}}},
             {"id":"u","name":"Urgent","kind":"manual"},{"id":"n","name":"Usual","kind":"manual"}]
            """,
            """[{"from":"a","to":"d"},{"from":"d","to":"s","when":{"property":"field.pressure","is":"<","value":"10"}},{"from":"d","to":"n"},{"from":"s","to":"u"}]""",
            """[{"name":"pressure","label":"Pressure","type":"number"}]""");
        WorkflowJobState job = WorkflowEngine.Start(t, Job(), "ayse", Now).Job;
        Assert.Contains("Pressure", Assert.Throws<WorkflowException>(() => Finish(t, job, "a")).Message, StringComparison.Ordinal);

        WorkflowJobState low = Finish(t, job with { Fields = job.Fields.Add("pressure", "9") }, "a");
        Assert.Equal("u:active", At(low));
        Assert.Equal(("critical", "Hydrant 12: 9 bar", new DateOnly(2026, 12, 31)), (low.Priority, low.Title, low.Due));
        // 9 < 10 as numbers; as text it would not be.
        Assert.Equal("n:active", At(Finish(t, job with { Fields = job.Fields.Add("pressure", "10.5") }, "a")));
    }

    [Fact]
    public void What_fails_is_done_again_or_passed_over()
    {
        WorkflowTemplate t = Template(
            """[{"id":"w","name":"Tell","kind":"webhook","settings":{"url":"https://example.com/x"}},{"id":"b","name":"B","kind":"manual"}]""", """[{"from":"w","to":"b"}]""");
        WorkflowJobState job = WorkflowEngine.Start(t, Job(), "ayse", Now).Job;
        Assert.Equal("w:working", At(job));
        job = WorkflowEngine.Fail(t, job, "w", "It answered 500.", Now).Job;
        Assert.Equal("w:failed", At(job));
        Assert.Equal("w:working", At(WorkflowEngine.Retry(t, job, "w", "ayse", Now).Job));
        Assert.Equal("b:active", At(WorkflowEngine.Finish(t, job, "w", null, "ayse", false, true, Now).Job));
        Assert.Equal("b:active", At(WorkflowEngine.Move(t, job, "b", "ayse", Now).Job));
        Assert.Throws<WorkflowException>(() => WorkflowEngine.Finish(t, job with { Status = "held" }, "w", null, "", false, true, Now));
    }

    [Fact]
    public void A_job_goes_back_to_a_step_it_was_at()
    {
        WorkflowTemplate t = Template(
            """[{"id":"a","name":"Do","kind":"manual"},{"id":"q","name":"Good?","kind":"question"},{"id":"z","name":"File","kind":"manual"}]""",
            """[{"from":"a","to":"q"},{"from":"q","to":"a","label":"Again"},{"from":"q","to":"z","label":"Good"}]""");
        WorkflowJobState job = Finish(t, WorkflowEngine.Start(t, Job(), "ayse", Now).Job, "a");
        Assert.Equal("a:active", At(Finish(t, job, "q", "Again")));
    }

    [Theory]
    [InlineData("""[]""", "[]", "no steps")]
    [InlineData("""[{"id":"a","name":"A","kind":"manual"},{"id":"b","name":"B","kind":"manual"}]""", "[]", "never come to")]
    [InlineData("""[{"id":"a","name":"A","kind":"question"}]""", "[]", "answer")]
    [InlineData("""[{"id":"a","name":"A","kind":"dance"}]""", "[]", "a kind there is not")]
    [InlineData("""[{"id":"a","name":"A","kind":"manual","needs":["x"]}]""", "[]", "a field there is not")]
    [InlineData("""[{"id":"a","name":"A","kind":"open","settings":{"url":"javascript:alert(1)"}}]""", "[]", "an address starts with")]
    [InlineData("""[{"id":"a","name":"A","kind":"webhook","settings":{"url":"https://{{field.x}}/a"}}]""", "[]", "written out")]
    [InlineData("""[{"id":"a","name":"A","kind":"webhook","settings":{"url":"/studio/x"}}]""", "[]", "an address starts with")]
    [InlineData("""[{"id":"a","name":"A","kind":"set"},{"id":"b","name":"B","kind":"set"}]""", """[{"from":"a","to":"b"},{"from":"b","to":"a"}]""", "never end")]
    [InlineData("""[{"id":"a","name":"A","kind":"job","settings":{"template":"no"}}]""", "[]", "a template there is not")]
    [InlineData("""[{"id":"a","name":"A","kind":"tool","settings":{"service":"../admin","task":"x"}}]""", "[]", "cannot be one")]
    [InlineData("""[{"id":"a","name":"A","kind":"manual","assign":{"to":"group"}}]""", "[]", "to nobody")]
    [InlineData("""[{"id":"a","name":"A","kind":"manual"}]""", """[{"from":"a","to":"b"}]""", "a step there is not")]
    public void What_would_fail_in_the_middle_of_a_job_is_refused_when_it_is_written(string steps, string paths, string why) =>
        Assert.Contains(why, Read(steps, paths).Why!, StringComparison.Ordinal);

    [Fact]
    public void A_step_that_failed_waits_on_the_managers_and_on_whoever_has_the_job()
    {
        WorkflowTemplate t = Template("""[{"id":"a","name":"A","kind":"manual","assign":{"to":"member","name":"Can"}}]""", "[]");
        WorkflowJobState job = Job() with { At = [new WorkflowAt("a", "active", Now, "ayse")] };
        Assert.Equal(["m:can"], WorkflowEngine.WaitsOn(t, job));

        WorkflowJobState failed = job with { At = [job.At[0] with { State = "failed" }] };
        Assert.Equal(["!", "m:ayse"], WorkflowEngine.WaitsOn(t, failed));
        Assert.Equal(["!", "m:deniz"], WorkflowEngine.WaitsOn(t, failed with { Assigned = new WorkflowAssignee("member", "Deniz") }));
        Assert.Empty(WorkflowEngine.WaitsOn(t, failed with { Status = "held" }));
    }

    [Fact]
    public void Reads_an_empty_workflow_and_refuses_what_is_not_one()
    {
        Assert.Empty(WorkflowDefinition.Read("{}").Workflow!.Templates);
        Assert.NotNull(WorkflowDefinition.Read("[]").Why);
        Assert.NotNull(WorkflowDefinition.Read("{").Why);
        Assert.NotNull(WorkflowDefinition.Read("""{"templates":[{"id":"t","name":5}]}""").Why);
        Assert.NotNull(WorkflowDefinition.Read("""{"templates":{},"creators":["x"]}""").Why);
        Assert.NotNull(WorkflowDefinition.Read("""{"templates":[],"templates":[]}""").Why);
    }

    [Fact]
    public void A_value_written_into_an_address_stays_one_part_of_it()
    {
        WorkflowJobState job = Job() with
        {
            Fields = ImmutableDictionary<string, string>.Empty.Add("a", "x&admin=1#/../"),
            Location = """{"type":"Polygon","coordinates":[[[28,40],[30,40],[30,42],[28,40]]]}""",
        };
        Assert.Equal("https://e.com/?q=x%26admin%3D1%23%2F..%2F&n=", WorkflowEngine.Fill("https://e.com/?q={{field.a}}&n={{field.none}}", job, address: true));
        Assert.Equal("29 41 7", WorkflowEngine.Fill("{{location.x}} {{ location.y }} {{job.number}}", job));
    }

    [Fact]
    public void A_field_still_empty_is_named_where_people_read_it()
    {
        WorkflowTemplate t = WorkflowDefinition.Read("""{"templates":[{"id":"t","name":"T","fields":[{"name":"c","label":"Condition","type":"text"}],"steps":[{"id":"s","name":"S","kind":"manual"}]}]}""").Workflow!.Templates[0];
        WorkflowJobState job = Job() with { Fields = ImmutableDictionary<string, string>.Empty };
        Assert.Equal("Write the Condition.", WorkflowEngine.Fill("Write the {{field.c}}.", job, template: t));
        Assert.Equal("Write the .", WorkflowEngine.Fill("Write the {{field.c}}.", job));
        Assert.Equal("Write the bad.", WorkflowEngine.Fill("Write the {{field.c}}.", job with { Fields = job.Fields.Add("c", "bad") }, template: t));
    }

    [Theory]
    [InlineData("number", "1e3", "1000")]
    [InlineData("date", "2026-12-29", "2026-12-29")]
    [InlineData("choice", "red", "red")]
    [InlineData("yesno", "yes", "yes")]
    [InlineData("text", "  ", null)]
    [InlineData("number", "one", "!")]
    [InlineData("date", "29.12.2026", "!")]
    [InlineData("choice", "blue", "!")]
    public void Keeps_a_fields_value_by_its_type(string type, string sent, string? kept)
    {
        WorkflowField field = new("f", "F", type, false, ["red"]);

        if (kept == "!")
        {
            Assert.Throws<WorkflowException>(() => WorkflowEngine.Normal(field, sent));
        }
        else
        {
            Assert.Equal(kept, WorkflowEngine.Normal(field, sent));
        }
    }
}
