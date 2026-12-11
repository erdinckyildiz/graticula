using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// D-526, D-510 and D-562: what this server builds from a registered PostGIS table — a locator's index, a network's
/// graph, a scene layer that asked to be made again on its own — notices the table edited outside the server, by plain
/// SQL, within seconds rather than at its hour's age limit or a press of Rebuild.
/// </summary>
/// <remarks>
/// <para>
/// <b>The mechanism under test is the table's own version</b> (<c>RegisteredTableVersion</c>, PostgreSQL's write
/// counters for the table), read before each request. The locator's age limit is left at its default of an hour, and
/// the network has no age limit at all, so a request that finds the new row can only have been rebuilt by the version.
/// </para>
/// <para>
/// <b>Each test makes its own database on the suite's PostgreSQL</b> with <c>GRATICULA_TEST_PG</c> and drops it, as
/// <c>ARegisteredLayerLeavesNothingBehindTests</c> does. The statistics a write leaves are sent by the writing backend
/// when it goes idle, up to ten seconds later (D-266), so each waits up to thirty seconds.
/// </para>
/// <para>
/// <b>The control</b> is the same tests with <c>RegisteredTableVersion.OfAsync</c> answering null: both time out on the
/// new row (run by hand, 2026-12-10).
/// </para>
/// </remarks>
[Collection("catalogue walk")]
public sealed class ARegisteredTableEditedOutsideIsNoticedTests : ArcGisClient
{
    private const double Lon0 = 32.85, Lat0 = 39.92, Step = 0.001;

    private static string? Connection => ARegisteredLayerLeavesNothingBehindTests.Connection;

    private static async Task<string> AdministratorAsync(string root)
    {
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");
        Assert.False(string.IsNullOrWhiteSpace(Connection),
            "GRATICULA_TEST_PG is not set, so this FAILS rather than skips: it makes its own database with that credential.");
        return token!;
    }

    private static async Task ExecuteAsync(string database, string sql)
    {
        await using NpgsqlConnection inside = new(ARegisteredLayerLeavesNothingBehindTests.On(database));
        await inside.OpenAsync();
        await using NpgsqlCommand command = new(sql, inside);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Registers the database and publishes one table of it; returns the source and the layer's address.</summary>
    private async Task<(string Source, string Layer)> PublishAsync(string root, string token, string database, string table, string type)
    {
        (HttpStatusCode registered, string made) = await RequestAsync(HttpMethod.Post, $"{root}/admin/datasources", token,
            JsonSerializer.Serialize(new { name = database, connectionString = ARegisteredLayerLeavesNothingBehindTests.On(database) }));
        Assert.True(registered is HttpStatusCode.OK or HttpStatusCode.Created, $"Registering '{database}' answered {(int)registered}: {made}");
        string source = JsonDocument.Parse(made).RootElement.GetProperty("id").GetString()!;

        (HttpStatusCode published, string answer) = await RequestAsync(HttpMethod.Post, $"{root}/admin/layers", token,
            JsonSerializer.Serialize(new
            {
                name = database,
                dataSourceId = source,
                schemaName = "public",
                tableName = table,
                geometryColumn = "shape",
                identityColumn = "id",
                objectIdColumn = "id",
                srid = 4326,
                geometryType = type,
                sharing = "private",
                serviceName = database,
            }));
        Assert.True(published is HttpStatusCode.OK or HttpStatusCode.Created, $"Publishing '{database}' answered {(int)published}: {answer}");
        string url = JsonDocument.Parse(answer).RootElement.GetProperty("url").GetString()!;
        return (source, url[url.IndexOf("/rest/services/", StringComparison.Ordinal)..]);
    }

    private async Task CleanUpAsync(string root, string token, string database, string? source)
    {
        await AdminAsync(HttpMethod.Delete, $"/admin/featureservices/{database}?drop=true&unchecked=true");
        (int listed, string bin) = await AdminAsync(HttpMethod.Get, "/admin/recycle-bin");
        if (listed == 200)
        {
            foreach (JsonElement entry in JsonDocument.Parse(bin).RootElement.GetProperty("entries").EnumerateArray()
                .Where(e => (e.GetProperty("title").GetString() ?? "").StartsWith(database, StringComparison.Ordinal)))
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/recycle-bin/{entry.GetProperty("id").GetString()}");
            }
        }

        if (source is not null)
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/datasources/{source}", token, null);
        }

