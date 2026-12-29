using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using Graticula.Catalog;
using Graticula.Host.OrientedImagery;
using Graticula.Providers.DuckDb;
using Graticula.Render.Skia;
using SkiaSharp;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-374: what a layer may say of its images, where an image's path leads, and how a store is asked.</summary>
public sealed class AnOrientedImageryLayerBringsItsImagesTests
{
    private static JsonObject? Read(string json, out string? refusal) =>
        OrientedImageryProperties.Read(JsonNode.Parse(json), f => f is "line" or "frame", out refusal);

    [Fact]
    public void Properties_the_specification_has_are_kept_as_they_were_written()
    {
        const string sent = """
            {"orientedImageryType":"360","cameraHeading":-999,"farDistance":50.5,"imagePathPrefix":"https://x/","timeIntervalUnit":"Months",
             "sequenceOrderFields":[{"field":"line","order":"asc"},{"field":"frame","order":"desc"}],"elevationSource":{"constantElevation":120},"cameraPitch":null}
            """;
        JsonObject? kept = Read(sent, out string? refusal);
        Assert.Null(refusal);
        Assert.Equal(-999, (double)kept!["cameraHeading"]!);
        Assert.False(kept.ContainsKey("cameraPitch"));
        Assert.Equal(7, kept.Count);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"orientedImageryType":"Panorama"}""")]
    [InlineData("""{"cameraPitch":181}""")]
    [InlineData("""{"cameraPitch":"90"}""")]
    [InlineData("""{"nearDistance":10,"farDistance":10}""")]
    [InlineData("""{"referenceIDField":"nobody"}""")]
    [InlineData("""{"sequenceOrderFields":[{"field":"line","order":"up"}]}""")]
    [InlineData("""{"elevationSource":{"url":"http://x/ImageServer"}}""")]
    [InlineData("""{"madeUp":1}""")]
    public void A_property_that_says_nothing_sensible_is_refused_with_a_reason(string sent)
    {
        Assert.Null(Read(sent, out string? refusal));
        Assert.EndsWith(".", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"ImagePath":"a.jpg"}""", """{"imagePathPrefix":"2026/","imagePathSuffix":"?v=1"}""", "image", "2026/a.jpg?v=1")]
    [InlineData("""{"image_path":" b.jpg "}""", "{}", "image", "b.jpg")]
    [InlineData("""{"IMAGEPATH":"https://x/c.jpg"}""", """{"imagePathPrefix":"2026/"}""", "image", "https://x/c.jpg")]
    [InlineData("""{"imagepath":"c.jpg"}""", "{}", "depth", null)]
    [InlineData("""{"imagepath":"c.jpg","depth_image":"c.tif"}""", """{"depthImagePathPrefix":"d/"}""", "depth", "d/c.tif")]
    [InlineData("""{"imagepath":"v.mp4"}""", """{"videoPathPrefix":"v/"}""", "video", "v/v.mp4")]
    [InlineData("""{"imagepath":""}""", "{}", "image", null)]
    public void An_images_path_is_the_features_with_the_layers_prefix_and_suffix(string attributes, string properties, string what, string? expected) =>
        Assert.Equal(expected, OrientedImageryEndpoints.PathOf((JsonObject)JsonNode.Parse(attributes)!, (JsonObject)JsonNode.Parse(properties)!, what));

    [Theory]
    [InlineData("../secret.jpg")]
    [InlineData("a/../../secret.jpg")]
    [InlineData("..\\secret.jpg")]
    [InlineData("C:\\secret.jpg")]
    [InlineData("a/./../..//b.jpg")]
    public void A_path_does_not_leave_its_store(string path) =>
        Assert.Throws<ImageUnavailableException>(() => ImageStores.Inside(path));

    [Fact]
    public void A_path_inside_its_store_is_followed() => Assert.Equal("a/b c.jpg", ImageStores.Inside("/a/b c.jpg").Replace('\\', '/'));

    [Fact]
    public void A_store_is_asked_with_the_signature_amazons_own_client_writes()
    {
        // The signature is botocore's for the same request, key and moment, with an unsigned payload.
        RemoteGeoParquet store = new("s3://photos/2026/", "eu-central-1", null, "AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY");
        using HttpRequestMessage request = new(HttpMethod.Get, S3Address.Of(store, "street one/a+b.jpg"));
        Assert.Equal("https://photos.s3.eu-central-1.amazonaws.com/2026/street%20one/a%2Bb.jpg", request.RequestUri!.AbsoluteUri);
        S3Address.Sign(request, store, new DateTimeOffset(2026, 12, 28, 1, 2, 3, TimeSpan.Zero));
        Assert.EndsWith("Signature=b4bbb8da837cad9126ca657fb99bd5be64af5ac10595aaba4ba06e051024f432", request.Headers.GetValues("Authorization").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_picture_is_made_small_the_way_up_its_camera_was_held()
    {
        using SKBitmap made = new(400, 200);
        made.Erase(SKColors.Red);
        using SKData jpeg = SKImage.FromBitmap(made).Encode(SKEncodedImageFormat.Jpeg, 90);
        byte[] plain = jpeg.ToArray();

        // An EXIF block that says the camera was turned a quarter: orientation 6.
        byte[] exif = [0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
        byte[] turned = [.. plain[..2], .. exif, .. plain[2..]];

        SkiaPictureShrinker shrinker = new();
        using SKBitmap one = SKBitmap.Decode(shrinker.Shrink(plain, 100)), two = SKBitmap.Decode(shrinker.Shrink(turned, 100));
        Assert.Equal((100, 50), (one.Width, one.Height));
        Assert.Equal((50, 100), (two.Width, two.Height));
        Assert.True(two.GetPixel(25, 90) is { Red: > 200, Green: < 60 });
        Assert.Null(shrinker.Shrink("not a picture"u8.ToArray(), 100));
    }

    [Fact]
    public void A_pictures_address_opens_one_layer_for_a_day_at_most_and_says_for_whom()
    {
        string key = Convert.ToBase64String(new byte[32]);
        const string layer = "/rest/services/hosted/street/FeatureServer/0";
        DateTimeOffset now = new(2026, 12, 30, 13, 0, 0, TimeSpan.Zero);
        string ticket = ImageTickets.Make(key, layer, "Ayşe", now);

        Assert.Matches(@"^[A-Za-z0-9_-]{27,}\z", ticket);
        Assert.Equal(ticket, ImageTickets.Make(key, layer, "Ayşe", now.AddHours(10)));
        Assert.True(ImageTickets.TryRead(key, layer, ticket, now.AddHours(22), out string name));
        Assert.Equal("Ayşe", name);
        Assert.True(ImageTickets.TryRead(key, layer.ToLowerInvariant(), ticket, now, out _));
        Assert.True(ImageTickets.TryRead(key, layer, ImageTickets.Make(key, layer, null, now), now, out string nobody));
        Assert.Equal(string.Empty, nobody);

        Assert.False(ImageTickets.TryRead(key, layer, ticket, now.AddHours(24), out _));
        Assert.False(ImageTickets.TryRead(key, "/rest/services/hosted/street/FeatureServer/1", ticket, now, out _));
        Assert.False(ImageTickets.TryRead(Convert.ToBase64String([.. new byte[31], 1]), layer, ticket, now, out _));
        Assert.False(ImageTickets.TryRead(key, layer, string.Empty, now, out _));
        Assert.False(ImageTickets.TryRead(key, layer, "not/a ticket", now, out _));

        for (int i = 0; i < ticket.Length; i++)
        {
            string changed = ticket[..i] + (ticket[i] == 'A' ? 'Q' : 'A') + ticket[(i + 1)..];
            Assert.False(ImageTickets.TryRead(key, layer, changed, now, out _), changed);
        }
    }

    [Fact]
    public void A_layers_document_has_every_property_and_says_which_the_layer_did_not_give()
    {
        JsonObject properties = (JsonObject)JsonNode.Parse("""{"orientedImageryType":"360","farDistance":80,"cameraHeight":2.5}""")!;
        IReadOnlyList<string> filled = OrientedImageryProperties.Complete(properties);
        Assert.Equal(2.5, (double)properties["cameraHeight"]!);
        Assert.Equal("360", properties["horizontalFieldOfView"]!.ToJsonString());
        Assert.Equal("160", properties["maximumDistance"]!.ToJsonString());
        Assert.DoesNotContain("cameraHeight", filled);
        Assert.Contains("imagePathPrefix", filled);
        Assert.Equal(filled.Count, filled.Distinct().Count());

        JsonObject info = new() { ["orientedImageryProperties"] = properties.DeepClone(), ["assumed"] = new JsonArray([.. filled.Select(f => (JsonNode)f)]) };
        Assert.Equal("""{"orientedImageryType":"360","farDistance":80,"cameraHeight":2.5}""", OrientedImageryProperties.Said(info)!.ToJsonString());
        info["orientedImageryProperties"]!["imageRotation"] = 90;
        Assert.Equal(90, (int)OrientedImageryProperties.Said(info)!["imageRotation"]!);
        Assert.Null(OrientedImageryProperties.Said(null));
        Assert.Empty(OrientedImageryProperties.Complete(properties));

        // What our document said can be sent back whole, and does not keep an address that stops working.
        properties["imagePathPrefix"] = "https://gis.example/rest/services/hosted/street/FeatureServer/0/images/" + ImageTickets.Make(Convert.ToBase64String(new byte[32]), "x", "ci", DateTimeOffset.UnixEpoch) + "/";
        properties["videoPathPrefix"] = "https://photos.example/street/";
        JsonObject? kept = Read(properties.ToJsonString(), out string? refusal);
        Assert.Null(refusal);
        Assert.False(kept!.ContainsKey("imagePathPrefix"));
        Assert.False(kept.ContainsKey("demPathPrefix"));
        Assert.Equal("https://photos.example/street/", (string?)kept["videoPathPrefix"]);
    }
}
