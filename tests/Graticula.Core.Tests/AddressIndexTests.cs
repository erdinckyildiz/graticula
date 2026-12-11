using System.Collections.Generic;
using System.Linq;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>ADR-326 §5.5 and §5.6: matching, the score and reverse geocoding over an index of invented addresses.</summary>
public sealed class AddressIndexTests
{
    /// <summary>Invented addresses — no real person's — in two Turkish cities and one English town.</summary>
    private static readonly AddressPoint[] Points =
    [
        Tr(1, 32.8540, 39.9200, "Atatürk Bulvarı", "12", "Kızılay Mahallesi", "Çankaya", "Ankara", "06420"),
        Tr(2, 32.8541, 39.9202, "Atatürk Bulvarı", "12/A", "Kızılay Mahallesi", "Çankaya", "Ankara", "06420"),
        Tr(3, 32.8542, 39.9204, "Atatürk Bulvarı", "14", "Kızılay Mahallesi", "Çankaya", "Ankara", "06420"),
        Tr(4, 32.8600, 39.9100, "Atatürk Bulvarı", "101", "Kavaklıdere Mahallesi", "Çankaya", "Ankara", "06690"),
        Tr(5, 32.8500, 39.9300, "Gazi Mustafa Kemal Bulvarı", "3", "Kızılay Mahallesi", "Çankaya", "Ankara", "06420"),
        Tr(6, 32.8700, 39.9150, "Tunalı Hilmi Caddesi", "88", "Kavaklıdere Mahallesi", "Çankaya", "Ankara", "06690"),
        Tr(7, 32.8701, 39.9151, "Tunalı Hilmi Caddesi", "88", "Kavaklıdere Mahallesi", "Çankaya", "Ankara", "06690") with { Unit = "5" },
        Tr(8, 32.8702, 39.9152, "Tunalı Hilmi Caddesi", "90", "Kavaklıdere Mahallesi", "Çankaya", "Ankara", "06690"),
        Tr(9, 27.1100, 38.4600, "1203. Sokak", "5", "Bostanlı Mahallesi", "Karşıyaka", "İzmir", "35590"),
        Tr(10, 27.1101, 38.4601, "1203. Sokak", "7", "Bostanlı Mahallesi", "Karşıyaka", "İzmir", "35590"),
        Tr(11, 27.1300, 38.4200, "Atatürk Caddesi", "12", "Alsancak Mahallesi", "Konak", "İzmir", "35220"),
        Tr(12, 27.1400, 38.4300, "İstiklal Sokağı", "2", "Alsancak Mahallesi", "Konak", "İzmir", "35220"),
        Tr(13, 27.1500, 38.4350, "Işıklar Caddesi", "9", "Alsancak Mahallesi", "Konak", "İzmir", "35220"),
        En(14, -1.5000, 52.4000, "Baker Street", "221B", "Old Town", "Riverton", "RV1 2AB"),
        En(15, -1.5001, 52.4001, "Baker Street", "223", "Old Town", "Riverton", "RV1 2AB"),
        En(16, -1.5100, 52.4100, "Elm Road", "7", "Hillside", "Riverton", "RV2 3CD"),
        En(17, -1.5200, 52.4200, "Fifth Avenue", "40", "Hillside", "Riverton", "RV2 3CD"),
    ];

    private static AddressPoint Tr(long id, double x, double y, string street, string number, string mahalle, string ilce, string il, string postal) =>
        new(id, x, y)
        {
            Street = street, HouseNumber = number, Neighborhood = mahalle, District = ilce, City = il, Postal = postal,
        };

    private static AddressPoint En(long id, double x, double y, string street, string number, string neighborhood, string city, string postal) =>
        new(id, x, y) { Street = street, HouseNumber = number, Neighborhood = neighborhood, City = city, Postal = postal };

    private static readonly AddressIndex Index = AddressIndex.Build(Points);

    private static IReadOnlyList<GeocodePlace> Find(string text, int limit = 10, (double, double)? near = null, GeocodeBox? within = null,
        IReadOnlySet<GeocodePlaceKind>? kinds = null) =>
        Index.Search(new GeocodeSearch(text, limit, near, within, null, kinds));

