using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>Numbers along streets — ADR-380: two streets that cross at (30, 40), each a kilometre or so.</summary>
public sealed class StreetRangeTests
{
    private const double Metre = 1 / 111_320.0;

    /// <summary>Atatürk runs west to east in two pieces, odd numbers on the left (north) 1–99 and 101–199; Çınar runs south to north through the junction.</summary>
    private static StreetSegment[] Streets { get; } =
    [
        new(1, "Atatürk Caddesi", [(29.99, 40), (30, 40)], new("1", "99") { City = "Ankara", Postal = "06100" }, new("2", "100") { City = "Ankara", Postal = "06200" }),
        new(2, "Atatürk Caddesi", [(30, 40), (30.01, 40)], new("101", "199") { City = "Ankara", Postal = "06100" }, new("102", "200") { City = "Ankara", Postal = "06200" }),
        new(3, "Çınar Sokak", [(30, 39.99), (30, 40)], new("40", "2") { City = "Ankara" }, new("41", "1") { City = "Ankara" }),
        new(4, "Çınar Sokak", [(30, 40), (30, 40.01)], new(null, null) { City = "Ankara" }, new("0", "0") { City = "Ankara" }),
    ];

    private static AddressIndex Index { get; } = AddressIndex.Build([], Streets);

    private static IReadOnlyList<GeocodePlace> Find(string text, AddressIndex? index = null, bool outside = true, bool between = false, params GeocodePlaceKind[] kinds) =>
        (index ?? Index).Search(new GeocodeSearch(text, 10, Kinds: kinds.Length == 0 ? null : kinds.ToHashSet()) { OutOfRange = outside, BetweenPoints = between });

    [Fact]
    public void ANumberIsPutOnItsSideInProportion()
    {
        GeocodePlace even = Find("Atatürk Cad. No:50 Ankara")[0], odd = Find("Atatürk Caddesi 151, Ankara")[0];
        Assert.Equal((GeocodePlaceKind.StreetAddress, "50", "R", "2", "100", "06200"), (even.Kind, even.HouseNumber, even.Side, even.AddNumFrom, even.AddNumTo, even.Postcode));
        Assert.Equal(100, even.Score);
        Assert.InRange(even.Longitude, 29.9948, 29.9950);
        Assert.InRange((40 - even.Latitude) / Metre, 5.9, 6.1);
        Assert.Equal(("L", "101", "06100"), (odd.Side, odd.AddNumFrom, odd.Postcode));
        Assert.InRange(odd.Longitude, 30.0050, 30.0052);
        Assert.InRange((odd.Latitude - 40) / Metre, 5.9, 6.1);
    }

    [Fact]
    public void ARangeMayRunAgainstTheLine()
    {
        GeocodePlace high = Find("Çınar Sokak 38")[0], low = Find("Çınar Sokak 4")[0];
        Assert.True(high.Latitude < low.Latitude);
        Assert.Equal(("L", "40", "2"), (high.Side, high.AddNumFrom, high.AddNumTo));
        Assert.True(high.Longitude < 30);
    }

    [Fact]
    public void ANumberPastTheEndIsPutAtItOnlyWhenAsked()
    {
        GeocodePlace past = Find("Atatürk Caddesi 260 Ankara")[0];
        Assert.Equal((GeocodePlaceKind.StreetAddressExt, "260", "102"), (past.Kind, past.HouseNumber, past.AddNumFrom));
        Assert.True(past.Score < 90 && past.Longitude > 30.0098);
        Assert.Equal(GeocodePlaceKind.Street, Find("Atatürk Caddesi 260 Ankara", outside: false)[0].Kind);
        // More than the range is long, or than a hundred, is not at the end of it.
        Assert.Equal(GeocodePlaceKind.Street, Find("Atatürk Caddesi 320 Ankara")[0].Kind);
        Assert.Equal(GeocodePlaceKind.Street, Find("Çınar Sokak 90")[0].Kind);
    }

    /// <summary>Lane Street, Avenue Road: found 2026-12-31 on a city's own data, where such a street had no word to be found by.</summary>
    [Theory]
    [InlineData("2020 LANE ST")]
    [InlineData("2020 Lane Street, San Francisco")]
    [InlineData("Lane St 2020")]
    public void AStreetWhoseNameIsAKindOfStreetIsFound(string text)
    {
        AddressIndex city = AddressIndex.Build([],
        [
            new(1, "LANE ST", [(29.99, 40), (30, 40)], new("2001", "2099") { City = "San Francisco" }, new("2000", "2098") { City = "San Francisco" }),
            new(2, "SAN BRUNO AVE", [(29.99, 41), (30, 41)], new("2001", "2099") { City = "San Francisco" }, new("2000", "2098") { City = "San Francisco" }),
        ]);

        GeocodePlace first = Find(text, city)[0];
        Assert.Equal((GeocodePlaceKind.StreetAddress, "2020", "LANE ST"), (first.Kind, first.HouseNumber, first.Street));
        Assert.Equal(100, first.Score);
    }

    [Fact]
    public void ALetterIsNotInARangeAndCostsAPart()
    {
        GeocodePlace place = Find("Atatürk Caddesi No:50/B Ankara")[0];
        Assert.Equal(GeocodePlaceKind.StreetAddress, place.Kind);
        Assert.InRange(place.Score!.Value, 80, 99);
    }

