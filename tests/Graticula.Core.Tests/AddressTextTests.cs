using System.Linq;
using Graticula.Geocoding.Locators;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>ADR-326 §5.4: the normaliser a point-address locator compares through.</summary>
public sealed class AddressTextTests
{
    [Theory]
    [InlineData("ISPARTA")]
    [InlineData("Isparta")]
    [InlineData("İSPARTA")]
    [InlineData("ısparta")]
    [InlineData("isparta")]
    [InlineData("İSPARTA")]
    public void Every_Turkish_i_folds_to_the_same_word(string written) =>
        Assert.Equal("isparta", AddressText.Fold(written));

    [Theory]
    [InlineData("KIZILAY", "kizilay")]
    [InlineData("Kızılay", "kizilay")]
    [InlineData("ŞİŞLİ", "sisli")]
    [InlineData("Çağlayan", "caglayan")]
    [InlineData("Gölbaşı", "golbasi")]
    [InlineData("ÜSKÜDAR", "uskudar")]
    [InlineData("Hâkimiyet", "hakimiyet")]
    [InlineData("Café Müller", "cafe muller")]
    public void Diacritics_are_folded(string written, string folded) =>
        Assert.Equal(folded, AddressText.Fold(written));

    [Theory]
    [InlineData("Cadde", "cad")]
    [InlineData("Caddesi", "cad")]
    [InlineData("CADDESİ", "cad")]
    [InlineData("Cad.", "cad")]
    [InlineData("Cd.", "cad")]
    [InlineData("Sokak", "sok")]
    [InlineData("Sokağı", "sok")]
    [InlineData("SOKAĞI", "sok")]
    [InlineData("Sok.", "sok")]
    [InlineData("Sk.", "sok")]
    [InlineData("Mahalle", "mah")]
    [InlineData("Mahallesi", "mah")]
    [InlineData("MAHALLESİ", "mah")]
    [InlineData("Mah.", "mah")]
    [InlineData("Mh.", "mah")]
    [InlineData("Bulvar", "blv")]
    [InlineData("Bulvarı", "blv")]
    [InlineData("BULVARI", "blv")]
    [InlineData("Blv.", "blv")]
    [InlineData("Bulv.", "blv")]
    [InlineData("Meydanı", "meydan")]
    [InlineData("Apartmanı", "apt")]
    [InlineData("Apt.", "apt")]
    [InlineData("Street", "st")]
    [InlineData("St", "st")]
    [InlineData("Avenue", "ave")]
    [InlineData("Ave", "ave")]
    [InlineData("Road", "rd")]
    [InlineData("Rd.", "rd")]
    [InlineData("Boulevard", "blv")]
    [InlineData("Blvd", "blv")]
    [InlineData("Drive", "dr")]
    [InlineData("Lane", "ln")]
    public void Every_abbreviation_is_one_token(string written, string token)
    {
        AddressWord word = Assert.Single(AddressText.NameWords(written));
        Assert.Equal(token, word.Text);
        Assert.Equal(AddressWordKind.Type, word.Kind);
    }

    [Theory]
    [InlineData("12/A", "12a")]
    [InlineData("12A", "12a")]
    [InlineData("12-A", "12a")]
    [InlineData("12 A", "12a")]
    [InlineData("12a", "12a")]
    [InlineData("No:12/A", "12a")]
    [InlineData("012", "12")]
    [InlineData("12/3", "12/3")]
    [InlineData("12", "12")]
    public void House_numbers_take_one_form(string written, string canonical) =>
        Assert.Equal(canonical, AddressText.HouseNumber(written));

    [Fact]
    public void A_base_number_is_the_number_before_its_suffix()
    {
        Assert.Equal("12", AddressText.BaseNumber("12a"));
        Assert.Equal("12", AddressText.BaseNumber("12/3"));
        Assert.Equal("12", AddressText.BaseNumber("12"));
    }

    [Theory]
    [InlineData("Atatürk Cad. No:12/A Daire 3", "12a", "3")]
    [InlineData("Atatürk Cd No 12A D:3", "12a", "3")]
    [InlineData("ATATÜRK CADDESİ NO:12-A D.3", "12a", "3")]
    [InlineData("Atatürk Cad. No12 Kat 2 Daire 5", "12", "5")]
    [InlineData("Gül Apt. No:4 K:3 D:7", "4", "7")]
    [InlineData("221B Baker Street Apt 4", null, "4")]
    [InlineData("10 Downing St Unit 2", null, "2")]
    [InlineData("5 Main St #12", null, "12")]
    [InlineData("1 Elm Rd Suite 300", null, "300")]
    public void Markers_name_the_house_number_and_the_unit(string text, string? house, string? unit)
    {
        ParsedAddress parsed = AddressText.Parse(text);
        Assert.Equal(house, parsed.HouseNumber);
        Assert.Equal(unit, parsed.Unit);
    }

