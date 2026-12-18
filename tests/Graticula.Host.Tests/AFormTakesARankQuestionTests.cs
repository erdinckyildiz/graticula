using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Host.Forms;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-362 §5.15, 2026-12-18: the <c>rank</c> question — Survey123's Ranking, ODK's <c>odk:rank</c> — refused until today,
/// is accepted. It takes a list from the choices sheet as a select does, and its answer is every name of the list in the
/// order given, joined by commas as a <c>select_multiple</c>'s are, in a text field long enough to hold them all. What
/// would make an order that cannot be stored or told apart is refused in words.
/// </summary>
public sealed class AFormTakesARankQuestionTests
{
    private static readonly string[] Header =
        ["type", "name", "label", "default", "choice_filter", "appearance", "bind::esri:fieldType", "bind::esri:fieldLength", "bind::type"];

    private static readonly string[][] Colours =
        [["renk", "kirmizi", "Kırmızı", "sicak"], ["renk", "mavi", "Mavi", "soguk"], ["renk", "yesil", "Yeşil", "soguk"]];

    private static FormModel Model(IEnumerable<string[]> survey, IEnumerable<string[]>? choices = null, string[][]? settings = null) =>
        new([
            new ModelSheet("survey", Header, survey.Select(r => (IReadOnlyList<string>)r).ToList()),
            new ModelSheet("choices", ["list_name", "name", "label", "ton"], (choices ?? Colours).Select(r => (IReadOnlyList<string>)r).ToList()),
            .. settings is null ? Array.Empty<ModelSheet>() : [new ModelSheet("settings", settings[0], settings.Skip(1).Select(r => (IReadOnlyList<string>)r).ToList())],
        ]);

    private static FormCheck Checked(params string[][] survey) => FormDefinition.Check(Model(survey));

    private static string[] Row(string type = "rank renk", string name = "sira", string fallback = "", string filter = "", string appearance = "",
        string fieldType = "", string fieldLength = "", string bindType = "") =>
        [type, name, "Renkleri sıralayın", fallback, filter, appearance, fieldType, fieldLength, bindType];

    private static FormDefinition Accepted(FormCheck check)
    {
        Assert.True(check.Accepted, string.Join("; ", check.Refusals.Select(r => $"{r.Sheet} {r.Row} {r.Column}: {r.Message}")));
        return check.Definition!;
    }

