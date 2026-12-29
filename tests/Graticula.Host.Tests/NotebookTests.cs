using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Host.Notebooks;
using Graticula.Platform.Catalog;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>What a notebook's file says, what one may ask the server for, and when its tasks run — ADR-385.</summary>
public sealed class NotebookTests
{
    private const string Two = """
        {"cells":[
          {"cell_type":"markdown","id":"w","metadata":{},"source":"# Words"},
          {"cell_type":"code","id":"a","metadata":{"tags":["parameters"]},"source":["year = 2026\n","name = 'Oak'"],"outputs":[],"execution_count":null},
          {"cell_type":"code","metadata":{},"source":"print(year)","outputs":[{"output_type":"stream","name":"stdout","text":"old"}],"execution_count":4},
          {"cell_type":"code","id":"e","metadata":{},"source":"  ","outputs":[]}],
         "metadata":{"kept":1},"nbformat":4,"nbformat_minor":5}
        """;

    [Theory]
    [InlineData("not json", "not JSON")]
    [InlineData("[]", "no cells")]
    [InlineData("""{"worksheets":[]}""", "before 4")]
    public void A_file_that_is_no_notebook_says_why(string text, string why) =>
        Assert.Contains(why, NotebookDocument.Read(text).Why, StringComparison.Ordinal);

    [Fact]
    public void A_run_is_given_its_values_after_the_cell_that_names_them()
    {
        JsonObject notebook = NotebookDocument.Read(Two).Notebook!;

        Assert.Equal(["a", "cell-2"], NotebookDocument.Cells(notebook, null).Select(c => c.Cell));

        List<(string Cell, string Code)> cells = NotebookDocument.Cells(notebook, new JsonObject { ["name"] = "it's \"one\"\n", ["year"] = 2030 });

        Assert.Equal(["a", NotebookDocument.Given, "cell-2"], cells.Select(c => c.Cell));
        Assert.DoesNotContain("it's", cells[1].Code.Split('\n').First(l => l.StartsWith("year", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("year = _json.loads(\"2030\")", cells[1].Code, StringComparison.Ordinal);
        Assert.Equal(5, cells[1].Code.Split('\n').Length + 1);
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("1a")]
    [InlineData("import")]
    [InlineData("x; print(1)")]
    public void A_value_is_named_as_Python_names_one(string name) =>
        Assert.NotNull(NotebookDocument.ParametersRefusal(new JsonObject { [name] = 1 }));

    [Fact]
    public void A_run_kept_in_the_notebook_changes_its_outputs_and_nothing_else()
    {
        JsonObject notebook = NotebookDocument.Read(Two).Notebook!;
        static JsonObject Said(string text) => new() { ["output_type"] = "stream", ["name"] = "stdout", ["text"] = text };

        JsonObject kept = NotebookDocument.With(notebook, new Dictionary<string, (int?, JsonArray)> { ["cell-2"] = (1, [Said("20"), Said("30\n")]) });

        Assert.Equal("2030\n", (string?)kept["cells"]![2]!["outputs"]![0]!["text"]);
        Assert.Single(kept["cells"]![2]!["outputs"]!.AsArray());
        Assert.Equal(1, (int?)kept["metadata"]!["kept"]);
        Assert.Equal("old", (string?)notebook["cells"]![2]!["outputs"]![0]!["text"]);
    }

    [Theory]
    [InlineData("GET", "/rest/services/hosted/trees/FeatureServer/0/query")]
    [InlineData("POST", "/rest/services/hosted/trees/FeatureServer/0/applyEdits")]
    [InlineData("POST", "/sharing/rest/content/users/ada/addItem")]
    [InlineData("GET", "/sharing/rest/community/self")]
    [InlineData("POST", "/admin/coverages/upload")]
    public void A_notebook_reaches_services_and_content(string method, string path) => Assert.Null(NotebookDoor.Refusal(method, path));

    [Theory]
    [InlineData("DELETE", "/rest/services/hosted/trees/FeatureServer/0")]
    [InlineData("POST", "/admin/users")]
    [InlineData("GET", "/admin/coverages/upload")]
    [InlineData("POST", "/sharing/rest/generateToken")]
    [InlineData("POST", "/sharing/rest/community/users/ada/update")]
    [InlineData("POST", "/sharing/rest/community/users/ada/createTask")]
    [InlineData("GET", "/rest/servicesx")]
    [InlineData("GET", "/rest/services/../admin/users")]
    [InlineData("GET", "/rest/services/%2e%2e/admin/users")]
    [InlineData("GET", "/rest/services/a%2F..%2Fadmin")]
    [InlineData("GET", "/rest/services//x")]
    [InlineData("GET", "/rest/services/a?f=json")]
    [InlineData("GET", "/rest/services/a\n")]
    [InlineData("GET", "https://example.com/rest/services/a")]
    public void A_notebook_administers_nothing_and_writes_its_path_one_way(string method, string path) => Assert.NotNull(NotebookDoor.Refusal(method, path));

    [Fact]
    public void A_task_is_scheduled_from_its_fields_or_from_one_object()
    {
        static Func<string, string?> Sent(params (string Name, string Value)[] fields) => name => fields.Where(f => f.Name == name).Select(f => f.Value).FirstOrDefault();

        Assert.Equal("0 30 2 * * ?", PortalEndpoints.CronOf(Sent(("minute", "30"), ("hour", "2")), null).Cron);
        Assert.Equal("0 30 2 ? * MON", PortalEndpoints.CronOf(Sent(("cronSchedule", """{"minute":"30","hour":"2","dayOfMonth":"*","month":"*","dayOfWeek":"MON"}""")), null).Cron);
        Assert.Equal("0 45 2 ? * MON", PortalEndpoints.CronOf(Sent(("minute", "45")), "0 30 2 ? * MON").Cron);
        Assert.Contains("every 15 minutes", PortalEndpoints.CronOf(Sent(("minute", "0/5"), ("hour", "*")), null).Why, StringComparison.Ordinal);
        Assert.NotNull(PortalEndpoints.CronOf(Sent(("hour", "2")), null).Why);
        Assert.NotNull(PortalEndpoints.CronOf(Sent(("minute", "61"), ("hour", "2")), null).Why);
    }

    [Fact]
    public void A_task_whose_times_were_missed_runs_once()
    {
        DateTimeOffset made = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        PortalTask task = new(Guid.NewGuid(), Guid.NewGuid(), "ada", "t", "ExecuteNotebook", "i", "0 0 2 * * ?", "{}", null, 0, true, "https://x", made, made, null);

        Assert.False(NotebookRunner.IsDue(task, made.AddHours(1)));
        Assert.True(NotebookRunner.IsDue(task, made.AddDays(5)));
        Assert.False(NotebookRunner.IsDue(task with { LastRun = made.AddDays(5) }, made.AddDays(5).AddHours(1)));
        Assert.False(NotebookRunner.IsDue(task with { Active = false }, made.AddDays(5)));
        Assert.False(NotebookRunner.IsDue(task with { Changed = made.AddDays(5) }, made.AddDays(5).AddHours(1)));
    }
}
