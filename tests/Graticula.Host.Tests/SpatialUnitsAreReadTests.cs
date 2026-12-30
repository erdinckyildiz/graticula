using Graticula.Host;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>The unit a tolerance is written in is the coordinate system's own — ADR-370 §5.10.</summary>
public sealed class SpatialUnitsAreReadTests
{
    private const string Degrees = "GEOGCS[\"WGS 84\",DATUM[\"WGS_1984\",SPHEROID[\"WGS 84\",6378137,298.257223563]],PRIMEM[\"Greenwich\",0],UNIT[\"degree\",0.0174532925199433]]";

    [Theory]
    [InlineData("metre", "1", "metres", 0.001)]
    [InlineData("US survey foot", "0.304800609601219", "usFeet", 0.00328)]
    [InlineData("foot", "0.3048", "feet", 0.00328)]
    [InlineData("kilometre", "1000", "kilometre", 0.000001)]
    public void AProjectedSystemsUnitIsTheOneAfterItsGeographicSystems(string word, string metres, string name, double tolerance)
    {
        SpatialUnit unit = SpatialUnits.Read($"PROJCS[\"P\",{Degrees},PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"false_easting\",0],UNIT[\"{word}\",{metres}],AXIS[\"X\",EAST]]");
        Assert.Equal(name, unit.Name);
        Assert.Equal(tolerance, unit.Millimetre, 12);
    }

    [Fact]
    public void AGeographicSystemIsInDegreesAndAnUnknownOneInMetres()
    {
        Assert.Equal("degrees", SpatialUnits.Read(Degrees).Name);
        Assert.Equal("metres", SpatialUnits.Read(null).Name);
    }
}
