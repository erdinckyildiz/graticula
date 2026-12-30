using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// A site's feeds — ADR-386 §5.6. A harvester reads them unattended, so what they say of a dataset is held here.
/// </summary>
public sealed class SiteFeedsTests
{
    private static readonly SiteFeeds.Site Site = new("Open data", "https://gis.example.com/sites/open", string.Empty, "City of Example");

    private static SiteFeeds.Entry Parks(string? description = "<p>Every <b>park</b> &amp; garden.</p>", string access = "public") => new(
        new JsonObject
        {
            ["id"] = "0123456789abcdef0123456789abcdef", ["title"] = "Parks", ["type"] = "Feature Service", ["owner"] = "ayse", ["access"] = access,
            ["description"] = description, ["snippet"] = "Parks of the city", ["tags"] = new JsonArray("green", "city"),
            ["created"] = 1_700_000_000_000L, ["modified"] = 1_700_000_100_000L,
            ["url"] = "https://gis.example.com/rest/services/Parks/FeatureServer",
            ["extent"] = new JsonArray(new JsonArray(32.5, 39.8), new JsonArray(33.0, 40.1)),
        },
        "https://gis.example.com/sites/open/content/0123456789abcdef0123456789abcdef",
        [new("Parks", "https://gis.example.com/rest/services/Parks/FeatureServer/0")],
        null);

    [Fact]
    public void A_dataset_of_the_American_profile_has_what_its_schema_requires()
    {
        JsonObject set = SiteFeeds.DcatUs(Site, [Parks()], null)["dataset"]![0]!.AsObject();

        foreach (string required in new[] { "title", "description", "keyword", "modified", "publisher", "contactPoint", "identifier", "accessLevel" })
        {
            Assert.True(set[required] is not null, required);
        }

        Assert.Equal("Every park & garden.", set["description"]!.ToString());
        Assert.Equal("2023-11-14T22:13:20.000Z", set["issued"]!.ToString());
        Assert.Equal("32.5,39.8,33,40.1", set["spatial"]!.ToString());
        Assert.Equal(
            "https://gis.example.com/rest/services/Parks/FeatureServer/0/query?where=1%3D1&outFields=*&f=geojson",
            set["distribution"]!.AsArray().Select(way => way!["downloadURL"]?.ToString()).Single(url => url is not null));
    }

    [Fact]
    public void An_item_that_is_not_public_is_not_said_to_be()
    {
        Assert.Equal("public", SiteFeeds.DcatUs(Site, [Parks()], null)["dataset"]![0]!["accessLevel"]!.ToString());
        Assert.Equal("non-public", SiteFeeds.DcatUs(Site, [Parks(access: "org")], null)["dataset"]![0]!["accessLevel"]!.ToString());
    }

    [Fact]
    public void An_item_without_a_description_is_described_by_its_summary()
    {
        Assert.Equal("Parks of the city", SiteFeeds.DcatUs(Site, [Parks(null)], null)["dataset"]![0]!["description"]!.ToString());
        Assert.Equal("Parks of the city", SiteFeeds.DcatAp(Site, [Parks(null)], null)["dcat:dataset"]![0]!["dct:description"]!.ToString());
    }

    [Fact]
    public void What_the_owner_wrote_stands_and_which_dataset_it_is_does_not_change()
    {
        JsonNode template = JsonNode.Parse("""
            { "title": "{{name}} of {{source}}", "language": ["en"], "license": "{{licenseInfo}}", "theme": "{{categories || Environment}}", "identifier": "mine", "distribution": [] }
            """)!;
        JsonObject set = SiteFeeds.DcatUs(Site, [Parks()], template)["dataset"]![0]!.AsObject();

        Assert.Equal("Parks of City of Example", set["title"]!.ToString());
        Assert.Equal("Environment", set["theme"]!.ToString());
        Assert.Equal("en", set["language"]![0]!.ToString());
        Assert.False(set.ContainsKey("license"), "a value the item does not have is left out, not written empty");
        Assert.EndsWith("/content/0123456789abcdef0123456789abcdef", set["identifier"]!.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(set["distribution"]!.AsArray());
    }

    [Fact]
    public void The_news_feed_is_XML_whatever_a_title_holds()
    {
        SiteFeeds.Entry odd = Parks();
        odd.Item["title"] = "Parks <&> \u0002\"";
        XElement read = XDocument.Parse(SiteFeeds.Rss(Site, [odd])).Root!.Element("channel")!.Element("item")!;

        Assert.Equal("Parks <&> \"", read.Element("title")!.Value);
        Assert.Equal("Tue, 14 Nov 2023 22:13:20 GMT", read.Element("pubDate")!.Value);
        Assert.Equal(["green", "city"], read.Elements("category").Select(one => one.Value));
    }

    [Theory]
    [InlineData("""{ "catalog": { "groups": ["aa", "bb", "aa"] } }""", "aa,bb")]
    [InlineData("""{ "catalog": { "groups": ["old"] }, "catalogV2": { "scopes": { "item": { "filters": [{ "predicates": [{ "group": { "any": ["cc", "dd"] } }] }] } } } }""", "cc,dd")]
    [InlineData("""{ "catalogV2": { "scopes": { "item": { "filters": [{ "predicates": [{ "group": "ee" }] }] } } } }""", "ee")]
    [InlineData("""{ "catalog": { "groups": ["ok", "x\" OR owner:admin", 5] } }""", "ok")]
    [InlineData("""{ "catalog": "none" }""", "")]
    public void The_groups_of_a_site_are_those_its_document_names(string document, string expected)
    {
        IReadOnlyList<string> groups = SiteFeeds.Groups(SiteFeeds.Read(Encoding.UTF8.GetBytes(document))!);

        Assert.Equal(expected, string.Join(',', groups));
    }

    [Fact]
    public void A_document_that_is_not_JSON_has_no_feed() => Assert.Null(SiteFeeds.Read(Encoding.UTF8.GetBytes("<html>")));
}