    [Fact]
    public void A_floor_is_dropped_with_its_number()
    {
        ParsedAddress parsed = AddressText.Parse("Atatürk Cad. No:12 Kat 2");
        Assert.DoesNotContain(parsed.Words, w => w.Text is "2" or "kat");
        Assert.Equal("12", parsed.HouseNumber);
    }

    [Fact]
    public void A_number_without_a_marker_is_left_for_the_matcher()
    {
        ParsedAddress parsed = AddressText.Parse("1203 Sk 5 Karşıyaka İzmir");
        Assert.Null(parsed.HouseNumber);
        Assert.Equal(["1203", "sok", "5", "karsiyaka", "izmir"], parsed.Words.Select(w => w.Text));
        Assert.Equal(AddressWordKind.Number, parsed.Words[0].Kind);
        Assert.Equal(AddressWordKind.Type, parsed.Words[1].Kind);
    }

    [Fact]
    public void An_English_house_number_first_is_a_number_word()
    {
        ParsedAddress parsed = AddressText.Parse("221B Baker Street, London");
        Assert.Equal(("221b", AddressWordKind.Number), (parsed.Words[0].Text, parsed.Words[0].Kind));
        Assert.Equal(("st", AddressWordKind.Type), (parsed.Words[2].Text, parsed.Words[2].Kind));
    }

    [Fact]
    public void The_words_before_a_street_type_are_the_streets()
    {
        ParsedAddress parsed = AddressText.Parse("Malazgirt Cad. No:18 Çarşı Tekirdağ");
        Assert.True(parsed.Words[0].StreetSide);
        Assert.DoesNotContain(parsed.Words.Skip(2), w => w.StreetSide);
    }

    [Theory]
    [InlineData("Cadesi", "cad")]
    [InlineData("Caddei", "cad")]
    [InlineData("Swkak", "sok")]
    [InlineData("Sokagı", "sok")]
    [InlineData("Bulvrı", "blv")]
    [InlineData("Streeet", "st")]
    public void A_misspelt_street_type_is_still_the_type(string written, string token)
    {
        AddressWord word = Assert.Single(AddressText.Parse(written).Words);
        Assert.Equal((token, AddressWordKind.Type), (word.Text, word.Kind));
    }

    [Theory]
    [InlineData("Sakarya")]
    [InlineData("Mahir")]
    [InlineData("Cadı")]
    public void A_name_near_a_type_word_is_not_taken_for_one(string written) =>
        Assert.Equal(AddressWordKind.Word, Assert.Single(AddressText.Parse(written).Words).Kind);

    [Fact]
    public void An_ordinal_is_its_number()
    {
        Assert.Equal(["5", "ave"], AddressText.NameWords("5th Avenue").Select(w => w.Text));
        Assert.Equal(["21", "st"], AddressText.NameWords("21st St").Select(w => w.Text));
    }

    [Fact]
    public void A_name_drops_its_markers_and_keeps_its_numbers()
    {
        Assert.Equal(
            ["ataturk", "cad", "12a", "3", "cankaya", "ankara"],
            AddressText.NameWords("Atatürk Cad. No:12/A D:3 Çankaya/Ankara").Select(w => w.Text));
    }

    [Theory]
    [InlineData("kizilay", "kizilay", 0)]
    [InlineData("kizilay", "kizlay", 1)]
    [InlineData("kizilay", "kiizlay", 1)]
    [InlineData("ataturk", "atatrk", 1)]
    [InlineData("ataturk", "taaturk", 1)]
    [InlineData("cumhuriyet", "cumhuriet", 1)]
    [InlineData("istiklal", "istiklaal", 1)]
    [InlineData("ankara", "izmir", 3)]
    public void The_distance_counts_a_transposition_as_one(string a, string b, int expected) =>
        Assert.Equal(expected, AddressText.Distance(a, b, 2));

    [Fact]
    public void The_tolerance_grows_with_the_word()
    {
        Assert.Equal(0, AddressText.Tolerance(3));
        Assert.Equal(1, AddressText.Tolerance(5));
        Assert.Equal(2, AddressText.Tolerance(6));
    }

    [Fact]
    public void A_stable_hash_is_the_same_every_time() =>
        Assert.Equal(AddressText.StableHash("ataturk cad"), AddressText.StableHash("ataturk cad"));
}
