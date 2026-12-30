using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Host.RasterFunctions;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>Registered raster functions — ADR-395: the zip, the arguments, and a rule and a chain that name one.</summary>
public sealed class CustomRasterFunctionTests
{
    private static readonly IReadOnlyList<RasterFunctionParameter> Steep =
    [
        new("raster", "raster", null, true, "Raster", string.Empty, null),
        new("zScale", "numeric", 2, false, "Scale", string.Empty, null),
        new("kind", "string", "x", false, "Kind", string.Empty, ["x", "y"]),
        new("limit", "numeric", null, true, "Limit", "the most it answers", null),
    ];

    [Fact]
    public void Arguments_are_read_by_what_the_function_takes()
    {
        Assert.True(Given("""{"Raster":"$$","ZSCALE":"3.5","kind":"Y","limit":7}""", out List<CustomRasterArgument> rasters, out JsonObject scalars, out _));
        Assert.Equal("raster", Assert.Single(rasters).Name);
        Assert.Equal("""{"zScale":3.5,"kind":"y","limit":7}""", scalars.ToJsonString());
    }

    [Theory]
    [InlineData("""{"limit":1,"azimuth":3}""", "takes no 'azimuth'")]
    [InlineData("""{}""", "needs 'limit': the most it answers")]
    [InlineData("""{"limit":"much"}""", "a number")]
    [InlineData("""{"limit":1,"kind":"z"}""", "one of x, y")]
    [InlineData("""{"limit":1,"raster":["$$"]}""", "one image")]
    [InlineData("""{"limit":1,"raster":"$$","Raster":"$$"}""", "twice")]
    public void An_argument_that_does_not_suit_is_refused(string arguments, string expected)
    {
        Assert.False(Given(arguments, out _, out _, out string? why));
        Assert.Contains(expected, why, StringComparison.Ordinal);
    }

    [Fact]
    public void The_image_is_what_a_function_without_one_is_applied_to_and_two_have_to_be_named()
    {
        Assert.True(Given("""{"limit":1}""", out List<CustomRasterArgument> rasters, out _, out _));
        Assert.Null(Assert.Single(rasters).Given);

        IReadOnlyList<RasterFunctionParameter> two = [.. "ab".Select(c => new RasterFunctionParameter(c.ToString(), "raster", null, true, "", "", null))];
        Assert.False(CustomRasterRegistry.Given("Two", two, [], out _, out _, out string? why));
        Assert.Contains("a and b", why, StringComparison.Ordinal);
        Assert.False(RasterFunctionParameter.RunOnAnImage(two));
        Assert.False(RasterFunctionParameter.RunOnAnImage(Steep));
        Assert.True(RasterFunctionParameter.RunOnAnImage([.. Steep.Take(3)]));
    }

    [Fact]
    public void A_zip_is_a_module_and_the_template_that_has_its_name()
    {
        byte[] zip = Zip(("Steep.py", "x"), ("help.py", "y"), ("Steep.rft.json",
            """{"name":"Steep slope","description":"How steep","arguments":{"type":"PythonAdapterFunctionArguments","zScale":{"name":"zScale","value":4},"limit":9}}"""));
        Assert.True(RasterFunctionPackage.TryRead(zip, out RasterFunctionPackage? package, out _));
        Assert.Equal(("Steep", "Steep slope", "How steep", false), (package!.Module, package.Name, package.Description, package.TemplateValuesUnread));
        Assert.Equal(["limit", "zScale"], package.Values.Keys.Order(StringComparer.Ordinal));

        zip = Zip(("Steep.py", "x"), ("Steep.rft.xml", "<RasterFunctionTemplate><Name>Steep slope</Name><Description>How</Description></RasterFunctionTemplate>"));
        Assert.True(RasterFunctionPackage.TryRead(zip, out package, out _));
        Assert.Equal(("Steep slope", "How", true), (package!.Name, package.Description, package.TemplateValuesUnread));

        Assert.True(RasterFunctionPackage.TryRead(Zip(("Steep.py", "x")), out package, out _));
        Assert.Null(package!.Name);
    }