    [Fact]
    public void It_counts_what_it_holds()
    {
        Assert.Equal(17, Index.Count);
        Assert.True(Index.StreetCount >= 10);
        Assert.True(Index.LocalityCount > 0);
    }

    [Theory]
    [InlineData("Atatürk Bulvarı No:12 Kızılay Çankaya Ankara", "P1")]
    [InlineData("ATATURK BULVARI 12 KIZILAY CANKAYA ANKARA", "P1")]
    [InlineData("Atatürk Blv. No:12/A Çankaya", "P2")]
    [InlineData("Ataturk Bulv 12A Ankara", "P2")]
    [InlineData("Atatürk Bulvarı 101 Kavaklıdere", "P4")]
    [InlineData("Tunalı Hilmi Cd. No:90", "P8")]
    [InlineData("1203 Sk. No:5 Karşıyaka", "P9")]
    [InlineData("1203. Sokak 7 Bostanlı", "P10")]
    [InlineData("Atatürk Cad. No:12 Konak İzmir", "P11")]
    [InlineData("istiklal sk 2 alsancak", "P12")]
    [InlineData("ISIKLAR CADDESI 9 IZMIR", "P13")]
    [InlineData("221B Baker Street Riverton", "P14")]
    [InlineData("221b baker st", "P14")]
    [InlineData("7 Elm Rd Riverton", "P16")]
    [InlineData("40 5th Ave", "P17")]
    public void An_address_finds_its_point_first(string text, string key)
    {
        GeocodePlace first = Find(text)[0];
        Assert.Equal(key, first.Key);
        Assert.Contains(first.Kind, new[] { GeocodePlaceKind.House, GeocodePlaceKind.Subaddress });
    }

    [Fact]
    public void A_complete_address_scores_100()
    {
        GeocodePlace first = Find("Atatürk Bulvarı 12 Kızılay Mahallesi Çankaya Ankara")[0];
        Assert.Equal("P1", first.Key);
        Assert.Equal(100, first.Score);
    }

    [Fact]
    public void A_misspelling_still_finds_the_point_and_scores_less()
    {
        GeocodePlace exact = Find("Tunalı Hilmi Caddesi 90")[0];
        GeocodePlace misspelled = Find("Tunali Hlmi Cadesi 90")[0];
        Assert.Equal("P8", misspelled.Key);
        Assert.True(misspelled.Score < exact.Score, $"{misspelled.Score} should be below {exact.Score}");
        Assert.True(misspelled.Score > 70);
    }

    [Fact]
    public void A_letter_the_layer_does_not_have_falls_back_to_the_number()
    {
        GeocodePlace first = Find("Atatürk Bulvarı 14B Çankaya")[0];
        Assert.Equal("P3", first.Key);
        Assert.Equal(GeocodePlaceKind.House, first.Kind);
        Assert.True(first.Score < Find("Atatürk Bulvarı 14 Çankaya")[0].Score);
    }

    [Fact]
    public void A_number_the_street_does_not_have_is_the_street()
    {
        GeocodePlace first = Find("Atatürk Bulvarı 999 Kızılay")[0];
        Assert.Equal(GeocodePlaceKind.Street, first.Kind);
        Assert.Equal("Atatürk Bulvarı", first.Street);
        Assert.True(first.Score < 90);
    }

    [Fact]
    public void A_street_without_a_number_is_a_StreetName()
    {
        GeocodePlace first = Find("Tunalı Hilmi Caddesi")[0];
        Assert.Equal(GeocodePlaceKind.Street, first.Kind);
        Assert.Equal("Kavaklıdere Mahallesi", first.Neighborhood);
        Assert.Null(first.HouseNumber);
        Assert.NotNull(first.Extent);
    }

    [Fact]
    public void A_unit_finds_the_subaddress()
    {
        GeocodePlace first = Find("Tunalı Hilmi Cad. No:88 Daire 5")[0];
        Assert.Equal("P7", first.Key);
        Assert.Equal(GeocodePlaceKind.Subaddress, first.Kind);
        Assert.Equal("5", first.Unit);
    }

