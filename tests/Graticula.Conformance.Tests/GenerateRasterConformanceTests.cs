using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-325 condition 2: <c>GenerateRaster</c> over HTTP as ArcGIS's Raster Analysis service documents it — the service,
/// the portal naming it, refusals by name, and a chain whose result is a new image service answering <c>identify</c> and
/// <c>exportImage</c> with the values worked out by hand.
/// </summary>
/// <remarks>
/// The input is written here: 16 × 16 cells of 10 m in EPSG:3857, rising 10 m a cell eastward — a slope of 45° inside and
/// atan(0.5) = 26.6° on the west and east edges, where Horn's missing column repeats the edge.
/// </remarks>
[Collection("catalogue walk")]
public sealed class GenerateRasterConformanceTests : ArcGisClient
{
    private const string Service = "/rest/services/System/RasterAnalysisTools/GPServer";
    private const int Side = 16;
    private const double Left = 3300000, Top = 5000000, Cell = 10;
    private static readonly string[] Documented = ["rasterFunction", "functionArguments", "outputName", "outputRasterProperties", "context", "outRaster"];
    private static readonly int[] Ranges = [0, 30, 30, 90];
    private static readonly int[] Classes = [1, 2];
    private static readonly string[] Names = ["dem"];
    private static readonly string[] TwoNames = ["dem", "g"];
    private static readonly int[] WebMercator = [3857, 102100];

