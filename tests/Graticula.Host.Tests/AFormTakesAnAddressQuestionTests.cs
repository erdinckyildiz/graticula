using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Forms;
using Graticula.Host.Geocoding;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Authorization = Graticula.Platform.Identity.Authorization;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-362 §5.16 and §5.17, 2026-12-18: Survey123's Address — a <c>text</c> question with the <c>geocode</c> appearance,
/// refused until today — is accepted on text alone, may name its locator with <c>geocode=</c>, and is sent the address of
/// the locator the person filling it in may use, or none; and the pair the designer writes for a Location list — a
/// <c>select_one</c> searching a layer and a hidden location question that reads the chosen feature's geometry — passes
/// the check as it is written.
/// </summary>
public sealed class AFormTakesAnAddressQuestionTests
{
    private const string LocatorId = "0123456789abcdef0123456789abcdef";
    private const string Layer = "/rest/services/hosted/Places/FeatureServer/0";

    private static readonly string[] Header =
        ["type", "name", "label", "appearance", "bind::esri:parameters", "body::esri:inputMask", "calculation"];

    private static FormModel Model(IEnumerable<string[]> survey, IEnumerable<string[]>? choices = null) =>
        new([
            new ModelSheet("survey", Header, survey.Select(r => (IReadOnlyList<string>)r).ToList()),
            new ModelSheet("choices", ["list_name", "name", "label"], (choices ?? [["renk", "a", "A"]]).Select(r => (IReadOnlyList<string>)r).ToList()),
        ]);

    private static FormCheck Checked(params string[][] survey) => FormDefinition.Check(Model(survey));

    private static string[] Row(string type = "text", string name = "adres", string appearance = "geocode", string parameters = "",
        string mask = "", string calculation = "") =>
        [type, name, "Adres", appearance, parameters, mask, calculation];

    private static FormDefinition Accepted(FormCheck check)
    {
        Assert.True(check.Accepted, string.Join("; ", check.Refusals.Select(r => $"{r.Sheet} {r.Row} {r.Column}: {r.Message}")));
        return check.Definition!;
    }

