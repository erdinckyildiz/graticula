using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Host.Network;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>What <c>retrieveTravelModes</c> answers — ADR-376 §5.13.</summary>
public sealed class ARouteServiceListsItsTravelModesTests
{
    [Theory]
    [InlineData("auto", true, "Driving Time", "Driving Distance")]
    [InlineData("pedestrian", true, "Walking Time", "Walking Distance")]
    [InlineData(null, false, "Travel Distance")]
    public void It_lists_what_it_solves(string? costing, bool timed, params string[] names)
    {
        JsonObject answer = TravelModes.Answer(TravelModes.Of(costing, timed));
        JsonArray modes = answer["supportedTravelModes"]!.AsArray();

        Assert.Equal(names, modes.Select(m => m!["name"]!.GetValue<string>()));
        Assert.Equal(modes[0]!["id"]!.GetValue<string>(), answer["defaultTravelMode"]!.GetValue<string>());
        Assert.Equal(modes.Count, modes.Select(m => m!["id"]!.GetValue<string>()).Distinct().Count());
    }

    [Fact]
    public void An_id_is_the_same_on_every_server() =>
        Assert.Equal(
            TravelModes.Of("auto", true)[0]!["id"]!.GetValue<string>(), TravelModes.Of("auto", true)[0]!["id"]!.GetValue<string>());
}