    [Theory]
    [InlineData("a/Steep.py")]
    [InlineData("../Steep.py")]
    [InlineData("..\\Steep.py")]
    [InlineData("run.json")]
    [InlineData("C:Steep.py")]
    public void A_file_that_would_lie_elsewhere_is_refused(string name)
    {
        Assert.False(RasterFunctionPackage.TryRead(Zip((name, "x")), out _, out string? why));
        Assert.Contains("beside each other", why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zip_that_is_none_or_too_much_or_ambiguous_is_refused()
    {
        Assert.False(RasterFunctionPackage.TryRead([1, 2, 3], out _, out _));
        Assert.False(RasterFunctionPackage.TryRead(Zip(("a.txt", "x")), out _, out _));
        Assert.False(RasterFunctionPackage.TryRead(Zip(("a.py", "x"), ("b.py", "x")), out _, out _));
        Assert.False(RasterFunctionPackage.TryRead(Zip(("a.py", new string(' ', 9 * 1024 * 1024))), out _, out string? why));
        Assert.Contains("8 MB", why, StringComparison.Ordinal);
        Assert.False(RasterFunctionPackage.TryRead(Zip(("a.py", "x"), ("a.xml", "<!DOCTYPE a [<!ENTITY b 'c'>]><a><Name>&b;</Name></a>")), out _, out _));
    }

    [Fact]
    public async Task A_rule_and_a_chain_name_a_registered_function()
    {
        using IDisposable scope = CustomRasterFunctions.Use(new Fake());
        Assert.True(RasterFunction.TryParseRule("""{"rasterFunction":"twice"}""", out RasterFunction? rule, out string? error), error);
        Assert.Equal("Twice", rule!.Name);
        CoverageWindow made = await rule.ApplyAsync(new CoverageWindow(2, 1, 1, [1, 2]), 1, 1, Band, new CustomRasterPlace(0, 0, 1, 1, 3857), CancellationToken.None);
        Assert.Equal([2, 4], made.Samples);

        Assert.False(RasterFunction.TryParseRule("""{"rasterFunction":"Thrice"}""", out _, out error));
        Assert.Contains("Twice", error, StringComparison.Ordinal);
        Assert.False(RasterFunction.TryParseRule("""{"rasterFunction":"Twice","rasterFunctionArguments":{"r":{"url":"x/rest/services/a/ImageServer"}}}""", out _, out _));

        // A name of this server's own is never the registered one's.
        Assert.True(RasterFunction.TryParseRule("""{"rasterFunction":"Slope"}""", out rule, out _));
        Assert.Null(rule!.Custom);

        Assert.True(RasterChain.TryParse(
            """{"rasterFunction":"Twice","rasterFunctionArguments":{"r":{"rasterFunction":"Twice","rasterFunctionArguments":{"r":{"url":"https://h/rest/services/a/ImageServer"}}}}}""",
            null, out RasterChain? chain, out error), error);
        Assert.Equal(["Twice", "Twice"], chain!.Names);
        Assert.True(chain.TryFit([Band], out IReadOnlyList<BandInfo>? bands, out _));
        Assert.Single(bands!);
    }

    [Fact]
    public void Without_a_registry_there_are_only_this_server_s_own()
    {
        Assert.False(RasterFunction.TryParseRule("""{"rasterFunction":"Twice"}""", out _, out string? error));
        Assert.Contains("Hillshade", error, StringComparison.Ordinal);
        Assert.False(RasterFunction.TryParseRule("""{"rasterFunction":"Custom"}""", out _, out _));
    }

    private static readonly IReadOnlyList<BandInfo> Band = [new BandInfo(0, SampleKind.Real32, null, null, null)];

    private static bool Given(string arguments, out List<CustomRasterArgument> rasters, out JsonObject scalars, out string? why) =>
        CustomRasterRegistry.Given("Steep", Steep, (JsonObject)JsonNode.Parse(arguments)!, out rasters, out scalars, out why);

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using MemoryStream held = new();

        using (ZipArchive archive = new(held, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in files)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return held.ToArray();
    }

    private sealed class Fake : ICustomRasterRegistry
    {
        public IReadOnlyList<(string Name, string Description)> Ready => [("Twice", string.Empty)];

        public ICustomRasterFunction? Bind(string name, JsonObject arguments, out string? why)
        {
            why = null;
            return name.Equals("Twice", StringComparison.OrdinalIgnoreCase) ? new Twice(arguments["r"]) : null;
        }
    }

    private sealed class Twice(JsonNode? given) : ICustomRasterFunction
    {
        public string Name => "Twice";

        public int Margin => 0;

        public IReadOnlyList<CustomRasterArgument> Rasters => [new("r", given)];

        public bool Bytes => false;

        public IReadOnlyList<BandInfo>? Describe(IReadOnlyList<IReadOnlyList<BandInfo>> inputs, out string? why)
        {
            why = null;
            return RasterFunction.ResultBands;
        }

        public Task<CoverageWindow> ComputeAsync(IReadOnlyList<CustomRasterInput> inputs, CustomRasterPlace place, CancellationToken cancellationToken) =>
            Task.FromResult(new CoverageWindow(inputs[0].Window.Width, inputs[0].Window.Height, 1, [.. inputs[0].Window.Samples.Select(v => v * 2)]));
    }
}