    private static void RefusedAt(FormCheck check, int row, string column, string words)
    {
        Assert.False(check.Accepted);
        Assert.Contains(check.Refusals, r => r.Sheet == "survey" && r.Row == row && string.Equals(r.Column, column, StringComparison.OrdinalIgnoreCase)
            && r.Message.Contains(words, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------------------- Address

    [Fact]
    public void Geocode_on_a_text_question_is_accepted_and_is_no_longer_refused()
    {
        FormQuestion q = Assert.Single(Accepted(Checked(Row())).Root.Questions);

        Assert.True(q.Geocodes);
        Assert.Null(q.Locator);
        Assert.DoesNotContain("geocode", FormCatalog.RefusedAppearances.Keys);
        Assert.Equal(["text"], FormCatalog.SupportedAppearances["geocode"]);
    }

    [Theory]
    [InlineData("integer")]
    [InlineData("date")]
    [InlineData("barcode")]
    [InlineData("select_one renk")]
    public void Geocode_on_any_other_type_is_refused_with_the_type_it_applies_to(string type) =>
        RefusedAt(Checked(Row(type: type)), 2, "appearance", "applies to text");

    [Fact]
    public void Geocode_names_its_locator_by_item_id_in_the_parameters()
    {
        FormQuestion q = Assert.Single(Accepted(Checked(Row(parameters: $"geocode={LocatorId.ToUpperInvariant()}"))).Root.Questions);

        Assert.Equal(LocatorId, q.Locator);
    }

    [Theory]
    [InlineData("text", "geocode", "geocode=not-an-id", "is not one")]
    [InlineData("text", "", "geocode=" + LocatorId, "belongs on a text question with the appearance 'geocode'")]
    [InlineData("text", "geocode", "unknown=1", "an address question takes geocode=")]
    public void A_locator_that_is_not_an_id_or_not_on_an_address_question_is_refused(string type, string appearance, string parameters, string words) =>
        RefusedAt(Checked(Row(type: type, appearance: appearance, parameters: parameters)), 2, "bind::esri:parameters", words);

    [Fact]
    public void An_address_is_one_line_with_no_mask()
    {
        RefusedAt(Checked(Row(appearance: "geocode multiline")), 2, "appearance", "two different boxes");
        RefusedAt(Checked(Row(mask: "999")), 2, "body::esri:inputMask", "input mask");
    }

    [Fact]
    public void The_client_is_sent_the_locator_each_address_question_may_use_and_nothing_for_any_other()
    {
        FormDefinition form = Accepted(Checked(
            Row(name: "varsayilan"),
            Row(name: "adlandirilmis", parameters: $"geocode={LocatorId}"),
            Row(name: "yok", parameters: "geocode=ffffffffffffffffffffffffffffffff"),
            Row(name: "duz", appearance: "")));
        Dictionary<string, string?> geocoders = new(StringComparer.Ordinal)
        {
            [string.Empty] = GeocoderSettings.Path,
            [LocatorId] = $"/rest/services/locators/{LocatorId}/GeocodeServer",
            ["ffffffffffffffffffffffffffffffff"] = null,
        };

        JsonArray body = (JsonArray)FormCompiled.Json(form, geocoders)["root"]!["body"]!;

        Assert.Equal(GeocoderSettings.Path, (string?)body[0]!["geocoder"]);
        Assert.Equal($"/rest/services/locators/{LocatorId}/GeocodeServer", (string?)body[1]!["geocoder"]);
        Assert.Null(body[2]!["geocoder"]);
        Assert.Null(body[3]!["geocoder"]);

        // Without the request's answer — the designer's /check before this change, any caller of the old signature — none.
        Assert.Null(((JsonArray)FormCompiled.Json(form)["root"]!["body"]!)[0]!["geocoder"]);
    }

    [Fact]
    public async Task The_default_is_the_first_locator_of_the_portal_the_person_may_use_and_none_gives_a_notice_not_a_refusal()
    {
        FormCheck check = Checked(Row());
        Accepted(check);

        // No geocoder configured and no locator order: no locator, so the form is accepted and told the question is plain text.
        DefaultHttpContext bare = Context(photon: null);
        Assert.Null((await FormEndpoints.GeocodersAsync(bare, check.Definition!, CancellationToken.None))[string.Empty]);
        FormIssue notice = Assert.Single(await FormEndpoints.NoticesAsync(bare, check, CancellationToken.None));
        Assert.Equal(("survey", 2, "appearance"), (notice.Sheet, notice.Row, notice.Column));
        Assert.Contains("plain text", notice.Message, StringComparison.Ordinal);

        // The operator's Photon service, shared with everyone: that is the default, under the server's path base.
        DefaultHttpContext served = Context(photon: new GeocoderSettings(new Uri("http://photon.test/"), TimeSpan.FromSeconds(5),
            SharingScope.Public, new HashSet<string> { "tr" }));
        served.Request.PathBase = "/gis";
        Assert.Equal("/gis" + GeocoderSettings.Path, (await FormEndpoints.GeocodersAsync(served, check.Definition!, CancellationToken.None))[string.Empty]);
        Assert.Empty(await FormEndpoints.NoticesAsync(served, check, CancellationToken.None));
    }

    [Fact]
    public void An_address_question_round_trips_through_its_workbook()
    {
        FormModel model = Model([Row(parameters: $"geocode={LocatorId}")]);
        using MemoryStream written = new();
        model.WriteWorkbook(written);
        written.Position = 0;

        FormQuestion q = Assert.Single(Accepted(FormDefinition.Check(FormModel.ReadWorkbook(written))).Root.Questions);
        Assert.Equal((true, LocatorId), (q.Geocodes, q.Locator));
    }

    private static DefaultHttpContext Context(GeocoderSettings? photon)
    {
        ServiceCollection services = new();
        services.AddSingleton<IServerSettingStore>(new NoSettings());

        if (photon is not null)
        {
            services.AddSingleton(photon);
        }

        DefaultHttpContext context = new() { RequestServices = services.BuildServiceProvider() };
        context.Features.Set(new RequestPrincipal(Principal.Anonymous, null, Authorization.Nothing));
        return context;
    }

    private sealed class NoSettings : IServerSettingStore
    {
        public Task<StoredSetting?> ReadAsync(string name, CancellationToken cancellationToken) => Task.FromResult<StoredSetting?>(null);

        public Task<StoredSetting?> WriteAsync(string name, string? value, Guid? changedBy, CancellationToken cancellationToken) =>
            Task.FromResult<StoredSetting?>(null);
    }

    // ------------------------------------------------------------------------------------------------- Location list

    /// <summary>The two rows the designer's Location list writes (ADR-362 §5.17), for a location question of the given type.</summary>
    private static FormModel LocationList(string location, string where) =>
        Model(
            [
                ["select_one yer_list", "yer", "Yer", $"autocomplete search(\"yer_list?url={Layer}&orderByFields=AD\")", "", "", ""],
                [location, "yer_konum", "Konum", "hidden", "", "", $"pulldata(\"@layer\", \"getValue\", \"geometry\", \"{Layer}\", {where})"],
            ],
            [["yer_list", "AD", "AD"]]);

    [Theory]
    [InlineData("geopoint", "concat(\"AD = '\", ${yer}, \"'\")")]
    [InlineData("geotrace", "concat(\"AD = '\", ${yer}, \"'\")")]
    [InlineData("geoshape", "concat(\"KOD = \", ${yer})")]
    public void The_pair_a_location_list_writes_is_accepted_and_queries_its_layer_twice(string location, string where)
    {
        FormDefinition form = Accepted(FormDefinition.Check(LocationList(location, where)));

        Assert.Equal(Layer, form.Root.Questions[0].Search!.Url);
        Assert.Equal(["hidden"], form.Root.Questions[1].Appearance);
        Assert.Equal(2, form.QueriedLayers.Count);
        PlannedLayer layer = FormLayerPlan.For(form, "Yerler").Layers.Single();
        Assert.Equal("yer_konum", layer.LocationQuestion);
        Assert.Equal(location switch { "geopoint" => "Point", "geotrace" => "LineString", _ => "Polygon" }, layer.GeometryType);
    }
}
