using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host;
using Graticula.Host.Notebooks;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>A machine of a site may run its notebooks and nothing else, with packages an administrator added — ADR-396.</summary>
public sealed class AMachineMayRunNotebooksAloneTests
{
    private static IConfiguration With(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void A_role_that_is_not_one_is_refused_by_name()
    {
        Assert.Equal(MachineRole.Everything, MachineRoles.Read(With()));
        Assert.Equal(MachineRole.Notebooks, MachineRoles.Read(With(("Graticula:Role", " Notebooks "))));
        Assert.Contains("notebook'", Assert.Throws<InvalidOperationException>(() => MachineRoles.Read(With(("Graticula:Role", "notebook")))).Message, StringComparison.Ordinal);
    }

    /// <summary>Between the two roles every kind of job has exactly one machine, or a job would wait for ever or be fought over.</summary>
    [Fact]
    public void Every_kind_of_job_is_taken_by_one_of_the_two()
    {
        foreach (JobKind kind in Enum.GetValues<JobKind>())
        {
            Assert.True(MachineRoles.Takes(MachineRole.Everything, kind));
            Assert.NotEqual(MachineRoles.Takes(MachineRole.Server, kind), MachineRoles.Takes(MachineRole.Notebooks, kind));
        }

        Assert.True(MachineRoles.Takes(MachineRole.Notebooks, JobKind.Notebook));
    }

    /// <summary>Two machines that differ only in what they are for are one site; a setting they must share still tells them apart.</summary>
    [Fact]
    public void The_two_roles_make_one_site()
    {
        IReadOnlyDictionary<string, string> server = SiteNode.AgreedSettings(With(("Graticula:Role", "server"), ("Graticula:Nodes", "2")));
        IReadOnlyDictionary<string, string> notebooks = SiteNode.AgreedSettings(With(
            ("Graticula:Role", "notebooks"), ("Graticula:Nodes", "2"), ("Graticula:Notebooks:Sessions", "12"), ("Graticula:Notebooks:Packages", "/p")));

        Assert.Empty(SiteNode.Differences(server, notebooks, "other"));
        Assert.Single(SiteNode.Differences(server, SiteNode.AgreedSettings(With(("Graticula:Nodes", "3"))), "other"));
    }

    [Theory]
    [InlineData("/healthz/ready", true)]
    [InlineData("/healthz/store", true)]
    [InlineData("/rest/info", true)]
    [InlineData("/rest/info/healthcheck", true)]
    [InlineData("/rest/services", false)]
    [InlineData("/admin/site/machines", false)]
    [InlineData("/sharing/rest/generateToken", false)]
    [InlineData("/", false)]
    public async Task A_client_is_answered_health_and_nothing_else(string path, bool answered)
    {
        DefaultHttpContext context = new();
        context.Request.Path = path;
        bool went = false;
        await MachineRoles.NotebooksOnlyAsync(context, () => { went = true; return Task.CompletedTask; });

        Assert.Equal(answered, went);
        Assert.Equal(answered ? 200 : 503, context.Response.StatusCode);
    }

    /// <summary>The file that names the environment in use is read as a name beside it, never as a path to somewhere else.</summary>
    [Fact]
    public async Task The_environment_in_use_is_a_folder_beside_its_name()
    {
        string folder = Directory.CreateTempSubdirectory("nbpk").FullName;

        try
        {
            Assert.Null(NotebookPackages.Current(null));
            Assert.Null(NotebookPackages.Current(folder));

            await File.WriteAllLinesAsync(Path.Combine(folder, "current"), ["env-20270101000000", "ABC"]);
            Assert.Equal("ABC", NotebookPackages.Current(folder)!.Value.Over);
            Assert.StartsWith(Path.Combine(folder, "env-20270101000000"), NotebookPackages.Current(folder)!.Value.Python, StringComparison.Ordinal);

            foreach (string bad in (string[])["../env-1", "env-1/../../etc", "/env-1", "other"])
            {
                await File.WriteAllLinesAsync(Path.Combine(folder, "current"), [bad, "ABC"]);
                Assert.Null(NotebookPackages.Current(folder));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_machine_learns_that_the_site_was_set_up_at_another()
    {
        ServerState state = new();
        state.RequireSetup();
        int asked = 0;

        await state.LearnAsync(
            _ => ++asked switch
            {
                1 => Task.FromResult(false),
                2 => throw new InvalidOperationException("the store is away"),
                _ => Task.FromResult(true),
            },
            CancellationToken.None,
            TimeSpan.FromMilliseconds(1)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(state.IsSetupPending);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void A_notebook_may_be_given_more_memory_than_a_tool()
    {
        ToolSettings tools = ToolSettings.From(With(("Graticula:Tools:MemoryMegabytes", "2048"), ("Graticula:Tools:Python", "py")));
        ToolSettings given = NotebookSettings.From(With(("Graticula:Notebooks:MemoryMegabytes", "8192"))).For(tools, "/added/python");

        Assert.Equal(8192L * 1024 * 1024, given.MemoryBytes);
        Assert.Equal("/added/python", given.Python);
        Assert.Equal(tools, NotebookSettings.From(With()).For(tools, null));
    }

    [Fact]
    public void What_a_machine_offers_comes_back_from_its_row()
    {
        NotebookOffer offer = new(5, 30, 120, 4096, "3.12.3", [new("numpy", "2.1.0")], null, null);
        NotebookOffer back = NotebookOffer.From(offer.Json())!;

        Assert.Equal(offer with { Packages = [] }, back with { Packages = [] });
        Assert.Equal(offer.Packages, back.Packages);
        Assert.Null(NotebookOffer.From("not json"));
    }
}
