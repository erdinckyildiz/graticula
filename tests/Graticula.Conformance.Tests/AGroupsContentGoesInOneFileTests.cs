using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-383: a group's <c>export</c>, <c>importPreview</c> and <c>import</c>, asked as the ArcGIS API for Python asks them. What
/// was exported and then deleted for good comes back with the ids it had.
/// </summary>
[Collection("catalogue walk")]
public sealed class AGroupsContentGoesInOneFileTests : ArcGisClient
{
    private string _root = string.Empty;
    private string _token = string.Empty;
    private string _me = string.Empty;

    private async Task<JsonElement> SendAsync(string path, HttpContent content)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{_root}/sharing/rest{path}") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private Task<JsonElement> PostAsync(string path, params (string Key, string Value)[] fields) =>
        SendAsync(path, new FormUrlEncodedContent([.. fields.Append(("f", "json")).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))]));

    private async Task<JsonElement> FileAsync(string title, string type, string name, byte[] bytes)
    {
        using MultipartFormDataContent form = new()
        {
            { new StringContent("json"), "f" }, { new StringContent(title), "title" }, { new StringContent(type), "type" },
            { new ByteArrayContent(bytes), "file", name },
        };
        return await SendAsync($"/content/users/{_me}/addItem", form);
    }

    private async Task StartAsync()
    {
        _root = await RequireServerAsync();
        _token = await TokenAsync(_root) ?? throw new InvalidOperationException("these tests need an administrator's token");
        _me = (await PostAsync("/community/self")).GetProperty("username").GetString()!;
    }

    private async Task<string> GroupAsync(string title) =>
        (await PostAsync("/community/createGroup", ("title", title), ("access", "private"), ("tags", "zz"))).GetProperty("group").GetProperty("id").GetString()!;

    private async Task<JsonElement> EndedAsync(JsonElement job)
    {
        string path = $"/portals/self/jobs/{job.GetProperty("jobId").GetString()}";

        for (int i = 0; i < 120; i++)
        {
            JsonElement now = await PostAsync(path, ("key", job.GetProperty("key").GetString()!));

            if (now.TryGetProperty("error", out _) || now.GetProperty("status").GetString() is "completed" or "failed")
            {
                return now;
            }

            await Task.Delay(500);
        }

        throw new TimeoutException("the job did not end in a minute");
    }

    private Task<JsonElement> DeleteAsync(string item) => PostAsync($"/content/users/{_me}/items/{item}/delete", ("permanentDelete", "true"));

    [Fact]
    public async Task What_was_exported_and_deleted_comes_back_with_its_ids()
    {
        await StartAsync();
        string tag = $"zz_epk_{Guid.NewGuid():N}"[..16];
        string from = await GroupAsync(tag + " from"), to = await GroupAsync(tag + " to");
        List<string> items = [];
        string? package = null;

        try
        {
            string file = (await FileAsync(tag + " notes", "CSV", "notes.csv", "a,b\n1,2\n"u8.ToArray())).GetProperty("id").GetString()!;
            items.Add(file);
            string map = (await PostAsync(
                $"/content/users/{_me}/addItem", ("title", tag + " map"), ("type", "Web Map"),
                ("text", """{"operationalLayers":[],"baseMap":{"baseMapLayers":[],"title":"None"},"version":"2.31"}"""))).GetProperty("id").GetString()!;
            items.Add(map);

            foreach (string item in items)
            {
                await PostAsync($"/content/users/{_me}/items/{item}/share", ("groups", from), ("everyone", "false"), ("org", "false"));
            }

            JsonElement preview = await PostAsync($"/community/groups/{from}/export", ("previewOnly", "true"));
            Assert.Equal(2, preview.GetProperty("total").GetInt32());

            JsonElement done = await EndedAsync(await PostAsync($"/community/groups/{from}/export", ("async", "true"), ("outputFilename", tag)));
            Assert.True(done.GetProperty("status").GetString() == "completed", done.GetRawText());
            package = done.GetProperty("result").GetProperty("itemId").GetString()!;
            Assert.Equal("Export Package", (await PostAsync($"/content/items/{package}")).GetProperty("type").GetString());

            foreach (string item in items)
            {
                await DeleteAsync(item);
            }

            JsonElement inside = await PostAsync($"/community/groups/{to}/importPreview/{package}");
            Assert.Equal(items.Order(), inside.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetString()!).Order());
            Assert.All(inside.GetProperty("results").EnumerateArray(), r => Assert.False(r.GetProperty("exists").GetBoolean()));

            JsonElement back = await EndedAsync(await PostAsync(
                $"/community/groups/{to}/import", ("itemId", package), ("async", "true"), ("keepPackageItemAfterImport", "true")));
            Assert.True(back.GetProperty("status").GetString() == "completed", back.GetRawText());

            JsonElement here = await PostAsync("/search", ("q", $"group:{to}"), ("num", "10"));
            Assert.Equal(items.Order(), here.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetString()!).Order());
        }
        finally
        {
            foreach (string item in package is null ? items : [.. items, package])
            {
                await DeleteAsync(item);
            }

            await PostAsync($"/community/groups/{from}/delete");
            await PostAsync($"/community/groups/{to}/delete");
        }
    }

    /// <summary>
    /// A package above the document limit is kept as a file (ADR-274), and until 2026-12-31 its data was answered as 200 with
    /// no bytes: the content column a small document has is empty there.
    /// </summary>
    [Fact]
    public async Task A_package_larger_than_a_document_downloads_whole_and_in_parts()
    {
        await StartAsync();
        string tag = $"zz_epk_{Guid.NewGuid():N}"[..16];
        string group = await GroupAsync(tag);
        List<string> items = [];

        try
        {
            for (int i = 0; i < 2; i++)
            {
                byte[] bytes = new byte[40 * 1024 * 1024];
                new Random(i).NextBytes(bytes);
                "%PDF-1.7\n"u8.CopyTo(bytes);
                string item = (await FileAsync($"{tag} {i}", "PDF", $"{tag}{i}.pdf", bytes)).GetProperty("id").GetString()!;
                items.Add(item);
                await PostAsync($"/content/users/{_me}/items/{item}/share", ("groups", group), ("everyone", "false"), ("org", "false"));
            }

            JsonElement done = await EndedAsync(await PostAsync($"/community/groups/{group}/export", ("async", "true"), ("outputFilename", tag)));
            Assert.True(done.GetProperty("status").GetString() == "completed", done.GetRawText());
            string package = done.GetProperty("result").GetProperty("itemId").GetString()!;
            items.Add(package);
            long size = (await PostAsync($"/content/items/{package}")).GetProperty("size").GetInt64();
            Assert.True(size > 64 * 1024 * 1024, $"the package is {size} bytes");

            using HttpRequestMessage whole = new(HttpMethod.Get, $"{_root}/sharing/rest/content/items/{package}/data");
            whole.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            using HttpResponseMessage answer = await Http.SendAsync(whole);
            byte[] all = await answer.Content.ReadAsByteArrayAsync();
            Assert.Equal(size, all.LongLength);
            Assert.Equal("attachment", answer.Content.Headers.ContentDisposition?.DispositionType);

            using HttpRequestMessage part = new(HttpMethod.Get, whole.RequestUri);
            part.Headers.Authorization = whole.Headers.Authorization;
            part.Headers.Range = new RangeHeaderValue(size - 100, null);
            using HttpResponseMessage tail = await Http.SendAsync(part);
            Assert.Equal(System.Net.HttpStatusCode.PartialContent, tail.StatusCode);
            Assert.Equal(all[^100..], await tail.Content.ReadAsByteArrayAsync());

            // The other half of the journey: the same package, sent to addItem in one request.
            JsonElement again = await FileAsync($"{tag} again", "Export Package", $"{tag}again.epk", all);
            Assert.True(again.TryGetProperty("id", out JsonElement added), again.GetRawText());
            items.Add(added.GetString()!);
            Assert.Equal(size, (await PostAsync($"/content/items/{added.GetString()}")).GetProperty("size").GetInt64());

            // A file that is no package keeps the ordinary limit.
            JsonElement refused = await FileAsync($"{tag} pdf", "PDF", $"{tag}big.pdf", all);
            Assert.Equal(413, refused.GetProperty("error").GetProperty("code").GetInt32());
        }
        finally
        {
            foreach (string item in items)
            {
                await DeleteAsync(item);
            }

            await PostAsync($"/community/groups/{group}/delete");
        }
    }

    [Fact]
    public async Task A_file_that_is_no_package_is_refused_and_so_is_an_answer_that_cannot_be_the_file()
    {
        await StartAsync();
        string group = await GroupAsync($"zz_epk_{Guid.NewGuid():N}"[..16]);

        try
        {
            JsonElement junk = await FileAsync("zz junk", "Export Package", "junk.epk", Encoding.ASCII.GetBytes("PK not a zip"));
            Assert.True(junk.TryGetProperty("error", out _), junk.GetRawText());

            // ArcGIS's rule: without async=true the answer is the package itself, which JSON cannot be.
            JsonElement json = await PostAsync($"/community/groups/{group}/export", ("async", "false"));
            Assert.Equal(400, json.GetProperty("error").GetProperty("code").GetInt32());

            using HttpResponseMessage stranger = await Http.PostAsync(
                $"{_root}/sharing/rest/community/groups/{group}/export", new FormUrlEncodedContent([new("f", "json"), new("previewOnly", "true")]));
            Assert.Contains("\"error\"", await stranger.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await PostAsync($"/community/groups/{group}/delete");
        }
    }
}
