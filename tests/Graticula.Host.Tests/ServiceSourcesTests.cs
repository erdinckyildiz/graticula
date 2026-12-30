using Graticula.Host;
using Graticula.Platform.Admin;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>Which registered source a described connection is — ADR-394 §5.4 — and the relationship file's cells.</summary>
public sealed class ServiceSourcesTests
{
    private const string Stored = "Host=db.example.org;Port=5433;Database=city;Username=gis;Password=x";

    [Theory]
    [InlineData("SERVER=db.example.org,5433;INSTANCE=sde:postgresql:db.example.org,5433;DBCLIENT=postgresql;DATABASE=city;USER=GIS", true)]
    [InlineData("INSTANCE=sde:postgresql:DB.example.org,5433;DATABASE=city;USER=reader", false)]
    [InlineData("INSTANCE=sde:postgresql:db.example.org,5433;DATABASE=city", false)]
    [InlineData("INSTANCE=sde:postgresql:db.example.org;DATABASE=city;USER=gis", null)]
    [InlineData("INSTANCE=sde:postgresql:db.example.org,5433;DATABASE=City;USER=gis", null)]
    [InlineData("INSTANCE=sde:sqlserver:db.example.org,5433;DATABASE=city;USER=gis", null)]
    public void A_connection_is_the_source_it_reaches(string asked, bool? exact) =>
        Assert.Equal(exact, ServiceSources.Same(ServiceSources.Read(asked)!, Stored, publisher: null));

    [Fact]
    public void A_connection_is_matched_at_the_address_publishers_use_as_well() =>
        Assert.True(ServiceSources.Same(ServiceSources.Read("INSTANCE=sde:postgresql:localhost,55499;DATABASE=city;USER=gis")!, Stored, "localhost,55499"));

    [Fact]
    public void Oracle_s_easy_connect_names_its_service_in_the_address()
    {
        string stored = OracleLocator.For(new OracleSource("ora.example.org", 1521, "FREEPDB1", "gis", "x"));
        Assert.True(ServiceSources.Same(ServiceSources.Read("INSTANCE=sde:oracle11g:ora.example.org:1521/freepdb1;USER=GIS")!, stored, null));
    }

    [Theory]
    [InlineData("/data/parquet/", true)]
    [InlineData("/data", false)]
    [InlineData("/data/parquet/cities", false)]
    [InlineData("/data/parquets", null)]
    public void A_folder_is_the_same_or_above_or_below(string asked, bool? exact) =>
        Assert.Equal(exact, ServiceSources.SamePlace(asked, GeoParquetLocator.For("/data/parquet")));

    [Theory]
    [InlineData("pipes", "pipes")]
    [InlineData("a,\"b\"", "\"a,\"\"b\"\"\"")]
    [InlineData("=1+1", "'=1+1")]
    public void A_cell_is_quoted_and_never_a_formula(string value, string cell) => Assert.Equal(cell, ServiceSources.Cell(value));
}
