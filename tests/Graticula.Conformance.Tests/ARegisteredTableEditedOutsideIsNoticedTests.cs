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
/// D-526 and D-510: what this server builds in memory from a registered PostGIS table — a locator's index, a network's
/// graph — notices the table edited outside the server, by plain SQL, within seconds rather than at its hour's age limit
/// or a press of Rebuild.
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
}
