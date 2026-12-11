using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// The 12.2 band-1 query gaps of ADR-309: <c>queryAttachments</c> counts and filters, <c>gdbVersion</c> refused when it
/// names another version, <c>outDistance</c> refused by name, and <c>queryBins</c>.
/// </summary>
/// <remarks>
/// Written 2026-11-21. <c>returnCountOnly</c> on <c>queryAttachments</c> was ignored and the answer was the list, which is
/// the silent degradation ADR-008 §2 forbids; <c>gdbVersion</c> sat on the ignored list while a comment said refused.
/// Each test makes a layer of its own and drops it, so none depends on what another leaves.
/// </remarks>
[Collection("catalogue walk")]
public sealed class QueryAttachmentsBinsAndVersionsTests : ArcGisClient
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    /// <summary>A hosted layer of two features, three attachments: feature one has two, feature two has one.</summary>
    private async Task<(string Root, string Token, string Feature, string[] Parts, long First, long Second)> AttachedLayerAsync(string prefix)
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);

        Assert.False(token is null, "No administrator credential.");

        (string feature, string[] parts) = await DefineAsync(root, token!, prefix, "[{\"name\":\"label\",\"type\":\"text\",\"nullable\":true}]");

        using HttpClient http = Client();
        JsonElement added = await PostFormAsync(http, root, token!, $"{feature}/addFeatures",
            "[{\"geometry\":{\"x\":1000,\"y\":2000,\"spatialReference\":{\"wkid\":3857}},\"attributes\":{\"label\":\"a\"}},"
            + "{\"geometry\":{\"x\":1100,\"y\":2000,\"spatialReference\":{\"wkid\":3857}},\"attributes\":{\"label\":\"b\"}}]");
        long first = added.GetProperty("addResults")[0].GetProperty("objectId").GetInt64();
        long second = added.GetProperty("addResults")[1].GetProperty("objectId").GetInt64();

        await AttachAsync(http, root, token!, $"{feature}/{first}/addAttachment", "photo-one.png", 11);
        await AttachAsync(http, root, token!, $"{feature}/{first}/addAttachment", "sketch.png", 40);
        await AttachAsync(http, root, token!, $"{feature}/{second}/addAttachment", "photo-two.png", 200);

        return (root, token!, feature, parts, first, second);
    }

    private async Task<(string Feature, string[] Parts)> DefineAsync(string root, string token, string prefix, string fieldsJson)
    {
        string layer = prefix + Guid.NewGuid().ToString("N")[..8];

        (HttpStatusCode defined, string design) = await RequestAsync(
            HttpMethod.Post,
            $"{root}/admin/hosted/define",
            token,
            "{\"name\":\"" + layer + "\",\"geometryType\":\"Point\",\"fields\":" + fieldsJson + "}");

        Assert.True(defined == HttpStatusCode.Created, $"Defining a layer answered {(int)defined}: {design}");

        string feature = JsonDocument.Parse(design).RootElement
            .GetProperty("services").GetProperty("feature").GetString()!;

        return (feature, feature.Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task DropAsync(string root, string token, string[] parts) =>
        await RequestAsync(
            HttpMethod.Delete,
            $"{root}/admin/featureservices/{parts[3]}?folder={parts[2]}&drop=true",
            token,
            json: null);

    private static HttpClient Client() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    private async Task<(HttpStatusCode Status, JsonElement Body)> AskAsync(string root, string token, string path)
    {
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Get, $"{root}{path}", token, json: null);
        return (status, JsonDocument.Parse(body).RootElement.Clone());
    }

    // ---------- queryAttachments ----------

    [Fact]
    public async Task Query_attachments_with_returnCountOnly_answers_a_count_per_feature_and_no_list()
    {
        (string root, string token, string feature, string[] parts, long first, long second) = await AttachedLayerAsync("zz_qa_count_");

        try
        {
            (HttpStatusCode status, JsonElement body) = await AskAsync(root, token,
                $"{feature}/queryAttachments?objectIds={first},{second}&returnCountOnly=true&f=json");

            Assert.Equal(HttpStatusCode.OK, status);

            JsonElement[] groups = [.. body.GetProperty("attachmentGroups").EnumerateArray()];
            Assert.Equal(2, groups.Length);
            Assert.Equal(2, groups.Single(g => g.GetProperty("parentObjectId").GetInt64() == first).GetProperty("count").GetInt32());
            Assert.Equal(1, groups.Single(g => g.GetProperty("parentObjectId").GetInt64() == second).GetProperty("count").GetInt32());
            Assert.All(groups, g => Assert.False(g.TryGetProperty("attachmentInfos", out _), "a count answer carries no list"));

            // Without it the answer is the list, as before.
            (_, JsonElement list) = await AskAsync(root, token, $"{feature}/queryAttachments?objectIds={first}&f=json");
            Assert.Equal(2, list.GetProperty("attachmentGroups")[0].GetProperty("attachmentInfos").GetArrayLength());

            // A count follows the same filters as the list: only a feature with a matching attachment is named.
            (_, JsonElement filtered) = await AskAsync(root, token,
                $"{feature}/queryAttachments?objectIds={first},{second}&returnCountOnly=true&size=100,300&f=json");
            JsonElement only = filtered.GetProperty("attachmentGroups").EnumerateArray().Single();
            Assert.Equal(second, only.GetProperty("parentObjectId").GetInt64());
            Assert.Equal(1, only.GetProperty("count").GetInt32());
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task Query_attachments_filters_by_size_expression_and_pages_and_refuses_what_it_does_not_do()
    {
        (string root, string token, string feature, string[] parts, long first, long second) = await AttachedLayerAsync("zz_qa_filter_");

        try
        {
            string ids = $"objectIds={first},{second}";

            JsonElement[] Infos(JsonElement body) =>
            [
                .. body.GetProperty("attachmentGroups").EnumerateArray()
                    .SelectMany(g => g.GetProperty("attachmentInfos").EnumerateArray()),
            ];

            // size=min,max in bytes.
            (_, JsonElement bySize) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&size=30,100&f=json");
            Assert.Equal(["sketch.png"], Infos(bySize).Select(i => i.GetProperty("name").GetString()!));

            // attachmentsDefinitionExpression, by the field names the reference lists.
            (_, JsonElement byName) = await AskAsync(root, token,
                $"{feature}/queryAttachments?{ids}&attachmentsDefinitionExpression={Uri.EscapeDataString("ATT_NAME LIKE 'photo%'")}&f=json");
            Assert.Equal(["photo-one.png", "photo-two.png"], Infos(byName).Select(i => i.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));

            (_, JsonElement byBoth) = await AskAsync(root, token,
                $"{feature}/queryAttachments?{ids}&attachmentsDefinitionExpression={Uri.EscapeDataString("ATT_NAME LIKE 'photo%' AND DATA_SIZE > 100")}&f=json");
            Assert.Equal(["photo-two.png"], Infos(byBoth).Select(i => i.GetProperty("name").GetString()!));

            // D-462, 2026-12-10: the feature's GlobalID as REL_GLOBALID and the attachment's as GLOBALID or
            // AttachmentGlobalID, braced or not, in either case — as an ArcGIS Online hosted layer answered them.
            (_, JsonElement all) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&f=json");
            JsonElement secondGroup = all.GetProperty("attachmentGroups").EnumerateArray()
                .Single(g => g.GetProperty("parentObjectId").GetInt64() == second);
            string parentGlobal = secondGroup.GetProperty("parentGlobalId").GetString()!;
            Assert.False(string.IsNullOrEmpty(parentGlobal), "A hosted layer's feature has a GlobalID.");
            string sketchGlobal = Infos(all).Single(i => i.GetProperty("name").GetString() == "sketch.png").GetProperty("globalId").GetString()!;

            foreach (string expression in (string[])[
                $"REL_GLOBALID = '{parentGlobal}'",
                $"REL_GLOBALID = '{parentGlobal.Trim('{', '}').ToLowerInvariant()}'",
                $"REL_GLOBALID IN ('{parentGlobal}', '{{00000000-0000-0000-0000-000000000000}}')",
            ])
            {
                (_, JsonElement byParent) = await AskAsync(root, token,
                    $"{feature}/queryAttachments?{ids}&attachmentsDefinitionExpression={Uri.EscapeDataString(expression)}&f=json");
                Assert.True(Infos(byParent).Select(i => i.GetProperty("name").GetString()!).SequenceEqual(["photo-two.png"]), $"{expression}: {byParent}");
            }

            foreach (string expression in (string[])[
                $"GLOBALID = '{sketchGlobal}'",
                $"AttachmentGlobalID = '{sketchGlobal.Trim('{', '}').ToLowerInvariant()}'",
                $"AttachmentGlobalID LIKE '{sketchGlobal.Trim('{', '}').ToLowerInvariant()[..4]}%' AND ATT_NAME = 'sketch.png'",
            ])
            {
                (_, JsonElement byOwn) = await AskAsync(root, token,
                    $"{feature}/queryAttachments?{ids}&attachmentsDefinitionExpression={Uri.EscapeDataString(expression)}&f=json");
                Assert.True(Infos(byOwn).Select(i => i.GetProperty("name").GetString()!).SequenceEqual(["sketch.png"]), $"{expression}: {byOwn}");
            }

            // A page of attachments, cut in a stable order (feature, then attachment id).
            (_, JsonElement page1) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&resultRecordCount=2&f=json");
            (_, JsonElement page2) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&resultOffset=2&resultRecordCount=2&f=json");
            Assert.Equal(2, Infos(page1).Length);
            Assert.Equal(["photo-two.png"], Infos(page2).Select(i => i.GetProperty("name").GetString()!));

            // What it does not do is refused with a reason, never ignored.
            foreach (string refused in (string[])[
                "orderByFields=nosuchfield",
                "orderByFields=" + Uri.EscapeDataString("size SIDEWAYS"),
                "attachmentsWhere=1%3D1",
                "size=abc",
                "size=100,10",
                "attachmentsDefinitionExpression=" + Uri.EscapeDataString("nosuchfield = 1"),
                "attachmentsDefinitionExpression=" + Uri.EscapeDataString("ATT_NAME = 'x'; drop table y"),
                "resultRecordCount=0",
                "resultOffset=-1",
            ])
            {
                (HttpStatusCode status, JsonElement body) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&{refused}&f=json");

                Assert.True(status == HttpStatusCode.BadRequest, $"{refused} answered {(int)status}: {body}");
                Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetProperty("message").GetString()), refused);
            }
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task The_layer_document_advertises_what_query_attachments_does()
    {
        (string root, string token, string feature, string[] parts, _, _) = await AttachedLayerAsync("zz_qa_doc_");

        try
        {
            (_, JsonElement layer) = await AskAsync(root, token, $"{feature}?f=json");
            JsonElement advanced = layer.GetProperty("advancedQueryCapabilities");

            Assert.True(advanced.GetProperty("supportsQueryAttachments").GetBoolean());
            Assert.True(advanced.GetProperty("supportsQueryAttachmentsCountOnly").GetBoolean());
            Assert.True(advanced.GetProperty("supportsQueryAttachmentsWithReturnUrl").GetBoolean());

            // D-462: ordering and EXIF are read, so both are advertised.
            Assert.True(advanced.GetProperty("supportsQueryAttachmentOrderByFields").GetBoolean());

            Dictionary<string, bool> properties = layer.GetProperty("attachmentProperties").EnumerateArray()
                .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("isEnabled").GetBoolean());
            Assert.True(properties["keywords"]);
            Assert.True(properties["size"]);
            Assert.True(properties["exifInfo"], "EXIF is read when returnMetadata is asked, so it says so");

            // D-462: each names the field an attachmentsDefinitionExpression uses, as ArcGIS writes it.
            Dictionary<string, string> fieldNames = layer.GetProperty("attachmentProperties").EnumerateArray()
                .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("fieldName").GetString()!);
            Assert.Equal("ATT_NAME", fieldNames["name"]);
            Assert.Equal("ATTACHMENTID", fieldNames["id"]);
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task Query_attachments_orders_by_the_fields_asked_and_reads_a_jpegs_exif_when_metadata_is_asked()
    {
        // D-462: orderByFields (12.0) and returnMetadata, from the queryAttachments reference
        // (https://developers.arcgis.com/rest/services-reference/enterprise/query-attachments-feature-service-layer/).
        (string root, string token, string feature, string[] parts, long first, long second) = await AttachedLayerAsync("zz_qa_order_");

        try
        {
            using HttpClient http = Client();
            await AttachJpegAsync(http, root, token, $"{feature}/{second}/addAttachment", "field-photo.jpg");
            string ids = $"objectIds={first},{second}";

            static string[] Names(JsonElement body) =>
            [
                .. body.GetProperty("attachmentGroups").EnumerateArray()
                    .SelectMany(g => g.GetProperty("attachmentInfos").EnumerateArray())
                    .Select(i => i.GetProperty("name").GetString()!),
            ];

            // Largest first, across the features; then by name, ascending when unsaid.
            (HttpStatusCode status, JsonElement bySize) = await AskAsync(root, token,
                $"{feature}/queryAttachments?{ids}&orderByFields={Uri.EscapeDataString("DATA_SIZE DESC")}&f=json");
            Assert.True(status == HttpStatusCode.OK, $"orderByFields answered {(int)status}: {bySize}");
            // Within each feature's group the attachments are in the order asked, and the groups follow the order of their
            // first attachment in it (INFERRED, D-462): the largest attachment, 200 bytes, is feature two's.
            long[][] sizes = [.. bySize.GetProperty("attachmentGroups").EnumerateArray()
                .Select(g => g.GetProperty("attachmentInfos").EnumerateArray().Select(i => i.GetProperty("size").GetInt64()).ToArray())];
            Assert.All(sizes, group => Assert.Equal(group.OrderByDescending(x => x), group));
            Assert.Equal(4, sizes.Sum(g => g.Length));
            Assert.Equal(second, bySize.GetProperty("attachmentGroups")[0].GetProperty("parentObjectId").GetInt64());

            (_, JsonElement byName) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&orderByFields=name&f=json");
            Assert.Equal(["field-photo.jpg", "photo-two.png", "photo-one.png", "sketch.png"], Names(byName));

            // A page is cut from the order asked.
            (_, JsonElement page) = await AskAsync(root, token,
                $"{feature}/queryAttachments?{ids}&orderByFields={Uri.EscapeDataString("name DESC")}&resultRecordCount=1&f=json");
            Assert.Equal(["sketch.png"], Names(page));

            // EXIF: null unless asked; asked, the JPEG's groups and tags, and still null for a PNG.
            static JsonElement Info(JsonElement body, string name) => body.GetProperty("attachmentGroups").EnumerateArray()
                .SelectMany(g => g.GetProperty("attachmentInfos").EnumerateArray()).Single(i => i.GetProperty("name").GetString() == name);

            (_, JsonElement plain) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&f=json");
            Assert.Equal(JsonValueKind.Null, Info(plain, "field-photo.jpg").GetProperty("exifInfo").ValueKind);

            (_, JsonElement asked) = await AskAsync(root, token, $"{feature}/queryAttachments?{ids}&returnMetadata=true&f=json");
            Assert.Equal(JsonValueKind.Null, Info(asked, "photo-one.png").GetProperty("exifInfo").ValueKind);
            JsonElement exif = Info(asked, "field-photo.jpg").GetProperty("exifInfo");
            Dictionary<string, JsonElement> tags = exif.EnumerateArray()
                .SelectMany(g => g.GetProperty("tags").EnumerateArray())
                .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("value"));
            Assert.Equal("Graticula Test Camera", tags["Model"].GetString());
            Assert.Equal(6, tags["Orientation"].GetInt32());
            Assert.Equal("2026:12:10 03:00:00", tags["DateTimeOriginal"].GetString());
            Assert.Equal(41.00833333, tags["GPSLatitude"].GetDouble(), 6);
            Assert.Equal(-29.5, tags["GPSLongitude"].GetDouble(), 6);
            Assert.Contains(exif.EnumerateArray(), g => g.GetProperty("name").GetString() == "GPS");
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    /// <summary>
    /// A JPEG the test writes: SOI, an APP1 Exif segment (little-endian TIFF; IFD0 with Model and Orientation and pointers to
    /// the Exif and GPS IFDs; DateTimeOriginal; 41° 0' 30" N, 29° 30' W), and EOI — the layouts of ITU-T T.81 and Exif 2.32.
    /// </summary>
    internal static byte[] JpegWithExif()
    {
        List<byte> tiff = [];
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(long v) { for (int i = 0; i < 4; i++) tiff.Add((byte)(v >> (8 * i))); }
        void Entry(int tag, int type, long count, long value) { U16(tag); U16(type); U32(count); U32(value); }

        byte[] model = Encoding.ASCII.GetBytes("Graticula Test Camera\0");
        byte[] when = Encoding.ASCII.GetBytes("2026:12:10 03:00:00\0");
        // Offsets from the TIFF header: IFD0 at 8 (4 entries), then Exif IFD (1 entry), GPS IFD (4 entries), then data.
        const int Ifd0 = 8, Ifd0Size = 2 + (4 * 12) + 4;
        const int ExifIfd = Ifd0 + Ifd0Size, ExifSize = 2 + 12 + 4;
        const int GpsIfd = ExifIfd + ExifSize, GpsSize = 2 + (4 * 12) + 4;
        int data = GpsIfd + GpsSize;
        int modelAt = data, whenAt = modelAt + model.Length, latAt = whenAt + when.Length, lonAt = latAt + 24;

        tiff.AddRange("II"u8.ToArray());
        U16(42);
        U32(Ifd0);
        U16(4);
        Entry(0x0110, 2, model.Length, modelAt);
        Entry(0x0112, 3, 1, 6);
        Entry(0x8769, 4, 1, ExifIfd);
        Entry(0x8825, 4, 1, GpsIfd);
        U32(0);
        U16(1);
        Entry(0x9003, 2, when.Length, whenAt);
        U32(0);
        U16(4);
        Entry(0x0001, 2, 2, 'N');
        Entry(0x0002, 5, 3, latAt);
        Entry(0x0003, 2, 2, 'W');
        Entry(0x0004, 5, 3, lonAt);
        U32(0);
        tiff.AddRange(model);
        tiff.AddRange(when);
        foreach ((long n, long d) in new[] { (41L, 1L), (0L, 1L), (30L, 1L), (29L, 1L), (30L, 1L), (0L, 1L) })
        {
            U32(n);
            U32(d);
        }

        byte[] app1 = [.. "Exif\0\0"u8.ToArray(), .. tiff];
        int length = app1.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. app1,
            0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xD9];
    }

    private static async Task AttachJpegAsync(HttpClient http, string root, string token, string path, string name)
    {
        using MultipartFormDataContent form = new();
        ByteArrayContent file = new(JpegWithExif());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "attachment", name);
        form.Add(new StringContent("json"), "f");

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{root}{path}")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {body}");
    }

    /// <summary>
    /// D-589, 2026-12-10: a <c>keywords</c> part is kept whether it comes before the file or after it, on
    /// <c>addAttachment</c> and on <c>updateAttachment</c>. Until then a part after the file was dropped without a word.
    /// </summary>
    [Fact]
    public async Task Keywords_are_kept_before_the_file_and_after_it_on_add_and_on_update()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");

        (string feature, string[] parts) = await DefineAsync(root, token!, "zz_qa_kw_", "[{\"name\":\"label\",\"type\":\"text\",\"nullable\":true}]");

        try
        {
            using HttpClient http = Client();
            JsonElement added = await PostFormAsync(http, root, token!, $"{feature}/addFeatures",
                "[{\"geometry\":{\"x\":1000,\"y\":2000,\"spatialReference\":{\"wkid\":3857}},\"attributes\":{\"label\":\"a\"}}]");
            long oid = added.GetProperty("addResults")[0].GetProperty("objectId").GetInt64();

            int before = await SendPartsAsync(http, root, token!, $"{feature}/{oid}/addAttachment", "addAttachmentResult",
                ("keywords", "q_before"), ("attachment", null));
            int after = await SendPartsAsync(http, root, token!, $"{feature}/{oid}/addAttachment", "addAttachmentResult",
                ("attachment", null), ("keywords", "q_after"));
            int replaced = await SendPartsAsync(http, root, token!, $"{feature}/{oid}/addAttachment", "addAttachmentResult",
                ("attachment", null));

            // An update with its keywords after the file, and one with them before it.
            await SendPartsAsync(http, root, token!, $"{feature}/{oid}/updateAttachment", "updateAttachmentResult",
                ("attachmentId", replaced.ToString(CultureInfo.InvariantCulture)), ("attachment", null), ("keywords", "q_updated_after"));
            await SendPartsAsync(http, root, token!, $"{feature}/{oid}/updateAttachment", "updateAttachmentResult",
                ("attachmentId", before.ToString(CultureInfo.InvariantCulture)), ("keywords", "q_updated_before"), ("attachment", null));

            (HttpStatusCode listed, JsonElement list) = await AskAsync(root, token!, $"{feature}/{oid}/attachments?f=json");
            Assert.Equal(HttpStatusCode.OK, listed);
            Dictionary<int, string> kept = list.GetProperty("attachmentInfos").EnumerateArray()
                .ToDictionary(a => a.GetProperty("id").GetInt32(), a => a.GetProperty("keywords").GetString() ?? "");

            Assert.Equal("q_updated_before", kept[before]);
            Assert.Equal("q_after", kept[after]);
            Assert.Equal("q_updated_after", kept[replaced]);
        }
        finally
        {
            await DropAsync(root, token!, parts);
        }
    }

    /// <summary>Posts multipart parts in the order given — a null value is the file — and answers the result's id.</summary>
    private static async Task<int> SendPartsAsync(
        HttpClient http, string root, string token, string path, string result, params (string Name, string? Value)[] sent)
    {
        using MultipartFormDataContent form = new();

        foreach ((string name, string? value) in sent)
        {
            if (value is null)
            {
                ByteArrayContent file = new([.. Png, .. new byte[20]]);
                file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(file, name, "photo.png");
            }
            else
            {
                form.Add(new StringContent(value), name);
            }
        }

        form.Add(new StringContent("json"), "f");

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{root}{path}")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {body}");
        JsonElement answer = JsonDocument.Parse(body).RootElement.GetProperty(result);
        Assert.True(answer.GetProperty("success").GetBoolean(), $"{path}: {body}");
        return answer.GetProperty("objectId").GetInt32();
    }

    // ---------- gdbVersion, outDistance ----------

    [Fact]
    public async Task A_version_other_than_the_default_is_ignored_on_a_read_and_refused_on_an_edit()
    {
        (string root, string token, string feature, string[] parts, long first, _) = await AttachedLayerAsync("zz_qa_gdb_");

        try
        {
            // The default version, in every spelling, is the one there is.
            foreach (string version in (string[])["", "sde.DEFAULT", "SDE.default", "DEFAULT"])
            {
                (HttpStatusCode ok, _) = await AskAsync(root, token,
                    $"{feature}/query?where=1%3D1&returnCountOnly=true&gdbVersion={Uri.EscapeDataString(version)}&f=json");
                Assert.Equal(HttpStatusCode.OK, ok);
            }

            // D-463, 2026-12-10: on a read it is ignored, as ArcGIS ignores it on a layer that says isDataVersioned: false —
            // the answer is the one version there is.
            (_, JsonElement described) = await AskAsync(root, token, $"{feature}?f=json");
            Assert.False(described.GetProperty("isDataVersioned").GetBoolean());

            (HttpStatusCode read, JsonElement answered) = await AskAsync(root, token,
                $"{feature}/query?where=1%3D1&returnCountOnly=true&gdbVersion=Edits&f=json");
            Assert.True(read == HttpStatusCode.OK, $"A read naming another version answered {(int)read}: {answered}");
            Assert.Equal(2, answered.GetProperty("count").GetInt32());

            (HttpStatusCode related, JsonElement relatedBody) = await AskAsync(root, token,
                $"{feature}/queryRelatedRecords?objectIds={first}&relationshipId=1&gdbVersion=Edits&f=json");
            Assert.False(relatedBody.TryGetProperty("error", out JsonElement relatedError)
                && (relatedError.GetProperty("message").GetString() ?? "").Contains("gdbVersion", StringComparison.Ordinal),
                $"queryRelatedRecords still refused the version: {(int)related} {relatedBody}");

            // An edit aimed at another version is not applied to the default one.
            using HttpClient http = Client();
            using FormUrlEncodedContent form = new([
                new("adds", "[{\"geometry\":{\"x\":5,\"y\":5,\"spatialReference\":{\"wkid\":3857}},\"attributes\":{\"label\":\"z\"}}]"),
                new("gdbVersion", "Edits"),
                new("f", "json"),
            ]);
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{root}{feature}/applyEdits")) { Content = form };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage edit = await http.SendAsync(request);
            string answer = await edit.Content.ReadAsStringAsync();
            Assert.True(edit.StatusCode == HttpStatusCode.BadRequest, $"applyEdits with another version answered {(int)edit.StatusCode}: {answer}");

            (_, JsonElement count) = await AskAsync(root, token, $"{feature}/query?where=1%3D1&returnCountOnly=true&f=json");
            Assert.Equal(2, count.GetProperty("count").GetInt32());
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task OutDistance_is_refused_by_name_when_it_has_a_value()
    {
        (string root, string token, string feature, string[] parts, _, _) = await AttachedLayerAsync("zz_qa_dist_");

        try
        {
            (HttpStatusCode empty, _) = await AskAsync(root, token, $"{feature}/query?where=1%3D1&returnCountOnly=true&outDistance=&f=json");
            Assert.Equal(HttpStatusCode.OK, empty);

            (HttpStatusCode given, JsonElement body) = await AskAsync(root, token, $"{feature}/query?where=1%3D1&outDistance=5&f=json");
            Assert.Equal(HttpStatusCode.BadRequest, given);
            Assert.Contains("outDistance", body.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    // ---------- queryBins ----------

    /// <summary>Ten points: <c>v</c> is 0, 10, 20 … 90, and <c>d</c> is one day apart from 2025-01-01 00:00 UTC.</summary>
    private async Task<(string Root, string Token, string Feature, string[] Parts)> BinnedLayerAsync()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);

        Assert.False(token is null, "No administrator credential.");

        (string feature, string[] parts) = await DefineAsync(root, token!, "zz_qb_",
            "[{\"name\":\"v\",\"type\":\"integer\",\"nullable\":true},{\"name\":\"d\",\"type\":\"date\",\"nullable\":true},{\"name\":\"g\",\"type\":\"text\",\"nullable\":true}]");

        long day = 86_400_000L;
        long origin = 1_735_689_600_000L; // 2025-01-01T00:00:00Z

        List<string> rows = [];

        for (int i = 0; i < 10; i++)
        {
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{{\"geometry\":{{\"x\":{1000 + i},\"y\":2000,\"spatialReference\":{{\"wkid\":3857}}}},\"attributes\":{{\"v\":{i * 10},\"d\":{origin + (i * day)},\"g\":\"{(i < 5 ? "lo" : "hi")}\"}}}}"));
        }

        using HttpClient http = Client();
        JsonElement added = await PostFormAsync(http, root, token!, $"{feature}/addFeatures", "[" + string.Join(",", rows) + "]");
        Assert.True(added.GetProperty("addResults").EnumerateArray().All(r => r.GetProperty("success").GetBoolean()), added.ToString());

        return (root, token!, feature, parts);
    }

    private static string Bin(string json) => "bin=" + Uri.EscapeDataString(json);

    [Fact]
    public async Task Query_bins_divides_a_numeric_field_by_boundaries_interval_and_count_with_empty_bins_filled()
    {
        (string root, string token, string feature, string[] parts) = await BinnedLayerAsync();

        try
        {
            // Boundaries: lower inclusive, upper exclusive, the last upper inclusive.
            (HttpStatusCode status, JsonElement bounded) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"fixedBoundariesBin\",\"onField\":\"v\",\"parameters\":{\"boundaries\":[0,30,60,90]}}")}"
                + "&outStatistics=" + Uri.EscapeDataString("[{\"statisticType\":\"count\",\"onStatisticField\":\"objectid\",\"outStatisticFieldName\":\"n\"},"
                    + "{\"statisticType\":\"sum\",\"onStatisticField\":\"v\",\"outStatisticFieldName\":\"total\"}]")
                + "&f=json");

            Assert.True(status == HttpStatusCode.OK, bounded.ToString());

            (double Lower, double Upper, long N, double Total)[] got =
            [
                .. bounded.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes")).Select(a =>
                    (a.GetProperty("lowerBoundary").GetDouble(), a.GetProperty("upperBoundary").GetDouble(),
                        a.GetProperty("n").GetInt64(), a.GetProperty("total").GetDouble())),
            ];

            Assert.Equal([(0, 30, 3, 30), (30, 60, 3, 120), (60, 90, 4, 300)], got);
            Assert.Equal(
                ["lowerBoundary", "upperBoundary", "n", "total"],
                bounded.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!));

            // A fixed interval with a start and an end holds the empty bins too, and the default statistic is `frequency`.
            (_, JsonElement interval) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":20,\"start\":-40,\"end\":100}}")}&f=json");
            long[] frequency = [.. interval.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes").GetProperty("frequency").GetInt64())];
            Assert.Equal([0, 0, 2, 2, 2, 2, 2], frequency);
            Assert.Equal(-40, interval.GetProperty("features")[0].GetProperty("attributes").GetProperty("lowerBoundary").GetDouble());

            // The where clause filters what is binned, and a count of nothing is 0 rather than a missing bin.
            (_, JsonElement filtered) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"autoIntervalBin\",\"onField\":\"v\",\"parameters\":{\"numberOfBins\":3,\"start\":0,\"end\":90}}")}"
                + $"&where={Uri.EscapeDataString("g = 'lo'")}&f=json");
            Assert.Equal([3, 2, 0], filtered.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes").GetProperty("frequency").GetInt64()));

            // binOrder, hideUpperBound and the aliases.
            (_, JsonElement shaped) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"fixedBoundariesBin\",\"onField\":\"v\",\"parameters\":{\"boundaries\":[0,50,100]},\"hideUpperBound\":true}")}"
                + "&binOrder=DESC&lowerBoundaryAlias=lo&f=json");
            JsonElement[] features = [.. shaped.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes"))];
            Assert.Equal([50, 0], features.Select(a => a.GetProperty("lo").GetDouble()));
            Assert.All(features, a => Assert.False(a.TryGetProperty("upperBoundary", out _)));
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task Query_bins_divides_a_date_field_by_a_unit_and_an_offset()
    {
        (string root, string token, string feature, string[] parts) = await BinnedLayerAsync();

        try
        {
            long origin = 1_735_689_600_000L;
            long day = 86_400_000L;

            // Days, three at a time, from the stated start; the last bin stops at the data unless the full interval is asked for.
            (HttpStatusCode status, JsonElement bins) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin($"{{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{{\"unit\":\"day\",\"number\":3,\"start\":{origin}}}}}")}&f=json");

            Assert.True(status == HttpStatusCode.OK, bins.ToString());

            JsonElement[] rows = [.. bins.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes"))];
            Assert.Equal([3, 3, 3, 1], rows.Select(a => a.GetProperty("frequency").GetInt64()));
            Assert.Equal(origin, rows[0].GetProperty("lowerBoundary").GetInt64());
            Assert.Equal(origin + (3 * day), rows[0].GetProperty("upperBoundary").GetInt64());
            Assert.Equal(origin + (9 * day), rows[3].GetProperty("upperBoundary").GetInt64());
            Assert.Equal("esriFieldTypeDate", bins.GetProperty("fields")[0].GetProperty("type").GetString());

            (_, JsonElement full) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin($"{{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{{\"unit\":\"day\",\"number\":3,\"start\":{origin},\"returnFullIntervalBin\":true}}}}")}&f=json");
            Assert.Equal(origin + (12 * day), full.GetProperty("features")[3].GetProperty("attributes").GetProperty("upperBoundary").GetInt64());

            // An offset moves every boundary: with 12 hours the bins begin at noon, and the first holds the first day's noon-to-noon.
            (_, JsonElement shifted) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin($"{{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{{\"unit\":\"day\",\"start\":{origin - (12 * 3_600_000L)},\"offset\":{{\"number\":12,\"unit\":\"hour\"}}}}}}")}&f=json");
            Assert.Equal(10, shifted.GetProperty("features").GetArrayLength());

            // Calendar months: all ten rows are in January 2025, and the bin is the data's extent.
            (_, JsonElement months) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{\"unit\":\"month\"}}")}&f=json");
            JsonElement month = months.GetProperty("features").EnumerateArray().Single().GetProperty("attributes");
            Assert.Equal(10, month.GetProperty("frequency").GetInt64());
            Assert.Equal(origin, month.GetProperty("lowerBoundary").GetInt64());

            // D-461: snapped to the last value, the bins run backward from it — the last bin ends at the last day and holds
            // it, and the first holds what is left: one day, then three, three, three.
            (HttpStatusCode lastStatus, JsonElement backward) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{\"unit\":\"day\",\"number\":3,\"snapToData\":\"last\",\"returnFullIntervalBin\":true}}")}&f=json");
            Assert.True(lastStatus == HttpStatusCode.OK, backward.ToString());
            JsonElement[] back = [.. backward.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes"))];
            Assert.Equal([1, 3, 3, 3], back.Select(a => a.GetProperty("frequency").GetInt64()));
            Assert.Equal(origin + (9 * day), back[3].GetProperty("upperBoundary").GetInt64());
            Assert.Equal(origin - (3 * day), back[0].GetProperty("lowerBoundary").GetInt64());

            // Weeks follow firstDayOfWeek (1 Monday .. 7 Sunday): 2025-01-01 is a Wednesday.
            (_, JsonElement weeks) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{\"unit\":\"week\"},\"firstDayOfWeek\":1}")}&f=json");
            Assert.Equal([5, 5], weeks.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes").GetProperty("frequency").GetInt64()));
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task Query_bins_refuses_by_name_what_it_does_not_do()
    {
        (string root, string token, string feature, string[] parts) = await BinnedLayerAsync();

        try
        {
            foreach (string refused in (string[])[
                Bin("{\"type\":\"lodBin\",\"onField\":\"v\",\"parameters\":{}}"),
                Bin("{\"type\":\"classificationBin\",\"onField\":\"v\",\"parameters\":{}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5},\"stackBy\":[\"g\"]}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5},\"splitBy\":\"g\"}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5},\"transformation\":\"naturalLog\"}"),
                Bin("{\"type\":\"dateBin\",\"onField\":\"d\",\"parameters\":{\"unit\":\"month\",\"snapToData\":\"last\"}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"d\",\"parameters\":{\"interval\":5}}"),
                Bin("{\"type\":\"dateBin\",\"onField\":\"v\",\"parameters\":{\"unit\":\"day\"}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"nosuch\",\"parameters\":{\"interval\":5}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":0}}"),
                Bin("{\"type\":\"fixedBoundariesBin\",\"onField\":\"v\",\"parameters\":{\"boundaries\":[5,1]}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":0.0001}}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5}}") + "&async=true",
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5}}") + "&returnCentroid=true",
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5}}") + "&outTimeReference=" + Uri.EscapeDataString("{\"timeZone\":\"Pacific Standard Time\"}"),
                Bin("{\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":5}}") + "&orderByFields=v",
                "where=1%3D1",
            ])
            {
                (HttpStatusCode status, JsonElement body) = await AskAsync(root, token, $"{feature}/queryBins?{refused}&f=json");

                Assert.True(status == HttpStatusCode.BadRequest, $"{refused} answered {(int)status}: {body}");
                Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetProperty("message").GetString()), refused);
            }
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    /// <summary>
    /// D-461: <c>stackBy</c> and <c>splitBy</c> in the shapes a public ArcGIS Online layer answered on 2026-12-10 — a bin
    /// number from 1, a stacked bin's categories in <c>stackedAttributes</c> with the empty ones left out, a series per
    /// category with every bin, empty ones counted 0.
    /// </summary>
    [Fact]
    public async Task Query_bins_stacks_and_splits_by_a_category_as_observed()
    {
        (string root, string token, string feature, string[] parts) = await BinnedLayerAsync();

        try
        {
            // v is 0, 10, … 90; g is "lo" below 50 and "hi" from it. Bins of 30 from 0 to 90: 0–20, 30–50, 60–90.
            const string bins = "\"type\":\"fixedIntervalBin\",\"onField\":\"v\",\"parameters\":{\"interval\":30,\"start\":0,\"end\":90}";

            (HttpStatusCode status, JsonElement stacked) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{" + bins + ",\"stackBy\":{\"value\":\"g\",\"type\":\"field\"}}")}&f=json");
            Assert.True(status == HttpStatusCode.OK, stacked.ToString());
            Assert.Equal(["g", "frequency"], stacked.GetProperty("stackFieldNames").EnumerateArray().Select(n => n.GetString()!));
            Assert.Equal(["bin", "lowerBoundary", "upperBoundary", "g", "frequency"],
                stacked.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!));

            JsonElement[] stacks = [.. stacked.GetProperty("features").EnumerateArray()];
            Assert.Equal([1, 2, 3], stacks.Select(f => f.GetProperty("attributes").GetProperty("bin").GetInt32()));
            Assert.Equal(
                ["lo:3", "hi:1 lo:2", "hi:4"],
                stacks.Select(f => string.Join(" ", f.GetProperty("stackedAttributes").EnumerateArray()
                    .Select(e => $"{e.GetProperty("g").GetString()}:{e.GetProperty("frequency").GetInt64()}"))));
            Assert.False(stacks[0].GetProperty("attributes").TryGetProperty("frequency", out _));

            (status, JsonElement split) = await AskAsync(root, token,
                $"{feature}/queryBins?{Bin("{" + bins + ",\"splitBy\":{\"value\":\"g\",\"type\":\"Field\"}}")}&f=json");
            Assert.True(status == HttpStatusCode.OK, split.ToString());
            Assert.Equal(["g", "bin", "lowerBoundary", "upperBoundary", "frequency"],
                split.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!));
            Assert.Equal(
                ["hi/1:0", "hi/2:1", "hi/3:4", "lo/1:3", "lo/2:2", "lo/3:0"],
                split.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes")).Select(a =>
                    $"{a.GetProperty("g").GetString()}/{a.GetProperty("bin").GetInt32()}:{a.GetProperty("frequency").GetInt64()}"));

            // A SQL expression, a field that is not a category, and the same field twice are refused by name.
            foreach (string refused in (string[])[
                ",\"stackBy\":{\"value\":\"upper(g)\",\"type\":\"sqlExpression\"}",
                ",\"splitBy\":{\"value\":\"d\",\"type\":\"field\"}",
                ",\"stackBy\":{\"value\":\"g\"},\"splitBy\":{\"value\":\"g\"}",
            ])
            {
                (status, JsonElement body) = await AskAsync(root, token, $"{feature}/queryBins?{Bin("{" + bins + refused + "}")}&f=json");
                Assert.True(status == HttpStatusCode.BadRequest, $"{refused} answered {(int)status}: {body}");
            }
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    [Fact]
    public async Task The_layer_document_advertises_query_bins_as_it_is_answered()
    {
        (string root, string token, string feature, string[] parts) = await BinnedLayerAsync();

        try
        {
            (_, JsonElement layer) = await AskAsync(root, token, $"{feature}?f=json");
            JsonElement caps = layer.GetProperty("queryBinsCapabilities");

            foreach (string yes in (string[])["supportsAutoIntervalBin", "supportsFixedIntervalBin", "supportsFixedBoundariesBin", "supportsDateBin", "supportsFirstDayOfWeek", "supportsReturnFullIntervalBin"])
            {
                Assert.True(caps.GetProperty(yes).GetBoolean(), yes);
            }

            // D-461: stackBy and splitBy are answered since 2026-12-10.
            Assert.True(caps.GetProperty("supportsStackBy").GetBoolean());
            Assert.True(caps.GetProperty("supportsSplitBy").GetBoolean());

            foreach (string no in (string[])["supportsAsync", "supportsNormalization", "supportsClassificationBin"])
            {
                Assert.False(caps.GetProperty(no).GetBoolean(), no);
            }
        }
        finally
        {
            await DropAsync(root, token, parts);
        }
    }

    // ---------- helpers ----------

    private static async Task<JsonElement> PostFormAsync(HttpClient http, string root, string token, string path, string features)
    {
        using FormUrlEncodedContent form = new([new("features", features), new("f", "json")]);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{root}{path}")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await http.SendAsync(request);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task AttachAsync(HttpClient http, string root, string token, string path, string name, int bytes)
    {
        using MultipartFormDataContent form = new();
        byte[] content = [.. Png, .. new byte[bytes - Png.Length]];
        ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "attachment", name);
        form.Add(new StringContent("json"), "f");

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{root}{path}")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {body}");
    }
}
