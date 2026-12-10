using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Graticula.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// D-472: an offline replica carries its layer's contingent values — the field groups in the dataset's definition and the
/// values in <c>GDB_Items.ContingentValues</c>, where a mobile geodatabase ArcGIS Pro writes keeps them (research note
/// <c>mobile-geodatabase-format.md</c> §7).
/// </summary>
/// <remarks>
/// The file is downloaded as a client downloads it and opened with plain SQLite; its blob is read with the plain wire
/// reader. Whether ArcGIS reads such a file was checked by hand with <c>arcpy.da.ListContingentValues</c> (§7).
/// </remarks>
[Collection("catalogue walk")]
public sealed class ContingentValuesOfflineTests : ArcGisClient
{
    [Fact]
    public async Task A_replica_carries_the_field_groups_and_values_its_layer_serves()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);

        Assert.False(token is null, "No administrator credential.");

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string layer = "zz_d472_" + suffix;
        string makes = "Makes472_" + suffix;

        (HttpStatusCode defined, string design) = await RequestAsync(
            HttpMethod.Post,
            $"{root}/admin/hosted/define",
            token!,
            JsonSerializer.Serialize(new
            {
                name = layer,
                geometryType = "Point",
                fields = new object[]
                {
                    new { name = "make", type = "text", nullable = true },
                    new { name = "model", type = "integer", nullable = true },
                    new { name = "size", type = "double", nullable = true },
                },
            }));

        Assert.True(defined == HttpStatusCode.Created, $"Defining a layer answered {(int)defined}: {design}");

        string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
        string[] parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string service = feature[..feature.LastIndexOf('/')];
        string directory = Path.Combine(Path.GetTempPath(), "graticula-conformance-d472-" + suffix);

        try
        {
            (HttpStatusCode domains, string domainSaid) = await RequestAsync(
                HttpMethod.Put, $"{root}/admin/layers/{layer}/fields", token!,
                JsonSerializer.Serialize(new
                {
                    overrides = new object[]
                    {
                        new
                        {
                            column = "make",
                            domain = new
                            {
                                type = "codedValue",
                                name = makes,
                                codedValues = new object[] { new { code = "BOE", name = "Boeing" }, new { code = "AIR", name = "Airbus" } },
                            },
                        },
                    },
                }));
            Assert.True(domains == HttpStatusCode.OK, $"Setting a domain answered {(int)domains}: {domainSaid}");

            const string definition = """
                {"fieldGroups": [{"name": "make_model", "restrictive": true, "fields": ["make", "model", "size"]}],
                 "contingentValues": [
                   {"id": 1, "fieldGroup": "make_model", "entries": [["make", "CODED_VALUE", "AIR"], ["model", "CODED_VALUE", 320], ["size", "RANGE", [1.5, 4]]]},
                   {"id": 2, "fieldGroup": "make_model", "retired": true, "entries": [["make", "CODED_VALUE", "BOE"], ["model", "ANY", null], ["size", "NULL", null]]}]}
                """;
            (HttpStatusCode set, string stored) = await RequestAsync(
                HttpMethod.Put, $"{root}/admin/layers/{layer}/contingent-values", token!, definition);
            Assert.True(set == HttpStatusCode.OK, $"Storing contingent values answered {(int)set}: {stored}");

            (HttpStatusCode synced, string syncSaid) = await RequestAsync(
                HttpMethod.Post, $"{root}/admin/services/{parts[3]}/sync?folder={parts[2]}", token!, JsonSerializer.Serialize(new { enabled = true }));
            Assert.True(synced == HttpStatusCode.OK, $"Enabling sync answered {(int)synced}: {syncSaid}");

            JsonElement status = await PostFormAsync(root, token!, $"{service}/createReplica",
                ("dataFormat", "sqlite"), ("replicaName", "d472_" + suffix), ("layers", "[0]"), ("syncModel", "perLayer"),
                ("async", "false"), ("transportType", "esriTransportTypeUrl"), ("f", "json"));
            Assert.Equal("Completed", status.GetProperty("status").GetString());

            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "replica.geodatabase");
            using (HttpRequestMessage download = new(HttpMethod.Get, new Uri(status.GetProperty("resultUrl").GetString()!)))
            {
                download.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage answered = await Http.SendAsync(download);
                Assert.True(answered.IsSuccessStatusCode, $"The replica's file answered {(int)answered.StatusCode}");
                await File.WriteAllBytesAsync(file, await answered.Content.ReadAsByteArrayAsync());
            }

            (string xml, byte[] blob) = ReadDataset(file);

            Assert.Contains(
                "<FieldGroups xsi:type='typens:ArrayOfFieldGroup'><FieldGroup xsi:type='typens:FieldGroup'><Name>make_model</Name>"
                + "<Fields xsi:type='typens:Names'><Name>make</Name><Name>model</Name><Name>size</Name></Fields>"
                + "<IsEditingRestrictive>true</IsEditingRestrictive></FieldGroup></FieldGroups>",
                xml, StringComparison.Ordinal);

            IReadOnlyList<PbfReader.Field> group = Assert.Single(PbfReader.Read(blob).All(1)).Message;
            Assert.Equal("make_model", group.One(1).Text);
            string[] strings = [.. PbfReader.Read(blob).All(2).Select(s => s.Text)];
            Dictionary<ulong, IReadOnlyList<PbfReader.Field>> values = group.One(2).Message.All(1).ToDictionary(v => v.Message.One(1).Varint, v => v.Message);

            IReadOnlyList<PbfReader.Field>[] one = [.. values[1].All(4).Select(e => e.Message)];
            Assert.Equal("AIR", strings[(int)one[0].One(10).Varint]);
            Assert.Equal(320L, one[1].One(5).SInt);
            IReadOnlyList<PbfReader.Field> range = one[2].One(3).Message;
            Assert.Equal((1.5, 4d), (range.One(1).AsDouble, range.One(2).AsDouble));

            Assert.Equal(1UL, values[2].One(3).Varint);
            IReadOnlyList<PbfReader.Field>[] two = [.. values[2].All(4).Select(e => e.Message)];
            Assert.Equal("BOE", strings[(int)two[0].One(10).Varint]);
            Assert.Empty(two[1]);
            Assert.Empty(two[2].One(1).Bytes);
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/featureservices/{parts[3]}?folder={parts[2]}&drop=true", token!, json: null);
            (HttpStatusCode listed, string body) = await RequestAsync(HttpMethod.Get, $"{root}/admin/domains", token!, json: null);

            if (listed == HttpStatusCode.OK)
            {
                foreach (JsonElement domain in JsonDocument.Parse(body).RootElement.GetProperty("domains").EnumerateArray()
                    .Where(d => d.GetProperty("name").GetString() == makes))
                {
                    await RequestAsync(HttpMethod.Delete, $"{root}/admin/domains/{domain.GetProperty("id").GetString()}", token!, json: null);
                }
            }

            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The definition and contingent values of the one dataset item that carries values.</summary>
    private static (string Definition, byte[] Blob) ReadDataset(string file)
    {
        using SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using SqliteCommand command = db.CreateCommand();

        // No WHERE on Name: its index uses a collation plain SQLite does not have.
        command.CommandText = "select Definition, ContingentValues from GDB_Items";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, byte[])> carrying = [];

        while (reader.Read())
        {
            if (!reader.IsDBNull(1))
            {
                carrying.Add((reader.GetString(0), (byte[])reader.GetValue(1)));
            }
        }

        return Assert.Single(carrying);
    }

    private async Task<JsonElement> PostFormAsync(string root, string token, string path, params (string Key, string Value)[] fields)
    {
        using FormUrlEncodedContent form = new(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(path.StartsWith("http", StringComparison.Ordinal) ? path : $"{root}{path}")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
