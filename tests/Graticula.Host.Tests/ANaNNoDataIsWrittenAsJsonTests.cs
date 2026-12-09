using System.Text.Json;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-522: a band's declared no-data can be NaN — GDAL writes <c>nan</c> for a float product by default — and JSON has no
/// such number, so the image service document that wrote it answered 500.
/// </summary>
public sealed class ANaNNoDataIsWrittenAsJsonTests
{
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_value_JSON_cannot_carry_is_written_as_null(double declared)
    {
        Assert.Null(ImageServerEndpoints.JsonNumber(declared));
        Assert.Equal("{\"noDataValue\":null}", JsonSerializer.Serialize(new { noDataValue = ImageServerEndpoints.JsonNumber(declared) }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-9999)]
    [InlineData(-3.4028234663852886E+38)]
    public void A_number_is_written_as_itself(double declared) =>
        Assert.Equal(declared, ImageServerEndpoints.JsonNumber(declared));

    [Fact]
    public void None_declared_stays_none() => Assert.Null(ImageServerEndpoints.JsonNumber(null));

    [Fact]
    public void Writing_NaN_itself_is_what_failed()
    {
        // The failure this guards against, kept so a change of serializer settings that started accepting it is seen.
        Assert.Throws<System.ArgumentException>(() => JsonSerializer.Serialize(new { noDataValue = (double?)double.NaN }));
    }
}