    private static HttpClient Unverified() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    private static async Task<(int Status, JsonElement Body)> SendAsync(
        HttpClient http, string? token, HttpMethod method, string url, IDictionary<string, string>? form = null)
    {
        using HttpRequestMessage request = new(method, new Uri(url));

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, JsonDocument.Parse(body.Length == 0 ? "null" : body).RootElement.Clone());
    }

    /// <summary>A single-band 32-bit GeoTIFF of the plane, one strip.</summary>
    private static byte[] Plane()
    {
        using MemoryStream file = new();
        using BinaryWriter w = new(file);
        float[] values = new float[Side * Side];

        for (int row = 0; row < Side; row++)
        {
            for (int column = 0; column < Side; column++)
            {
                values[(row * Side) + column] = 100 + (10 * column);
            }
        }

        byte[] image = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, image, 0, image.Length);
        int imageAt = 8, scaleAt = imageAt + image.Length, tieAt = scaleAt + 24, geoAt = tieAt + 48, ifdAt = geoAt + 32;

        w.Write("II"u8.ToArray());
        w.Write((ushort)42);
        w.Write(ifdAt);
        w.Write(image);
        foreach (double d in new[] { Cell, Cell, 0.0 }) w.Write(d);
        foreach (double d in new[] { 0.0, 0.0, 0.0, Left, Top, 0.0 }) w.Write(d);
        foreach (ushort k in new ushort[] { 1, 1, 0, 3, 1024, 0, 1, 1, 1025, 0, 1, 1, 3072, 0, 1, 3857 }) w.Write(k);

        (ushort Tag, ushort Type, int Count, int Value)[] tags =
        [
            (256, 3, 1, Side), (257, 3, 1, Side), (258, 3, 1, 32), (259, 3, 1, 1), (262, 3, 1, 1), (273, 4, 1, imageAt),
            (277, 3, 1, 1), (278, 3, 1, Side), (279, 4, 1, image.Length), (284, 3, 1, 1), (339, 3, 1, 3),
            (33550, 12, 3, scaleAt), (33922, 12, 6, tieAt), (34735, 3, 16, geoAt),
        ];

        w.Write((ushort)tags.Length);
        foreach ((ushort tag, ushort type, int count, int value) in tags)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(count);

            if (type == 3 && count == 1)
            {
                w.Write((ushort)value);
                w.Write((ushort)0);
            }
            else
            {
                w.Write(value);
            }
        }

        w.Write(0);
        return file.ToArray();
    }

    /// <summary>The centre of a cell of the plane, as an identify point.</summary>
    private static string At(int column, int row) =>
        FormattableString.Invariant($"{Left + ((column + 0.5) * Cell)},{Top - ((row + 0.5) * Cell)}");

    private static async Task<string> IdentifyAsync(HttpClient http, string token, string url, string at)
    {
        (int status, JsonElement said) = await SendAsync(http, token, HttpMethod.Get,
            $"{url}/identify?geometry={at}&geometryType=esriGeometryPoint&f=json");
        Assert.True(status == 200 && !said.TryGetProperty("error", out _), said.ToString());
        return said.GetProperty("value").GetString()!;
    }

    private static async Task<JsonElement> RunAsync(HttpClient http, string root, string token, Dictionary<string, string> form)
    {
        form["f"] = "json";
        (int status, JsonElement submitted) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob", form);
        Assert.True(status == 200, submitted.ToString());
        string job = submitted.GetProperty("jobId").GetString()!;
        Assert.Equal("esriJobSubmitted", submitted.GetProperty("jobStatus").GetString());

        JsonElement read = default;

        for (int i = 0; i < 120; i++)
        {
            (_, read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");

            if (read.GetProperty("jobStatus").GetString() is "esriJobSucceeded" or "esriJobFailed" or "esriJobCancelled")
            {
                break;
            }

            await Task.Delay(500);
        }

        Assert.True(read.GetProperty("jobStatus").GetString() == "esriJobSucceeded", read.ToString());

        // A GenerateRaster job is no job under the Spatial Analysis Service's address, nor to someone signed out.
        (int elsewhere, _) = await SendAsync(http, token, HttpMethod.Get, $"{root}/rest/services/System/SpatialAnalysisTools/GPServer/CreateBuffers/jobs/{job}?f=json");
        Assert.Equal(400, elsewhere);
        (int anonymous, JsonElement refused) = await SendAsync(http, null, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");
        Assert.True(anonymous >= 400, refused.ToString());

        (_, JsonElement result) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}/results/outRaster?f=json");
        Assert.Equal("outRaster", result.GetProperty("paramName").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("value").GetProperty("itemId").GetString()));
        return result.GetProperty("value");
    }

    [Fact]
    public async Task The_service_answers_as_documented_and_the_portal_names_it()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();

        (int status, JsonElement service) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}?f=json");
        Assert.Equal(200, status);
        // The tasks of ArcGIS's own service are beside it since ADR-376.
        Assert.Contains("GenerateRaster", service.GetProperty("tasks").EnumerateArray().Select(t => t.GetString()));

        (_, JsonElement task) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster?f=json");
        string[] names = [.. task.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()!)];
        Assert.All(Documented, n => Assert.Contains(n, names));

        (int missing, _) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/NoSuchTask?f=json");
        Assert.Equal(404, missing);
        (int sync, _) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/execute?f=json");
        Assert.Equal(400, sync);

        (_, JsonElement portal) = await SendAsync(http, token, HttpMethod.Get, $"{root}/sharing/rest/portals/self?f=json");
        Assert.EndsWith(Service, portal.GetProperty("helperServices").GetProperty("rasterAnalytics").GetProperty("url").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_remap_over_a_slope_and_a_calculation_are_written_as_image_services_with_the_values_worked_out_by_hand()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string dem = $"zz_dem_{stamp}";
        List<string> made = [dem];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(Plane()), "file", "plane.tif");
            form.Add(new StringContent(dem), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        }

        string input = Json(new { Raster = new { url = $"{root}/rest/services/hosted/{dem}/ImageServer" } });

        try
        {
            // Refused before anything is queued, each naming what it refuses.
            foreach ((Dictionary<string, string> form, string named) in new[]
            {
                (new Dictionary<string, string> { ["rasterFunction"] = "Slope", ["functionArguments"] = input, ["outputName"] = Json(new { itemId = "abc" }) }, "existing item"),
                (new Dictionary<string, string> { ["rasterFunction"] = "<RasterFunctionTemplate/>", ["outputName"] = Json(new { serviceProperties = new { name = "zz_x" } }) }, ".rft.xml"),
                (new Dictionary<string, string> { ["rasterFunction"] = "Slope", ["functionArguments"] = input, ["outputName"] = Json(new { serviceProperties = new { name = "zz_x" } }), ["outputRasterProperties"] = Json(new { SensorName = "x" }) }, "outputRasterProperties"),
                (new Dictionary<string, string> { ["rasterFunction"] = "Slope", ["functionArguments"] = input, ["outputName"] = Json(new { serviceProperties = new { name = "zz_x" } }), ["context"] = Json(new { mask = new { url = "x" } }) }, "mask"),
                (new Dictionary<string, string> { ["rasterFunction"] = "Slope", ["functionArguments"] = input, ["outputName"] = Json(new { serviceProperties = new { name = dem } }) }, "already exists"),
            })
            {
                form["f"] = "json";
                (int refused, JsonElement why) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob", form);

                // D-523: HTTP 200 with the code in the body, as a GP service answers a refused parameter. The ArcGIS API for
                // Python resends any 4xx without its token, and the member then read "sign in" instead of this.
                Assert.Equal(200, refused);
                Assert.Equal(400, why.GetProperty("error").GetProperty("code").GetInt32());
                Assert.Contains(named, why.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            }

            string classes = $"zz_cls_{stamp}";
            made.Add(classes);
            JsonElement remapped = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Json(new
                {
                    rasterFunction = "Remap",
                    rasterFunctionArguments = new
                    {
                        InputRanges = Ranges,
                        OutputValues = Classes,
                        Raster = new { rasterFunction = "Slope", rasterFunctionArguments = new { Raster = "$$" } },
                    },
                }),
                ["functionArguments"] = input,
                ["outputName"] = Json(new { serviceProperties = new { name = classes } }),
            });
            string url = remapped.GetProperty("url").GetString()!;
            Assert.EndsWith($"/rest/services/hosted/{classes}/ImageServer", url, StringComparison.Ordinal);

            Assert.Equal("1", await IdentifyAsync(http, token, url, At(0, 5)));
            Assert.Equal("2", await IdentifyAsync(http, token, url, At(7, 5)));
            Assert.Equal("1", await IdentifyAsync(http, token, url, At(15, 5)));

            // Its values as a file, as Pro's Export Raster asks: a GeoTIFF of the service's own extent.
            using (HttpRequestMessage export = new(HttpMethod.Get, new Uri(
                $"{url}/exportImage?bbox={Left},{Top - (Side * Cell)},{Left + (Side * Cell)},{Top}&bboxSR=3857&size={Side},{Side}&format=tiff&f=image")))
            {
                export.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage exported = await http.SendAsync(export);
                byte[] bytes = await exported.Content.ReadAsByteArrayAsync();
                Assert.True(exported.IsSuccessStatusCode, System.Text.Encoding.UTF8.GetString(bytes));
                Assert.Equal("II"u8.ToArray(), bytes[..2]);
            }

            // Map algebra, trimmed by context's extent to columns 4 to 7 and rows 0 to 3: dem × 2 − 100 is 10 × (2 × column + 10).
            string doubled = $"zz_alg_{stamp}";
            made.Add(doubled);
            JsonElement calculated = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Json(new
                {
                    rasterFunction = "RasterCalculator",
                    rasterFunctionArguments = new
                    {
                        InputNames = Names,
                        Expression = "dem * 2 - 100",
                        Rasters = new object[] { new { url = $"{root}/rest/services/hosted/{dem}/ImageServer" } },
                    },
                }),
                ["outputName"] = Json(new { serviceProperties = new { name = doubled } }),
                ["context"] = Json(new
                {
                    extent = new { xmin = Left + 40, ymin = Top - 40, xmax = Left + 80, ymax = Top, spatialReference = new { wkid = 3857 } },
                }),
            });
            string algebra = calculated.GetProperty("url").GetString()!;

            (_, JsonElement described) = await SendAsync(http, token, HttpMethod.Get, $"{algebra}?f=json");
            JsonElement extent = described.GetProperty("extent");
            Assert.Equal(4, (int)Math.Round((extent.GetProperty("xmax").GetDouble() - extent.GetProperty("xmin").GetDouble()) / Cell));
            Assert.Equal(4, (int)Math.Round((extent.GetProperty("ymax").GetDouble() - extent.GetProperty("ymin").GetDouble()) / Cell));
            Assert.Equal("200", await IdentifyAsync(http, token, algebra, At(5, 1)));
            Assert.Equal("240", await IdentifyAsync(http, token, algebra, At(7, 2)));

            // ADR-325 §5.12, as the ArcGIS API for Python asks: the portal's createService promises an image service, the
            // promised item is read and titled, and the job is given its id.
            string promised = $"zz_pro_{stamp}";
            made.Add(promised);
            (int created, JsonElement promise) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/content/users/ci/createService",
                new Dictionary<string, string>
                {
                    ["outputType"] = "imageService",
                    ["createParameters"] = Json(new { name = promised, capabilities = "Image, Metadata" }),
                    ["f"] = "json",
                });
            Assert.True(created == 200 && promise.TryGetProperty("itemId", out _), promise.ToString());
            string itemId = promise.GetProperty("itemId").GetString()!;

            (_, JsonElement placeholder) = await SendAsync(http, token, HttpMethod.Get, $"{root}/sharing/rest/content/items/{itemId}?f=json");
            Assert.Equal("Image Service", placeholder.GetProperty("type").GetString());
            (int titled, JsonElement title) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/content/users/ci/items/{itemId}/update",
                new Dictionary<string, string> { ["title"] = promised, ["snippet"] = "Slope of a plane", ["f"] = "json" });
            Assert.True(titled == 200 && !title.TryGetProperty("error", out _), title.ToString());

            // A promise is only the caller's and only for its own name.
            (int unpromised, JsonElement notPromised) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob",
                new Dictionary<string, string>
                {
                    ["rasterFunction"] = "Slope",
                    ["functionArguments"] = input,
                    ["outputName"] = Json(new { serviceProperties = new { name = $"zz_other_{stamp}" }, itemProperties = new { itemId } }),
                    ["f"] = "json",
                });
            Assert.Equal(200, unpromised);
            Assert.Equal(400, notPromised.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Contains("promised", notPromised.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            JsonElement kept = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = "Slope",
                ["functionArguments"] = input,
                ["outputName"] = Json(new { serviceProperties = new { name = promised }, itemProperties = new { itemId } }),
            });
            Assert.EndsWith($"/rest/services/hosted/{promised}/ImageServer", kept.GetProperty("url").GetString(), StringComparison.Ordinal);
            Assert.Equal(itemId, kept.GetProperty("itemId").GetString());

            (_, JsonElement written) = await SendAsync(http, token, HttpMethod.Get, $"{root}/sharing/rest/content/items/{itemId}?f=json");
            Assert.Equal("Image Service", written.GetProperty("type").GetString());
            Assert.EndsWith($"/rest/services/hosted/{promised}/ImageServer", written.GetProperty("url").GetString(), StringComparison.Ordinal);
            Assert.Equal("Slope of a plane", written.GetProperty("snippet").GetString());

            // D-523: what the Python API sends after the run, signed in, is answered — the image service's item is its
            // service's to update, under the promised id; its data is an image service item's, nothing; and the roles it
            // reads to name a member's role are listed.
            (int dataStatus, JsonElement data) = await SendAsync(http, token, HttpMethod.Get, $"{root}/sharing/rest/content/items/{itemId}/data?f=json");
            Assert.True(dataStatus == 200 && data.ValueKind == JsonValueKind.Object && !data.TryGetProperty("error", out _), data.ToString());

            (int bookkept, JsonElement bookkeeping) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/content/users/ci/items/{itemId}/update",
                new Dictionary<string, string>
                {
                    ["properties"] = Json(new { jobUrl = $"{root}{Service}/GenerateRaster/jobs/x", jobType = "GPServer", jobId = "x", jobStatus = "completed" }),
                    ["f"] = "json",
                });
            Assert.True(bookkept == 200 && bookkeeping.GetProperty("success").GetBoolean(), bookkeeping.ToString());
            Assert.Equal(itemId, bookkeeping.GetProperty("id").GetString());

            (_, JsonElement retagged) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/content/users/ci/items/{itemId}/update",
                new Dictionary<string, string> { ["tags"] = "slope,d523", ["f"] = "json" });
            Assert.False(retagged.TryGetProperty("error", out _), retagged.ToString());
            (_, JsonElement tagged) = await SendAsync(http, token, HttpMethod.Get, $"{root}/sharing/rest/content/items/{itemId}?f=json");
            Assert.Contains("d523", tagged.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));

            // Its title is its name, which an update does not change; said by name rather than kept and never shown.
            (_, JsonElement retitled) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/content/users/ci/items/{itemId}/update",
                new Dictionary<string, string> { ["title"] = "Another title", ["f"] = "json" });
            Assert.Contains("its name", retitled.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            (int rolesStatus, JsonElement roles) = await SendAsync(http, token, HttpMethod.Post, $"{root}/sharing/rest/portals/self/roles",
                new Dictionary<string, string> { ["start"] = "1", ["num"] = "100", ["f"] = "json" });
            Assert.True(rolesStatus == 200 && roles.TryGetProperty("roles", out _), roles.ToString());
            string?[] roleIds = [.. roles.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("id").GetString())];
            Assert.Contains("viewer", roleIds);
            Assert.DoesNotContain("administrator", roleIds);
            Assert.Equal(-1, roles.GetProperty("nextStart").GetInt32());
            (int anonymousRoles, JsonElement unseen) = await SendAsync(http, null, HttpMethod.Get, $"{root}/sharing/rest/portals/self/roles?f=json");
            Assert.True(unseen.TryGetProperty("error", out _), $"{anonymousRoles} {unseen}");
        }
        finally
        {
            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }

    /// <summary>
    /// A float GeoTIFF large enough that a chain over it runs for seconds: <paramref name="side"/> × <paramref name="side"/>
    /// cells of a plane, in DEFLATE strips of 64 rows, so the upload is small.
    /// </summary>
    private static byte[] LargePlane(int side)
    {
        const int RowsPerStrip = 64;
        int strips = (side + RowsPerStrip - 1) / RowsPerStrip;
        List<byte[]> packed = [];

        for (int strip = 0; strip < strips; strip++)
        {
            int rows = Math.Min(RowsPerStrip, side - (strip * RowsPerStrip));
            float[] values = new float[rows * side];

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = 100 + (10 * (i % side));
            }

            byte[] raw = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
            using MemoryStream squeezed = new();

            using (System.IO.Compression.ZLibStream zlib = new(squeezed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            packed.Add(squeezed.ToArray());
        }

        using MemoryStream file = new();
        using BinaryWriter w = new(file);
        w.Write("II"u8.ToArray());
        w.Write((ushort)42);
        w.Write(0);

        List<int> offsets = [];

        foreach (byte[] strip in packed)
        {
            offsets.Add((int)file.Position);
            w.Write(strip);
        }

        int offsetsAt = (int)file.Position;
        foreach (int o in offsets) w.Write(o);
        int countsAt = (int)file.Position;
        foreach (byte[] strip in packed) w.Write(strip.Length);
        int scaleAt = (int)file.Position;
        foreach (double d in new[] { Cell, Cell, 0.0 }) w.Write(d);
        int tieAt = (int)file.Position;
        foreach (double d in new[] { 0.0, 0.0, 0.0, Left, Top, 0.0 }) w.Write(d);
        int geoAt = (int)file.Position;
        foreach (ushort k in new ushort[] { 1, 1, 0, 3, 1024, 0, 1, 1, 1025, 0, 1, 1, 3072, 0, 1, 3857 }) w.Write(k);
        int ifdAt = (int)file.Position;

        (ushort Tag, ushort Type, int Count, int Value)[] tags =
        [
            (256, 4, 1, side), (257, 4, 1, side), (258, 3, 1, 32), (259, 3, 1, 8), (262, 3, 1, 1), (273, 4, strips, offsetsAt),
            (277, 3, 1, 1), (278, 4, 1, RowsPerStrip), (279, 4, strips, countsAt), (284, 3, 1, 1), (339, 3, 1, 3),
            (33550, 12, 3, scaleAt), (33922, 12, 6, tieAt), (34735, 3, 16, geoAt),
        ];

        w.Write((ushort)tags.Length);
        foreach ((ushort tag, ushort type, int count, int value) in tags)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(count);

            if (type == 3 && count == 1)
            {
                w.Write((ushort)value);
                w.Write((ushort)0);
            }
            else
            {
                w.Write(value);
            }
        }

        w.Write(0);
        file.Position = 4;
        w.Write(ifdAt);
        return file.ToArray();
    }

    [Fact]
    public async Task A_running_job_is_cancelled_between_blocks_and_leaves_no_image_service()
    {
        // D-524: ArcGIS's documented cancel — "jobs/<jobId>/cancel" (https://developers.arcgis.com/rest/services-reference/
        // enterprise/gp-job/, Cancel job) — on a GenerateRaster run that is writing: the runner stops at the next block,
        // the job answers esriJobCancelled, the half-written file goes, and the name it would have taken is free again.
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string dem = $"zz_big_{stamp}";
        string output = $"zz_cut_{stamp}";
        List<string> made = [dem, output];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(LargePlane(6144)), "file", "large.tif");
            form.Add(new StringContent(dem), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        }

        try
        {
            Dictionary<string, string> submit = new()
            {
                ["rasterFunction"] = "Slope",
                ["functionArguments"] = Json(new { Raster = new { url = $"{root}/rest/services/hosted/{dem}/ImageServer" } }),
                ["outputName"] = Json(new { serviceProperties = new { name = output } }),
                ["f"] = "json",
            };
            (int status, JsonElement submitted) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob", submit);
            Assert.True(status == 200, submitted.ToString());
            string job = submitted.GetProperty("jobId").GetString()!;

            // Asked once it is running, so the stop is the runner's between blocks rather than the queue's.
            string state = "";

            for (int i = 0; i < 240 && state is not ("esriJobExecuting" or "esriJobSucceeded" or "esriJobFailed"); i++)
            {
                await Task.Delay(100);
                (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");
                state = read.GetProperty("jobStatus").GetString()!;
            }

            Assert.True(state == "esriJobExecuting", $"The job did not run long enough to be cancelled while running: {state}.");

            // What Studio reads after a reload to find the run again (D-524): the caller's own unfinished jobs, this one
            // among them as an analysis.run whose subject is the task, and the input it was sent, by the job's inputs/{param}.
            (int listedStatus, JsonElement listed) = await SendAsync(http, token, HttpMethod.Get, $"{root}/admin/jobs?running=true&mine=true");
            Assert.True(listedStatus == 200, listed.ToString());
            Assert.Contains(listed.GetProperty("jobs").EnumerateArray(), j =>
                "j" + j.GetProperty("id").GetString()!.Replace("-", "", StringComparison.Ordinal) == job
                && j.GetProperty("kind").GetString() == "analysis.run" && j.GetProperty("subject").GetString() == "GenerateRaster");
            (_, JsonElement sentArguments) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}/inputs/functionArguments?f=json");
            Assert.Contains($"/rest/services/hosted/{dem}/ImageServer", sentArguments.GetProperty("value").GetString()!, StringComparison.Ordinal);

            // Another member's job is no job to cancel: an anonymous caller is refused.
            (int stranger, _) = await SendAsync(http, null, HttpMethod.Post, $"{root}{Service}/GenerateRaster/jobs/{job}/cancel", new Dictionary<string, string> { ["f"] = "json" });
            Assert.True(stranger >= 400, $"An anonymous cancel answered {stranger}.");

            // The documented step progressor, with the percent the runner writes block by block (design review 2026-12-09).
            // The cancel is sent the moment a percent is seen: a fast runner finishes this raster in a few blocks.
            int percent = -1;

            for (int i = 0; i < 60 && percent <= 0; i++)
            {
                (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");

                if (read.GetProperty("jobStatus").GetString() != "esriJobExecuting")
                {
                    break;
                }

                if (read.TryGetProperty("progress", out JsonElement progress) && progress.GetProperty("type").GetString() == "step")
                {
                    percent = progress.GetProperty("percent").GetInt32();
                }
                else
                {
                    await Task.Delay(50);
                }
            }

            Assert.True(percent is > 0 and <= 100, $"A running GenerateRaster job did not report a step progressor: {percent}.");

            (int cancelled, JsonElement cancelling) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/jobs/{job}/cancel",
                new Dictionary<string, string> { ["f"] = "json" });
            Assert.True(cancelled == 200, cancelling.ToString());
            Assert.Equal("esriJobCancelling", cancelling.GetProperty("jobStatus").GetString());

            for (int i = 0; i < 120 && state != "esriJobCancelled"; i++)
            {
                await Task.Delay(250);
                (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");
                state = read.GetProperty("jobStatus").GetString()!;
                Assert.NotEqual("esriJobSucceeded", state);
            }

            Assert.Equal("esriJobCancelled", state);

            // ArcGIS's REST answers a missing service as an error body, which this server sends with 200 to the f=json caller.
            (int gone, JsonElement left) = await SendAsync(http, token, HttpMethod.Get, $"{root}/rest/services/hosted/{output}/ImageServer?f=json");
            Assert.True(gone >= 400 || left.TryGetProperty("error", out _), $"A cancelled run left an image service: {gone} {left}.");

            // The name is free: a run asking for it is not refused as existing (it is cancelled again before it ends).
            (int again, JsonElement againBody) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob", submit);
            Assert.True(again == 200, $"The name was not freed: {againBody}");
            string second = againBody.GetProperty("jobId").GetString()!;
            await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/jobs/{second}/cancel", new Dictionary<string, string> { ["f"] = "json" });

            for (int i = 0; i < 120; i++)
            {
                await Task.Delay(250);
                (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{second}?f=json");

                if (read.GetProperty("jobStatus").GetString() is "esriJobCancelled" or "esriJobSucceeded" or "esriJobFailed")
                {
                    break;
                }
            }
        }
        finally
        {
            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);
    /// <summary>
    /// D-520: a mosaic is an input, read as its service draws it with no rule. Two images side by side, of 100 and 200,
    /// make one grid; doubled, each half keeps its own value and the result covers both.
    /// </summary>
    [Fact]
    public async Task A_mosaic_is_read_as_its_service_draws_it()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string mosaic = $"zz_mos_{stamp}", doubled = $"zz_mos2_{stamp}";
        List<string> made = [mosaic];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(MosaicCatalogConformanceTests.Constant(100)), "file", "west.tif");
            form.Add(new ByteArrayContent(MosaicCatalogConformanceTests.Constant(200, 30.08)), "file", "east.tif");
            form.Add(new StringContent(mosaic), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        }

        try
        {
            made.Add(doubled);
            JsonElement result = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Json(new
                {
                    rasterFunction = "RasterCalculator",
                    rasterFunctionArguments = new
                    {
                        InputNames = Names,
                        Expression = "dem * 2",
                        Rasters = new object[] { new { url = $"{root}/rest/services/hosted/{mosaic}/ImageServer" } },
                    },
                }),
                ["outputName"] = Json(new { serviceProperties = new { name = doubled } }),
            });
            string url = result.GetProperty("url").GetString()!;

            (_, JsonElement described) = await SendAsync(http, token, HttpMethod.Get, $"{url}?f=json");
            Assert.Equal(16, (int)Math.Round(described.GetProperty("extent").GetProperty("xmax").GetDouble() * 100)
                - (int)Math.Round(described.GetProperty("extent").GetProperty("xmin").GetDouble() * 100));
            Assert.Equal("200", await IdentifyAsync(http, token, url, "30.025,40.975"));
            Assert.Equal("400", await IdentifyAsync(http, token, url, "30.125,40.975"));
        }
        finally
        {
            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }

    /// <summary>
    /// D-524: a spatial analysis is not queued behind GenerateRaster runs. Two large runs are submitted, so under the one
    /// queue ADR-222 began with a CreateBuffers submitted after them waited for both; with a slot of its own it finishes
    /// while the second run is still waiting or running. The runs are cancelled once that is seen.
    /// </summary>
    [Fact]
    public async Task A_spatial_analysis_is_not_queued_behind_raster_runs()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string dem = $"zz_q_{stamp}";
        string input = (Environment.GetEnvironmentVariable(QueryCapabilityConformanceTests.LayerVariable) ?? "hosted/ci_buildings").Trim('/');
        const string Analysis = "/rest/services/System/SpatialAnalysisTools/GPServer";
        List<string> made = [dem, $"zz_q1_{stamp}", $"zz_q2_{stamp}"];
        List<string> runs = [];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(LargePlane(6144)), "file", "large.tif");
            form.Add(new StringContent(dem), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        }

        try
        {
            foreach (string output in made.Skip(1))
            {
                (int status, JsonElement submitted) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob", new Dictionary<string, string>
                {
                    ["rasterFunction"] = "Slope",
                    ["functionArguments"] = Json(new { Raster = new { url = $"{root}/rest/services/hosted/{dem}/ImageServer" } }),
                    ["outputName"] = Json(new { serviceProperties = new { name = output } }),
                    ["f"] = "json",
                });
                Assert.True(status == 200, submitted.ToString());
                runs.Add(submitted.GetProperty("jobId").GetString()!);
            }

            (int asked, JsonElement buffering) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Analysis}/CreateBuffers/submitJob", new Dictionary<string, string>
            {
                ["inputLayer"] = Json(new { url = $"{root}/rest/services/{input}/FeatureServer/0" }),
                ["distances"] = "[10]",
                ["units"] = "Meters",
                ["f"] = "json",
            });
            Assert.True(asked == 200, buffering.ToString());
            string buffers = buffering.GetProperty("jobId").GetString()!;

            string state = "";
            for (int i = 0; i < 600 && state is not ("esriJobSucceeded" or "esriJobFailed" or "esriJobCancelled"); i++)
            {
                await Task.Delay(100);
                (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Analysis}/CreateBuffers/jobs/{buffers}?f=json");
                state = read.GetProperty("jobStatus").GetString()!;
            }

            // Read the moment the analysis is seen done: the second raster run cannot have finished unless both did.
            (_, JsonElement second) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{runs[1]}?f=json");
            Assert.Equal("esriJobSucceeded", state);
            Assert.True(second.GetProperty("jobStatus").GetString() is "esriJobSubmitted" or "esriJobWaiting" or "esriJobExecuting",
                $"The second raster run was {second.GetProperty("jobStatus").GetString()} when the analysis finished, so this did not show the analysis jumping the queue.");
        }
        finally
        {
            foreach (string job in runs)
            {
                await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/jobs/{job}/cancel", new Dictionary<string, string> { ["f"] = "json" });
            }

            foreach (string job in runs)
            {
                for (int i = 0; i < 240; i++)
                {
                    (_, JsonElement read) = await SendAsync(http, token, HttpMethod.Get, $"{root}{Service}/GenerateRaster/jobs/{job}?f=json");
                    if (read.GetProperty("jobStatus").GetString() is "esriJobCancelled" or "esriJobSucceeded" or "esriJobFailed")
                    {
                        break;
                    }

                    await Task.Delay(250);
                }
            }

            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }

    /// <summary>
    /// A geographic image (EPSG:4326) of 8 × 8 cells of 0.01°, its north-west corner at (29.6, 40.95), each cell
    /// <c>10 × column + row</c> — over the plane's ground, which lies in its column 4, row 3 (D-521).
    /// </summary>
    private static byte[] Geographic()
    {
        const int Cells = 8;
        using MemoryStream file = new();
        using BinaryWriter w = new(file);
        float[] values = new float[Cells * Cells];

        for (int row = 0; row < Cells; row++)
        {
            for (int column = 0; column < Cells; column++)
            {
                values[(row * Cells) + column] = (10 * column) + row;
            }
        }

        byte[] image = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, image, 0, image.Length);
        int imageAt = 8, scaleAt = imageAt + image.Length, tieAt = scaleAt + 24, geoAt = tieAt + 48, ifdAt = geoAt + 32;

        w.Write("II"u8.ToArray());
        w.Write((ushort)42);
        w.Write(ifdAt);
        w.Write(image);
        foreach (double d in new[] { 0.01, 0.01, 0.0 }) w.Write(d);
        foreach (double d in new[] { 0.0, 0.0, 0.0, 29.6, 40.95, 0.0 }) w.Write(d);
        foreach (ushort k in new ushort[] { 1, 1, 0, 3, 1024, 0, 1, 2, 1025, 0, 1, 1, 2048, 0, 1, 4326 }) w.Write(k);

        (ushort Tag, ushort Type, int Count, int Value)[] tags =
        [
            (256, 3, 1, Cells), (257, 3, 1, Cells), (258, 3, 1, 32), (259, 3, 1, 1), (262, 3, 1, 1), (273, 4, 1, imageAt),
            (277, 3, 1, 1), (278, 3, 1, Cells), (279, 4, 1, image.Length), (284, 3, 1, 1), (339, 3, 1, 3),
            (33550, 12, 3, scaleAt), (33922, 12, 6, tieAt), (34735, 3, 16, geoAt),
        ];

        w.Write((ushort)tags.Length);
        foreach ((ushort tag, ushort type, int count, int value) in tags)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(count);

            if (type == 3 && count == 1)
            {
                w.Write((ushort)value);
                w.Write((ushort)0);
            }
            else
            {
                w.Write(value);
            }
        }

        w.Write(0);
        return file.ToArray();
    }

    /// <summary>
    /// D-521: an input in another reference is carried onto the first input's grid. The plane is in EPSG:3857; added to it
    /// is a geographic image whose cell over the plane's ground (29.644°E, 40.916°N: column 4, row 3) holds 43, so each
    /// cell of the result is the plane's value and 43. Until D-521 the run was refused for its two references.
    /// </summary>
    [Fact]
    public async Task An_input_in_another_reference_is_read_onto_the_first_inputs_grid()
    {
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string plane = $"zz_pl_{stamp}", geographic = $"zz_geo_{stamp}", sum = $"zz_sum_{stamp}";
        List<string> made = [];

        foreach ((string name, byte[] content) in new[] { (plane, Plane()), (geographic, Geographic()) })
        {
            using MultipartFormDataContent form = new();
            form.Add(new ByteArrayContent(content), "file", name + ".tif");
            form.Add(new StringContent(name), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
            made.Add(name);
        }

        try
        {
            made.Add(sum);
            JsonElement result = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Json(new
                {
                    rasterFunction = "RasterCalculator",
                    rasterFunctionArguments = new
                    {
                        InputNames = TwoNames,
                        Expression = "dem + g",
                        Rasters = new object[]
                        {
                            new { url = $"{root}/rest/services/hosted/{plane}/ImageServer" },
                            new { url = $"{root}/rest/services/hosted/{geographic}/ImageServer" },
                        },
                    },
                }),
                ["outputName"] = Json(new { serviceProperties = new { name = sum } }),
                // The plane's own cell, named: with no cellSize the result takes the largest input cell (MAXOF).
                ["context"] = Json(new { cellSize = Cell }),
            });
            string url = result.GetProperty("url").GetString()!;

            (_, JsonElement described) = await SendAsync(http, token, HttpMethod.Get, $"{url}?f=json");
            Assert.Contains(described.GetProperty("extent").GetProperty("spatialReference").GetProperty("wkid").GetInt32(), WebMercator);
            Assert.Equal("143", await IdentifyAsync(http, token, url, At(0, 0)));
            Assert.Equal("293", await IdentifyAsync(http, token, url, At(15, 15)));

            // No cellSize is MAXOF, as Esri's cell-size page documents the default (owner decision 2026-12-11): the
            // geographic input's 0.01 degree cell, carried into Web Mercator near 41 degrees north, is near 1.3 km, so
            // the result is one cell over the plane's 160 m rather than the plane's 10 m grid.
            string coarse = $"zz_max_{stamp}";
            made.Add(coarse);
            JsonElement maxof = await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Json(new
                {
                    rasterFunction = "RasterCalculator",
                    rasterFunctionArguments = new
                    {
                        InputNames = TwoNames,
                        Expression = "dem + g",
                        Rasters = new object[]
                        {
                            new { url = $"{root}/rest/services/hosted/{plane}/ImageServer" },
                            new { url = $"{root}/rest/services/hosted/{geographic}/ImageServer" },
                        },
                    },
                }),
                ["outputName"] = Json(new { serviceProperties = new { name = coarse } }),
            });

            (_, JsonElement coarseDoc) = await SendAsync(http, token, HttpMethod.Get, $"{maxof.GetProperty("url").GetString()}?f=json");
            Assert.InRange(coarseDoc.GetProperty("pixelSizeX").GetDouble(), 1000, 1700);
            Assert.Equal(coarseDoc.GetProperty("pixelSizeX").GetDouble(), coarseDoc.GetProperty("pixelSizeY").GetDouble(), 6);
        }
        finally
        {
            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }
    /// <summary>A point of EPSG:3857 in WGS 84 degrees, as the spherical Mercator defines it.</summary>
    private static (double Lon, double Lat) Degrees(double x, double y)
    {
        const double R = 6378137;
        return (x / R * 180 / Math.PI, ((2 * Math.Atan(Math.Exp(y / R))) - (Math.PI / 2)) * 180 / Math.PI);
    }

    [Fact]
    public async Task Context_sets_the_grid_its_reference_cell_size_and_snap_and_how_inputs_are_resampled()
    {
        // D-521, as Esri's raster analysis context pages define cellSize, snapRaster, outSR and resamplingMethod.
        string root = await RequireServerAsync();
        string token = (await TokenAsync(root))!;
        using HttpClient http = Unverified();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string dem = $"zz_ctx_{stamp}";
        List<string> made = [dem];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(Plane()), "file", "plane.tif");
            form.Add(new StringContent(dem), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, $"{root}/admin/coverages/upload") { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage uploaded = await http.SendAsync(upload);
            Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        }

        string demUrl = $"{root}/rest/services/hosted/{dem}/ImageServer";
        string Calculate(string expression = "dem") => Json(new
        {
            rasterFunction = "RasterCalculator",
            rasterFunctionArguments = new { InputNames = Names, Expression = expression, Rasters = new object[] { new { url = demUrl } } },
        });

        try
        {
            // Refused by name: a method the page does not list, and a reference the projection engine does not know.
            foreach ((object context, string named) in new (object, string)[]
            {
                (new { resamplingMethod = "MAJORITY" }, "NEAREST, BILINEAR or CUBIC"),
                (new { outSR = new { wkid = 999999 } }, "does not know"),
                (new { cellSize = -3 }, "positive number"),
                (new { snapRaster = new { url = $"{root}/rest/services/hosted/zz_none_{stamp}/ImageServer" } }, "snapRaster"),
            })
            {
                (int refused, JsonElement why) = await SendAsync(http, token, HttpMethod.Post, $"{root}{Service}/GenerateRaster/submitJob",
                    new Dictionary<string, string>
                    {
                        ["rasterFunction"] = Calculate(),
                        ["outputName"] = Json(new { serviceProperties = new { name = $"zz_no_{stamp}" } }),
                        ["context"] = Json(context),
                        ["f"] = "json",
                    });
                Assert.Equal(200, refused);
                Assert.Contains(named, why.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            }

            // cellSize 15 over the first 60 m, bilinear: cell i's centre is 0.75 + 1.5 i columns in, a quarter past the
            // centre of column 1.5 i, so the plane's 100 + 10 × (1.5 i + 0.25): 102.5 and 147.5 at the ends, where
            // nearest would answer 100 and 150.
            string bilinear = $"zz_bil_{stamp}";
            made.Add(bilinear);
            string url = (await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Calculate(),
                ["outputName"] = Json(new { serviceProperties = new { name = bilinear } }),
                ["context"] = Json(new
                {
                    cellSize = 15,
                    resamplingMethod = "BILINEAR",
                    extent = new { xmin = Left, ymin = Top - 60, xmax = Left + 60, ymax = Top, spatialReference = new { wkid = 3857 } },
                }),
            })).GetProperty("url").GetString()!;

            (_, JsonElement described) = await SendAsync(http, token, HttpMethod.Get, $"{url}?f=json");
            JsonElement extent = described.GetProperty("extent");
            Assert.Equal(4, (int)Math.Round((extent.GetProperty("xmax").GetDouble() - extent.GetProperty("xmin").GetDouble()) / 15));
            Assert.Equal(15, described.GetProperty("pixelSizeX").GetDouble(), 6);
            string Centre(int i, int j) => FormattableString.Invariant($"{Left + (15 * i) + 7.5},{Top - (15 * j) - 7.5}");
            Assert.Equal(102.5, double.Parse(await IdentifyAsync(http, token, url, Centre(0, 1)), System.Globalization.CultureInfo.InvariantCulture), 3);
            Assert.Equal(147.5, double.Parse(await IdentifyAsync(http, token, url, Centre(3, 1)), System.Globalization.CultureInfo.InvariantCulture), 3);

            // snapRaster: an extent starting 33 m in and 12 m down is moved out onto the plane's cell corners, 30 and 10.
            string snapped = $"zz_snp_{stamp}";
            made.Add(snapped);
            string snappedUrl = (await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Calculate(),
                ["outputName"] = Json(new { serviceProperties = new { name = snapped } }),
                ["context"] = Json(new
                {
                    cellSize = 10,
                    snapRaster = new { url = demUrl },
                    extent = new { xmin = Left + 33, ymin = Top - 77, xmax = Left + 71, ymax = Top - 12, spatialReference = new { wkid = 3857 } },
                }),
            })).GetProperty("url").GetString()!;

            (_, JsonElement snappedDoc) = await SendAsync(http, token, HttpMethod.Get, $"{snappedUrl}?f=json");
            JsonElement box = snappedDoc.GetProperty("extent");
            Assert.Equal(Left + 30, box.GetProperty("xmin").GetDouble(), 6);
            Assert.Equal(Top - 10, box.GetProperty("ymax").GetDouble(), 6);
            Assert.Equal("130", await IdentifyAsync(http, token, snappedUrl, At(3, 3)));

            // outSR 4326: the result is written in degrees, and the plane's column 7 is still 170 there.
            string geographic = $"zz_wgs_{stamp}";
            made.Add(geographic);
            string geoUrl = (await RunAsync(http, root, token, new Dictionary<string, string>
            {
                ["rasterFunction"] = Calculate(),
                ["outputName"] = Json(new { serviceProperties = new { name = geographic } }),
                ["context"] = Json(new { outSR = new { wkid = 4326 } }),
            })).GetProperty("url").GetString()!;

            (_, JsonElement geoDoc) = await SendAsync(http, token, HttpMethod.Get, $"{geoUrl}?f=json");
            Assert.Equal(4326, geoDoc.GetProperty("extent").GetProperty("spatialReference").GetProperty("wkid").GetInt32());
            (double lon, double lat) = Degrees(Left + 75, Top - 75);
            Assert.InRange(geoDoc.GetProperty("extent").GetProperty("xmin").GetDouble(), lon - 0.01, lon);
            Assert.Equal("170", await IdentifyAsync(http, token, geoUrl, FormattableString.Invariant($"{lon},{lat}")));
        }
        finally
        {
            foreach (string name in made)
            {
                using HttpRequestMessage remove = new(HttpMethod.Delete, $"{root}/admin/coverages/{name}?folder=hosted");
                remove.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await http.SendAsync(remove);
            }
        }
    }
}
