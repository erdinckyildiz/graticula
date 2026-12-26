using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Graticula.Host;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// No page of the product loads the ArcGIS Maps SDK, and the security policy names no SDK origin.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-366](../../docs/adr/ADR-366-graticula-js-replaces-the-arcgis-maps-sdk.md) condition 1.</b> Esri's terms do
/// not allow the SDK in Graticula's pages, so Studio draws 2D maps with OpenLayers and scenes with CesiumJS, both
/// served from this origin. The SDK stays as a test tool under <c>tools/</c> and <c>tests/</c>, which are not shipped.
/// </para>
/// <para>
/// <b>Until 2026-12-25 this file was <c>MapSdkSettingTests</c></b>, which held ADR-034 condition 3: the SDK's address
/// and the policy that allowed it came from one setting, <c>Graticula:MapSdkUrl</c>. With no page loading the SDK
/// there is nothing for the setting to point at, so it is no longer read (ADR-366 §5.5), and what is asserted here is
/// its absence.
/// </para>
/// </remarks>
public sealed class NoPageLoadsTheMapSdkTests
{
    /// <summary>What a page that loads the SDK says somewhere: its address, its module names, its loaders.</summary>
    private static readonly string[] Signs =
    [
        "js.arcgis.com",
        "\"esri/",
        "'esri/",
        "surface.js",
        "loadSceneSdk",
        "loadSdk(",
    ];

    [Fact]
    public void The_console_policy_names_no_script_origin_but_its_own()
    {
        string policy = SecurityHeaders.ConsolePolicyFor();

        Assert.Contains("script-src 'self' 'wasm-unsafe-eval';", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("arcgis", policy, StringComparison.OrdinalIgnoreCase);
        // WebAssembly for CesiumJS's Draco decoder (ADR-269), and never script evaluation.
        Assert.DoesNotContain("'unsafe-eval'", policy.Replace("'wasm-unsafe-eval'", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>
    /// A deployment that still sets the old key starts, whatever the key says.
    /// </summary>
    /// <remarks>
    /// <b>ADR-032 §5's promise:</b> no deployment has to be reconfigured to start. The key used to be validated, and a
    /// value without its trailing slash stopped the server; a key nobody reads must not.
    /// </remarks>
    [Theory]
    [InlineData("https://js.arcgis.com/5.2/")]
    [InlineData("https://sdk.inside.example/arcgis/4.29")]
    [InlineData("not a url")]
    public void The_old_setting_is_ignored_whatever_it_says(string value)
    {
        HostSettings settings = Read([new("Graticula:MapSdkUrl", value)]);

        Assert.NotNull(settings);
    }

    /// <summary>
    /// No file Studio serves, apart from vendored libraries, carries a sign of the SDK.
    /// </summary>
    [Fact]
    public void No_served_file_carries_a_sign_of_the_sdk()
    {
        string wwwroot = Path.Combine(Root(), "src", "Graticula.Host", "wwwroot");
        string vendor = Path.Combine(wwwroot, "vendor") + Path.DirectorySeparatorChar;
        string locales = Path.Combine(wwwroot, "locales") + Path.DirectorySeparatorChar;

        List<string> found = [];

        foreach (string file in Directory.EnumerateFiles(wwwroot, "*", SearchOption.AllDirectories))
        {
            // A vendored library is someone else's text, and a locale is the words of pages already scanned here.
            if (file.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) || file.StartsWith(locales, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".js" or ".html" or ".css" or ".json"))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (string sign in Signs.Where(s => lines[i].Contains(s, StringComparison.Ordinal)))
                {
                    found.Add($"{Path.GetRelativePath(wwwroot, file)}:{i + 1} has {sign}");
                }
            }
        }

        Assert.True(
            found.Count == 0,
            "A served file loads or names the ArcGIS Maps SDK, which ADR-366 took out of the product because Esri's "
            + "terms do not allow it there. Draw with Graticula.MapView or Graticula.scene instead:\n  "
            + string.Join("\n  ", found.Take(40)));
    }

    /// <summary>The repository root: the folder holding CLAUDE.md.</summary>
    private static string Root()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }

    /// <summary>Settings read from the minimum a server needs, plus what a test says.</summary>
    private static HostSettings Read(IEnumerable<KeyValuePair<string, string?>> extra)
    {
        List<KeyValuePair<string, string?>> values =
        [
            new("Graticula:PlatformStore", "Host=localhost;Database=gis;Username=gis;Password=gis"),
            new("Graticula:SecretKey", Convert.ToBase64String(new byte[32])),
            new("Graticula:RequireHttps", "false"),
            .. extra,
        ];

        return HostSettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }
}