    [Theory]
    [InlineData("Atatürk Caddesi & Çınar Sokak")]
    [InlineData("çınar sk ile atatürk cd kesişimi, Ankara")]
    [InlineData("Ataturk Cad and Cinar Sok, Ankara")]
    [InlineData("Atatürk@Çınar")]
    public void TwoStreetsAreFoundWhereTheyMeet(string text)
    {
        GeocodePlace place = Find(text)[0];
        Assert.Equal((GeocodePlaceKind.StreetInt, 30.0, 40.0), (place.Kind, place.Longitude, place.Latitude));
        Assert.Equal("Atatürk Caddesi|Çınar Sokak", string.Join('|', new[] { place.Street!, place.CrossStreet! }.Order(StringComparer.Ordinal)));
        Assert.Single(Find(text, kinds: GeocodePlaceKind.StreetInt));
    }

    [Fact]
    public void APointOfTheSameAddressTakesThePlaceOfTheRange()
    {
        AddressIndex both = AddressIndex.Build([new AddressPoint(7, 29.9949, 40.0002) { Street = "Atatürk Cd.", HouseNumber = "50", City = "Ankara", District = "Çankaya" }], Streets);
        IReadOnlyList<GeocodePlace> found = Find("Atatürk Caddesi 50", both);
        Assert.Equal(GeocodePlaceKind.House, found[0].Kind);
        Assert.DoesNotContain(found, p => p.Kind is GeocodePlaceKind.StreetAddress or GeocodePlaceKind.StreetAddressExt);
        Assert.Equal(GeocodePlaceKind.StreetAddress, Find("Atatürk Caddesi 52", both)[0].Kind);
    }

    [Fact]
    public void AMissingNumberIsPutBetweenItsNeighboursWhenAsked()
    {
        AddressIndex points = AddressIndex.Build(
        [
            new AddressPoint(1, 30, 40) { Street = "Gül Sokak", HouseNumber = "10" }, new AddressPoint(2, 30.001, 40) { Street = "Gül Sokak", HouseNumber = "14" },
            new AddressPoint(3, 30.0005, 40.0002) { Street = "Gül Sokak", HouseNumber = "11" },
        ]);
        GeocodePlace place = Find("Gül Sokak 12", points, between: true)[0];
        Assert.Equal((GeocodePlaceKind.PointAddressInt, "10", "14"), (place.Kind, place.AddNumFrom, place.AddNumTo));
        Assert.Equal((30.0005, 40.0), (Math.Round(place.Longitude, 6), Math.Round(place.Latitude, 6)));
        Assert.Equal(GeocodePlaceKind.Street, Find("Gül Sokak 12", points)[0].Kind);
        Assert.Equal(GeocodePlaceKind.Street, Find("Gül Sokak 16", points, between: true)[0].Kind);
    }

    [Fact]
    public void APlaceHasTheNumberOfItsSideOfTheStreet()
    {
        GeocodePlace north = Index.Reverse(29.995, 40 + (12 * Metre), 100)!, south = Index.Reverse(29.995, 40 - (12 * Metre), 100)!;
        Assert.Equal((GeocodePlaceKind.StreetAddress, "L"), (north.Kind, north.Side));
        Assert.Equal(1, int.Parse(north.HouseNumber!) % 2);
        Assert.InRange(int.Parse(north.HouseNumber!), 47, 53);
        Assert.Equal(("R", 0), (south.Side, int.Parse(south.HouseNumber!) % 2));
        Assert.Equal((GeocodePlaceKind.Street, "Çınar Sokak"), (Index.Reverse(30.0001, 40.005, 100)!.Kind, Index.Reverse(30.0001, 40.005, 100)!.Street));
        Assert.Equal(GeocodePlaceKind.StreetInt, Index.Reverse(30.0001, 40.0001, 100, new HashSet<GeocodePlaceKind> { GeocodePlaceKind.StreetInt })!.Kind);
        Assert.Null(Index.Reverse(30.1, 40.1, 100));
        Assert.Null(Index.Reverse(29.995, 40, 100, new HashSet<GeocodePlaceKind> { GeocodePlaceKind.House }));
    }

    [Fact]
    public void WhatIsWrittenIsReadBackAndAnswersTheSame()
    {
        using MemoryStream file = new();
        Index.Write(file);
        file.Position = 0;
        AddressIndex read = AddressIndex.Read(file)!;
        Assert.Equal((4, 1), (read.SegmentCount, read.IntersectionCount));
        Assert.Equal(Find("Atatürk Caddesi 151"), Find("Atatürk Caddesi 151", read));
        Assert.Equal(Find("Atatürk & Çınar"), Find("Atatürk & Çınar", read));
        Assert.Equal(Index.Reverse(29.995, 40.0001, 100), read.Reverse(29.995, 40.0001, 100));
    }

    [Fact]
    public void AStreetWithoutSidesHasOneRange()
    {
        AddressIndex one = AddressIndex.Build([], [new StreetSegment(1, "Long Road", [(0, 0), (0.01, 0)], new("100", "199"), null)]);
        GeocodePlace place = Find("Long Road 150", one)[0];
        Assert.Equal((GeocodePlaceKind.StreetAddress, null, 0.0), (place.Kind, place.Side, place.Latitude));
        Assert.InRange(place.Longitude, 0.005, 0.0052);
    }
}