    [Fact]
    public void A_locality_alone_is_a_Locality()
    {
        GeocodePlace first = Find("Kavaklıdere")[0];
        Assert.Equal(GeocodePlaceKind.Locality, first.Kind);
        Assert.Equal("Kavaklıdere Mahallesi", first.Neighborhood);
        Assert.Equal("Çankaya", first.District);
        Assert.Equal("Ankara", first.City);
        Assert.Equal(100, first.Score);
    }

    [Fact]
    public void A_postal_code_alone_is_Postal()
    {
        GeocodePlace first = Find("35590")[0];
        Assert.Equal(GeocodePlaceKind.Postcode, first.Kind);
        Assert.Equal("35590", first.Postcode);
    }

    [Fact]
    public void A_street_of_the_same_name_in_another_city_is_told_apart_by_its_city()
    {
        Assert.Equal("P11", Find("Atatürk 12 İzmir")[0].Key);
        Assert.Equal("P1", Find("Atatürk 12 Ankara")[0].Key);
    }

    [Fact]
    public void The_last_word_is_a_prefix()
    {
        IReadOnlyList<GeocodePlace> found = Find("Tunalı Hil");
        Assert.Equal("Tunalı Hilmi Caddesi", found[0].Street);
    }

    [Fact]
    public void Ties_are_told_by_status_and_by_location()
    {
        // Two Atatürk streets, no city: a tie; the location decides which is first.
        IReadOnlyList<GeocodePlace> nearIzmir = Find("Atatürk 12", near: (27.13, 38.42));
        IReadOnlyList<GeocodePlace> nearAnkara = Find("Atatürk 12", near: (32.85, 39.92));
        Assert.Equal("P11", nearIzmir[0].Key);
        Assert.Equal("P1", nearAnkara[0].Key);
        Assert.Equal("T", nearIzmir[0].Status);
    }

    [Fact]
    public void A_search_extent_filters()
    {
        IReadOnlyList<GeocodePlace> found = Find("Atatürk 12", within: new GeocodeBox(27, 38, 28, 39));
        Assert.All(found, p => Assert.InRange(p.Longitude, 27, 28));
        Assert.Equal("P11", found[0].Key);
    }

    [Fact]
    public void A_kind_filter_filters()
    {
        IReadOnlyList<GeocodePlace> streets = Find("Atatürk Bulvarı 12", kinds: new HashSet<GeocodePlaceKind> { GeocodePlaceKind.Street });
        Assert.NotEmpty(streets);
        Assert.All(streets, p => Assert.Equal(GeocodePlaceKind.Street, p.Kind));
    }

    [Fact]
    public void The_limit_is_kept() => Assert.Single(Find("Atatürk", limit: 1));

    [Fact]
    public void Nonsense_finds_nothing() => Assert.Empty(Find("xqzzvw"));

    [Fact]
    public void Keys_survive_a_rebuild()
    {
        AddressIndex again = AddressIndex.Build(Points.Reverse());
        string street = Find("Tunalı Hilmi Caddesi")[0].Key!;
        Assert.Equal(street, again.Search(new GeocodeSearch("Tunalı Hilmi Caddesi", 1))[0].Key);
    }

    [Fact]
    public void Reverse_finds_the_nearest_point_within_the_distance()
    {
        GeocodePlace? found = Index.Reverse(32.85401, 39.92001, 100);
        Assert.NotNull(found);
        Assert.Equal("P1", found.Key);
        Assert.Equal("12", found.HouseNumber);
        Assert.Equal(GeocodePlaceKind.House, found.Kind);
    }

    [Fact]
    public void Reverse_finds_nothing_beyond_the_distance()
    {
        Assert.Null(Index.Reverse(32.90, 39.95, 100));
        Assert.NotNull(Index.Reverse(32.90, 39.95, 10_000));
    }