    private static void RefusedAt(FormCheck check, string sheet, int row, string column, string words)
    {
        Assert.False(check.Accepted);
        Assert.Contains(check.Refusals, r => r.Sheet == sheet && r.Row == row && string.Equals(r.Column, column, StringComparison.OrdinalIgnoreCase)
            && r.Message.Contains(words, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_rank_is_accepted_with_its_list_and_is_no_longer_on_the_refused_list()
    {
        FormQuestion q = Assert.Single(Accepted(Checked(Row())).Root.Questions);

        Assert.Equal(("rank", "renk"), (q.Type, q.Argument));
        Assert.DoesNotContain("rank", FormCatalog.RefusedTypes.Keys);
        Assert.Contains("rank", (IReadOnlySet<string>)FormCatalog.ListTypes);
    }

    [Theory]
    [InlineData("rank yok_boyle", "not on the choices sheet")]
    [InlineData("rank", "needs a choice list name")]
    [InlineData("rank renk or_other", "'or_other' is refused on a rank")]
    [InlineData("rank renk baska", "more than one word")]
    public void A_rank_needs_a_list_that_exists_and_takes_no_other(string type, string words)
    {
        RefusedAt(Checked(Row(type: type)), "survey", 2, "type", words);
    }

    [Fact]
    public void A_rank_is_a_text_field_long_enough_for_every_name_joined_and_has_no_domain()
    {
        PlannedField plain = Assert.Single(Assert.Single(FormLayerPlan.For(Accepted(Checked(Row())), "Siralar").Layers).Fields);
        Assert.Equal(Graticula.Features.FieldType.Text, plain.Type);
        Assert.Equal(FormLayerPlan.DefaultTextLength, plain.Length);
        Assert.Null(plain.Domain);

        // Forty names of twelve letters joined by commas are 519 characters: more than the default, so the field is longer.
        string[][] many = [.. Enumerable.Range(0, 40).Select(i => new[] { "renk", $"secenek_{i:D4}", $"Seçenek {i}", "" })];
        FormCheck big = FormDefinition.Check(Model([Row()], many));
        PlannedField wide = Assert.Single(Assert.Single(FormLayerPlan.For(Accepted(big), "Siralar").Layers).Fields);
        Assert.Equal(40 * 12 + 39, wide.Length);
        Assert.Equal(40 * 12 + 39, FormDefinition.RankLength(big.Definition!.ChoiceLists["renk"]));

        PlannedField sized = Assert.Single(Assert.Single(FormLayerPlan.For(Accepted(Checked(Row(fieldLength: "64"))), "Siralar").Layers).Fields);
        Assert.Equal(64, sized.Length);
        // "kirmizi,mavi,yesil" is 18 characters.
        RefusedAt(Checked(Row(fieldLength: "17")), "survey", 2, "bind::esri:fieldLength", "18 characters");
    }

    [Fact]
    public void A_rank_is_stored_as_text_or_not_at_all()
    {
        Accepted(Checked(Row(fieldType: "esriFieldTypeString")));
        Accepted(Checked(Row(fieldType: "null"), ["text", "ad", "Ad", "", "", "", "", "", ""]));
        RefusedAt(Checked(Row(fieldType: "esriFieldTypeInteger")), "survey", 2, "bind::esri:fieldType", "stored as text");

        FormCheck pyxform = Checked(Row(bindType: "odk:rank"));
        Accepted(pyxform);
        Assert.Contains(pyxform.Notices, n => n.Column == "bind::type" && n.Message.Contains("changes nothing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_default_is_an_order_of_the_lists_names()
    {
        FormQuestion q = Assert.Single(Accepted(Checked(Row(fallback: "yesil,kirmizi,mavi"))).Root.Questions);
        Assert.Equal("yesil,kirmizi,mavi", q.Default);

        // A default may name the first few; the rest follow in the list's order, on the client.
        Accepted(Checked(Row(fallback: "mavi")));
        RefusedAt(Checked(Row(fallback: "mor,mavi")), "survey", 2, "default", "'mor', which is not a choice");
        RefusedAt(Checked(Row(fallback: "mavi,mavi")), "survey", 2, "default", "names 'mavi' twice");
    }

    [Fact]
    public void A_choice_filter_is_accepted_and_search_is_refused()
    {
        Accepted(Checked(["select_one renk", "ton_sec", "Ton", "", "", "", "", "", ""], Row(filter: "ton = ${ton_sec}")));
        RefusedAt(Checked(Row(appearance: "search('renkler')")), "survey", 2, "appearance", "rank orders the choices of its own list");
    }

    [Fact]
    public void Two_choices_of_one_name_in_a_ranked_list_are_refused_whatever_the_settings_say()
    {
        string[][] twice = [["renk", "kirmizi", "Kırmızı", ""], ["renk", "mavi", "Mavi", ""], ["renk", "kirmizi", "Kızıl", ""]];
        RefusedAt(FormDefinition.Check(Model([Row()], twice)), "choices", 4, "name", "an order cannot tell two choices of one name apart");
        RefusedAt(FormDefinition.Check(Model([Row()], twice, [["allow_choice_duplicates"], ["yes"]])), "choices", 4, "name", "whatever allow_choice_duplicates says");
    }

    [Fact]
    public void A_name_with_a_comma_or_a_space_in_a_ranked_list_is_refused()
    {
        string[][] comma = [["renk", "kirmizi", "Kırmızı", ""], ["renk", "mavi,acik", "Açık mavi", ""]];
        RefusedAt(FormDefinition.Check(Model([Row()], comma)), "choices", 3, "name", "holds no comma or space");
    }

    [Fact]
    public void The_client_is_sent_the_rank_with_its_list_and_its_default()
    {
        JsonObject client = FormCompiled.Json(Accepted(Checked(Row(fallback: "mavi,yesil,kirmizi", filter: "ton != ''"))));
        JsonObject q = (JsonObject)client["root"]!["body"]!.AsArray()[0]!;

        Assert.Equal("rank", (string?)q["type"]);
        Assert.Equal("renk", (string?)q["list"]);
        Assert.Null(q["file"]);
        Assert.Equal("mavi,yesil,kirmizi", (string?)q["default"]);
        Assert.Equal("ton != ''", (string?)q["choiceFilter"]);
        Assert.Equal(["kirmizi", "mavi", "yesil"], client["choices"]!["renk"]!.AsArray().Select(c => (string?)c!["name"]));
    }

    [Fact]
    public void A_rank_round_trips_through_its_workbook_and_is_read_the_same()
    {
        FormModel model = Model([Row(fallback: "yesil,mavi,kirmizi")]);
        using MemoryStream written = new();
        model.WriteWorkbook(written);
        written.Position = 0;

        FormQuestion q = Assert.Single(Accepted(FormDefinition.Check(FormModel.ReadWorkbook(written))).Root.Questions);
        Assert.Equal(("rank", "renk", "yesil,mavi,kirmizi"), (q.Type, q.Argument, q.Default));
    }
}
