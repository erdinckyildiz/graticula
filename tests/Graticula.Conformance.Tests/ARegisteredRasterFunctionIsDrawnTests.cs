using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-395: a Python raster function registered through ArcGIS's door is listed by an image service, answers by its name with the
/// arguments it is given, and is gone when it is deleted.
/// </summary>
public sealed class ARegisteredRasterFunctionIsDrawnTests : ArcGisClient
{
    private const string Door = "/arcgis/admin/services/types/customrasterfunctions";

    private const string Source = """
        class NAME():
            def getParameterInfo(self):
                return [{'name': 'raster', 'dataType': 'raster', 'required': True},
                        {'name': 'Level', 'dataType': 'numeric', 'value': 7, 'required': False}]
            def getConfiguration(self, **scalars):
                self.level = scalars['level']
                return {'inheritProperties': 4 | 8}
            def updateRasterInfo(self, **kwargs):
                kwargs['output_info'].update(pixelType='f4', bandCount=1, statistics=({'minimum': 0, 'maximum': 100},))
                return kwargs
            def updatePixels(self, tlc, shape, props, **pixelBlocks):
                pixelBlocks['output_pixels'] = pixelBlocks['raster_pixels'][:1] * 0.0 + self.level
                return pixelBlocks
        """;

    [Fact]
    public async Task A_function_is_registered_listed_applied_and_deleted()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");

        string name = $"Zz{Guid.NewGuid():N}"[..14];
        string service = $"{root}/rest/services/hosted/{name}/ImageServer";
        string? id = null;

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(Image())), "file", "rgb.tif");
            form.Add(new StringContent(name), "name");
            await PostAsync(root + "/admin/coverages/upload", form, token!);
        }

        try
        {
            // What does not load is refused, and nothing is kept.
            JsonElement broken = await RegisterAsync(root, token!, name, "class (");
            Assert.Contains("SyntaxError", broken.GetRawText(), StringComparison.Ordinal);

            JsonElement registered = await RegisterAsync(root, token!, name, Source.Replace("NAME", name, StringComparison.Ordinal));
            Assert.True(registered.GetProperty("status").GetString() == "success", registered.GetRawText());

            JsonElement kept = (await AskAsync(root + "/content/rasterfunctions", token!)).EnumerateObject().First(p => p.Value.ValueKind == JsonValueKind.Array)
                .Value.EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);
            id = kept.GetProperty("id").GetString();

            JsonElement about = await AskAsync($"{service}?f=json", token!);
            Assert.Contains(name, about.GetProperty("rasterFunctionInfos").EnumerateArray().Select(f => f.GetProperty("name").GetString()));

            Assert.Equal("7", await ValueAsync(service, token!, $$"""{"rasterFunction":"{{name}}"}"""));
            Assert.Equal("42", await ValueAsync(service, token!, $$$"""{"rasterFunction":"{{{name}}}","rasterFunctionArguments":{"Level":42}}"""));

            // Its name is taken, and an argument it does not have is not passed over.
            Assert.Contains("registered already", (await RegisterAsync(root, token!, name, Source.Replace("NAME", name, StringComparison.Ordinal))).GetRawText(), StringComparison.Ordinal);
            JsonElement wrong = await IdentifyAsync(service, token!, $$$"""{"rasterFunction":"{{{name}}}","rasterFunctionArguments":{"Depth":1}}""");
            Assert.True(wrong.TryGetProperty("error", out _), wrong.GetRawText());
        }
        finally
        {
            if (id is not null)
            {
                (int deleted, string said) = await AdminAsync(HttpMethod.Delete, $"/content/rasterfunctions/{id}");
                Assert.True(deleted == 200, $"deleting: {deleted} {said}");
                Assert.True((await IdentifyAsync(service, token!, $$"""{"rasterFunction":"{{name}}"}""")).TryGetProperty("error", out _));
            }

            (int gone, string body) = await AdminAsync(HttpMethod.Delete, $"/admin/coverages/{name}?folder=hosted");

            if (gone == 200 && JsonDocument.Parse(body).RootElement.TryGetProperty("recycled", out JsonElement recycled))
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/recycle-bin/{recycled.GetString()}");
            }
        }
    }

    private async Task<JsonElement> RegisterAsync(string root, string token, string name, string source)
    {
        using MemoryStream zip = new();

        using (ZipArchive archive = new(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using Stream file = archive.CreateEntry(name + ".py").Open();
            await file.WriteAsync(Encoding.UTF8.GetBytes(source));
        }

        using MultipartFormDataContent form = new()
        {
            { new StringContent("json"), "f" },
            { new ByteArrayContent(zip.ToArray()), "customRasterFunctionZipFile", name + ".zip" },
        };

        return await PostAsync(root + Door + "/register", form, token);
    }

    private async Task<string?> ValueAsync(string service, string token, string rule)
    {
        JsonElement said = await IdentifyAsync(service, token, rule);
        Assert.True(said.TryGetProperty("value", out JsonElement value), said.GetRawText());
        return value.GetString();
    }

    private async Task<JsonElement> IdentifyAsync(string service, string token, string rule)
    {
        JsonElement extent = (await AskAsync($"{service}?f=json", token)).GetProperty("extent");
        double x = (extent.GetProperty("xmin").GetDouble() + extent.GetProperty("xmax").GetDouble()) / 2;
        double y = (extent.GetProperty("ymin").GetDouble() + extent.GetProperty("ymax").GetDouble()) / 2;
        string point = JsonSerializer.Serialize(new { x, y, spatialReference = new { wkid = 3857 } });
        return await AskAsync($"{service}/identify?f=json&geometryType=esriGeometryPoint&geometry={Uri.EscapeDataString(point)}&renderingRule={Uri.EscapeDataString(rule)}", token);
    }

    private async Task<JsonElement> AskAsync(string url, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage answer = await Http.SendAsync(request);
        return JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
    }

    private async Task<JsonElement> PostAsync(string url, HttpContent content, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage answer = await Http.SendAsync(request);
        return JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
    }

    private static string Image()
    {
        DirectoryInfo? at = new(AppContext.BaseDirectory);

        while (at is not null && !File.Exists(Path.Combine(at.FullName, "CLAUDE.md")))
        {
            at = at.Parent;
        }

        Assert.NotNull(at);
        return Path.Combine(at!.FullName, "tests", "Graticula.Raster.Tiff.Tests", "corpus", "rgb-byte-3857.tif");
    }
}