    [Fact]
    public void A_full_address_field_is_matched_too()
    {
        AddressIndex full = AddressIndex.Build(
        [
            new AddressPoint(1, 30.0, 40.0) { FullAddress = "Lale Sokak No:3 Merkez Mahallesi Bolu" },
            new AddressPoint(2, 30.1, 40.1) { FullAddress = "Menekşe Sokak No:8 Merkez Mahallesi Bolu" },
        ]);

        GeocodePlace first = full.Search(new GeocodeSearch("Menekse Sk No:8 Bolu", 5))[0];
        Assert.Equal("P2", first.Key);
    }
    [Fact]
    public void A_full_address_is_answered_with_its_own_words_and_every_point_it_names()
    {
        // D-527: a full address is held as word ids alone; its text is said from the vocabulary, a repeated word kept.
        AddressIndex full = AddressIndex.Build(
        [
            new AddressPoint(1, 30.0, 40.0) { FullAddress = "Bolu Sokak No:3 Merkez Mahallesi Bolu" },
            new AddressPoint(2, 30.0001, 40.0001) { FullAddress = "Bolu Sokak No:3 Merkez Mahallesi Bolu" },
            new AddressPoint(3, 30.1, 40.1) { FullAddress = "Menekşe Sokak No:8 Merkez Mahallesi Bolu" },
        ]);

        IReadOnlyList<GeocodePlace> found = full.Search(new GeocodeSearch("Bolu Sokak No:3 Bolu", 5));

        Assert.Equal(["P1", "P2"], found.Take(2).Select(p => p.Key).Order());
        Assert.Equal(
            string.Join(' ', AddressText.NameWords("Bolu Sokak No:3 Merkez Mahallesi Bolu").Select(w => w.Text)),
            found[0].Name);
        Assert.Equal(found[0].Score, found[1].Score);
    }

    [Fact]
    public void Past_two_thousand_full_addresses_on_one_word_the_rest_of_the_request_chooses_which_are_scored()
    {
        // D-527: every address shares every word but its number, so the rarest word still names 2,500; those the rest of
        // the request agrees with — here the house number — are the 2,000 scored, not an arbitrary 2,000.
        AddressIndex full = AddressIndex.Build(Enumerable.Range(1, 2500).Select(i =>
            new AddressPoint(i, 30.0 + (i * 1e-5), 40.0) { FullAddress = $"Lale Sokak No:{i} Merkez Mahallesi Bolu" }));

        foreach (int wanted in (int[])[7, 1999, 2400, 2500])
        {
            GeocodePlace first = full.Search(new GeocodeSearch($"Lale Sk No:{wanted} Merkez Bolu", 1))[0];
            Assert.Equal("P" + wanted, first.Key);
        }
    }
    [Fact]
    public void An_index_written_and_read_back_answers_as_the_one_built()
    {
        // D-525: what a node keeps on its disk is the index, not a description of it.
        AddressIndex mixed = AddressIndex.Build([.. Points, new AddressPoint(99, 30.0, 40.0) { FullAddress = "Lale Sokak No:3 Merkez Mahallesi Bolu" }]);
        using System.IO.MemoryStream file = new();
        mixed.Write(file);
        file.Position = 0;
        AddressIndex read = AddressIndex.Read(file)!;

        Assert.Equal((mixed.Count, mixed.StreetCount, mixed.LocalityCount, mixed.WordCount), (read.Count, read.StreetCount, read.LocalityCount, read.WordCount));

        foreach (string asked in (string[])["Atatürk Blv 12 Çankaya", "tunali hilmi cad 88 daire 5", "1203 sk 7 karsiyaka", "221B Baker St", "Lale Sk No:3 Bolu", "Kızılay", "06420"])
        {
            Assert.Equal(
                mixed.Search(new GeocodeSearch(asked, 5)).Select(p => (p.Key, p.Score, p.Name, p.Street, p.HouseNumber)),
                read.Search(new GeocodeSearch(asked, 5)).Select(p => (p.Key, p.Score, p.Name, p.Street, p.HouseNumber)));
        }

        Assert.Equal(mixed.Reverse(32.8541, 39.9201, 100)?.Key, read.Reverse(32.8541, 39.9201, 100)?.Key);
    }

    [Fact]
    public void A_file_that_is_not_whole_or_not_an_index_reads_as_nothing()
    {
        using System.IO.MemoryStream file = new();
        Index.Write(file);
        byte[] whole = file.ToArray();

        Assert.Null(AddressIndex.Read(new System.IO.MemoryStream(whole[..(whole.Length / 2)])));
        Assert.Null(AddressIndex.Read(new System.IO.MemoryStream(whole[..^4])));
        Assert.Null(AddressIndex.Read(new System.IO.MemoryStream("not an index"u8.ToArray())));
    }
}