        await ARegisteredLayerLeavesNothingBehindTests.DropDatabaseAsync(database);
    }

    private async Task<JsonElement> GetAsync(string url, string token)
    {
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Get, url, token, null);
        Assert.True(status == HttpStatusCode.OK, $"GET {url} answered {(int)status}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>D-526: an address inserted into a registered table by SQL is found by its locator within seconds.</summary>
    [Fact]
    public async Task A_locator_over_a_registered_table_finds_an_address_inserted_by_SQL()
    {
        string root = await RequireServerAsync();
        string token = await AdministratorAsync(root);
        string database = $"zz_regloc_{Guid.NewGuid():N}"[..20];
        string? source = null;
        string? locator = null;

        await ARegisteredLayerLeavesNothingBehindTests.CreateDatabaseAsync(database, withPostgis: true,
            "create table public.addresses (id integer primary key, shape geometry(Point, 4326), kapi text, sokak text, il text)",
            "insert into public.addresses values (1, 'SRID=4326;POINT(32.8541 39.9101)', '12', 'Lale Sokak', 'Ankara')");

        try
        {
            (source, string layer) = await PublishAsync(root, token, database, "addresses", "Point");
            // `/rest/services/[folder/]name/FeatureServer/n`: a registered service may have no folder.
            string[] parts = layer.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int at = Array.IndexOf(parts, "FeatureServer");
            string? folder = at == 4 ? parts[2] : null;

            (HttpStatusCode made, string created) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators", token,
                JsonSerializer.Serialize(new
                {
                    title = $"zz locator {database}",
                    folder,
                    service = parts[at - 1],
                    layer = int.Parse(parts[at + 1], System.Globalization.CultureInfo.InvariantCulture),
                    fields = new System.Collections.Generic.Dictionary<string, string> { ["houseNumber"] = "kapi", ["street"] = "sokak", ["city"] = "il" },
                }));
            Assert.True(made == HttpStatusCode.Created, $"Making a locator answered {(int)made}: {created}");
            locator = JsonDocument.Parse(created).RootElement.GetProperty("locator").GetProperty("id").GetString()!;
            string find = $"{root}/rest/services/locators/{locator}/GeocodeServer/findAddressCandidates?outFields=AddNum&f=json&SingleLine=";

            JsonElement first = await GetAsync(find + Uri.EscapeDataString("Lale Sokak 12 Ankara"), token);
            Assert.Equal("12", first.GetProperty("candidates")[0].GetProperty("attributes").GetProperty("AddNum").GetString());

            // Another program adds an address; nothing of this server is told.
            await ExecuteAsync(database, "insert into public.addresses values (2, 'SRID=4326;POINT(32.8611 39.9171)', '7', 'Menekşe Sokak', 'Ankara')");

            bool found = false;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            while (!found && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                JsonElement answer = await GetAsync(find + Uri.EscapeDataString("Menekşe Sokak 7 Ankara"), token);
                found = answer.GetProperty("candidates").EnumerateArray()
                    .Any(c => c.GetProperty("attributes").GetProperty("AddNum").GetString() == "7" && c.GetProperty("score").GetDouble() >= 90);
                if (!found)
                {
                    await Task.Delay(500);
                }
            }

            Assert.True(found, $"An address inserted by SQL was not found in {clock.Elapsed.TotalSeconds:F0} s (D-526).");
        }
        finally
        {
            if (locator is not null)
            {
                string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";
                await RequestAsync(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{locator}/delete?f=json", token, null);
            }

            await CleanUpAsync(root, token, database, source);
        }
    }

    /// <summary>D-510: a street inserted into a registered table by SQL is taken by the next routes within seconds.</summary>
    [Fact]
    public async Task A_network_over_a_registered_table_takes_a_street_inserted_by_SQL()
    {
        string root = await RequireServerAsync();
        string token = await AdministratorAsync(root);
        string database = $"zz_regnet_{Guid.NewGuid():N}"[..20];
        string name = database.Replace("zz_regnet_", "zzrn", StringComparison.Ordinal);
        string? source = null;
        bool published = false;

        string Line(int id, double x1, double y1, double x2, double y2) => FormattableString.Invariant(
            $"insert into public.streets values ({id}, 'SRID=4326;LINESTRING({x1} {y1}, {x2} {y2})', 30)");

        // Round the block: up, across, down. The straight way along the bottom is not there yet.
        await ARegisteredLayerLeavesNothingBehindTests.CreateDatabaseAsync(database, withPostgis: true,
            "create table public.streets (id integer primary key, shape geometry(LineString, 4326), kmh double precision)",
            Line(1, Lon0, Lat0, Lon0, Lat0 + Step),
            Line(2, Lon0, Lat0 + Step, Lon0 + Step, Lat0 + Step),
            Line(3, Lon0 + Step, Lat0 + Step, Lon0 + Step, Lat0));

        try
        {
            (source, string layer) = await PublishAsync(root, token, database, "streets", "LineString");

            (HttpStatusCode made, string answer) = await RequestAsync(HttpMethod.Post, $"{root}/content/network-services", token,
                JsonSerializer.Serialize(new { name, layer = root + layer, mapping = new { speedField = "kmh" } }));
            Assert.True(made == HttpStatusCode.Created, $"Publishing the network answered {(int)made}: {answer}");
            published = true;

            string solve = $"{root}/rest/services/Network/{name}/NAServer/Route/solve?f=json&outSR=4326&stops="
                + Uri.EscapeDataString(JsonSerializer.Serialize(new
                {
                    features = new object[]
                    {
                        new { geometry = new { x = Lon0, y = Lat0, spatialReference = new { wkid = 4326 } }, attributes = new { Name = "West" } },
                        new { geometry = new { x = Lon0 + Step, y = Lat0, spatialReference = new { wkid = 4326 } }, attributes = new { Name = "East" } },
                    },
                }));

            async Task<double> MetresAsync() =>
                (await GetAsync(solve, token)).GetProperty("routes").GetProperty("features")[0]
                    .GetProperty("attributes").GetProperty("Total_Kilometers").GetDouble() * 1000;

            double round = await MetresAsync();
            Assert.True(round > 250, $"Round the block is about 307 m; the route was {round:F0} m.");

            // Another program adds the straight street along the bottom.
            await ExecuteAsync(database, Line(4, Lon0, Lat0, Lon0 + Step, Lat0));

            double now = round;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            while (now > 100 && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                // The graph that answered before answers while the new one builds (ADR-322 §5.2).
                await Task.Delay(500);
                now = await MetresAsync();
            }

            Assert.True(now < 100, $"A street inserted by SQL was not taken in {clock.Elapsed.TotalSeconds:F0} s: the route is still {now:F0} m (D-510).");
        }
        finally
        {
            if (published)
            {
                await RequestAsync(HttpMethod.Delete, $"{root}/content/network-services/{name}", token, null);
            }

            await CleanUpAsync(root, token, database, source);
        }
    }

    /// <summary>
    /// D-562: a scene layer made from a registered point table, asked to be made again on its own (ADR-277), is made again
    /// from a point inserted by SQL. Nothing of this server is told, so the layer's <c>DataChangedAt</c> never moves; only
    /// the table's version can have started the rebuild. The suite's server sweeps every five seconds
    /// (<c>Graticula:SceneRebuildSeconds</c>).
    /// </summary>
    [Fact]
    public async Task A_scene_layer_over_a_registered_table_is_made_again_from_a_point_inserted_by_SQL()
    {
        string root = await RequireServerAsync();
        string token = await AdministratorAsync(root);
        string database = $"zz_regscn_{Guid.NewGuid():N}"[..20];
        string? source = null;
        string? scene = null;

        await ARegisteredLayerLeavesNothingBehindTests.CreateDatabaseAsync(database, withPostgis: true,
            "create table public.masts (id integer primary key, shape geometry(Point, 4326), metres double precision)",
            "insert into public.masts values (1, 'SRID=4326;POINT(32.8541 39.9101)', 30)");

        try
        {
            (source, string layer) = await PublishAsync(root, token, database, "masts", "Point");
            string[] parts = layer.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int at = Array.IndexOf(parts, "FeatureServer");
            string? folder = at == 4 ? parts[2] : null;

            (HttpStatusCode made, string body) = await RequestAsync(HttpMethod.Post, $"{root}/content/scenes", token,
                JsonSerializer.Serialize(new
                {
                    service = parts[at - 1], folder, layer = int.Parse(parts[at + 1], System.Globalization.CultureInfo.InvariantCulture),
                    heightField = "metres", title = $"zz scene {database}",
                }));
            Assert.True(made == HttpStatusCode.Created, $"Making the scene layer answered {(int)made}: {body}");
            JsonElement first = JsonDocument.Parse(body).RootElement;
            scene = first.GetProperty("id").GetString()!;
            Assert.Equal(1, first.GetProperty("features").GetInt32());

            (HttpStatusCode asked, string said) = await RequestAsync(HttpMethod.Put, $"{root}/content/scenes/{scene}/source", token,
                JsonSerializer.Serialize(new { autoRebuild = true }));
            Assert.True(asked == HttpStatusCode.OK, $"Asking for the automatic rebuild answered {(int)asked}: {said}");

            // Another program adds a mast; nothing of this server is told.
            await ExecuteAsync(database, "insert into public.masts values (2, 'SRID=4326;POINT(32.8611 39.9171)', 45)");

            // The statistics of the table's creation may arrive after the first build and make it once more with one
            // point; what is waited for is a build that has the second.
            int features = 0;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            while (features != 2 && clock.Elapsed < TimeSpan.FromSeconds(60))
            {
                await Task.Delay(1000);
                JsonElement now = await GetAsync($"{root}/content/scenes/{scene}/source", token);
                features = now.TryGetProperty("lastAutomatic", out JsonElement last) && last.ValueKind == JsonValueKind.Object
                    && last.GetProperty("made").GetBoolean() && last.GetProperty("features").ValueKind == JsonValueKind.Number
                        ? last.GetProperty("features").GetInt32()
                        : 0;
            }

            Assert.True(features == 2, $"A point inserted by SQL was not in the scene layer after {clock.Elapsed.TotalSeconds:F0} s (D-562).");
        }
        finally
        {
            if (scene is not null)
            {
                await RequestAsync(HttpMethod.Delete, $"{root}/content/documents/{scene}", token, null);
            }

            await CleanUpAsync(root, token, database, source);
        }
    }
}
