using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>A box of the whole world is cut to where a layer in a state plane is, and other filters are left alone.</summary>
public sealed class AWideFilterFindsAProjectedLayerTests
{
    private const int StatePlane = 3435;

    private static readonly Envelope Naperville = new(-88.2, 41.7, -88.1, 41.8);

    private sealed class Layer : IFeatureSummaries
    {
        public int Asked { get; private set; }

        public Task<(Envelope? Extent, long Count)> ExtentAsync(FeatureQuery query, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult<(Envelope?, long)>((Naperville, 1));
        }

        public Task<IReadOnlyList<long>> ObjectIdsAsync(FeatureQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StatisticsAsync(FeatureQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static Polygon Box(double left, double bottom, double right, double top) =>
        new(new LinearRing(XySequence.Wrap([left, bottom, right, bottom, right, top, left, top, left, bottom])));

    [Fact]
    public async Task TheWorldIsCutToTheLayer()
    {
        Layer layer = new();
        Graticula.Geometries.Geometry cut = await WideFilters.WithinAsync(Box(-180, -90, 180, 90), 4326, StatePlane, layer, default);

        Assert.InRange(cut.Envelope.MinX, -88.25, -88.2);
        Assert.InRange(cut.Envelope.MaxY, 41.8, 41.85);

        // Asked again within the minute, the layer is not asked where it is.
        await WideFilters.WithinAsync(Box(-120, 20, -60, 60), 4326, StatePlane, layer, default);
        Assert.Equal(1, layer.Asked);
    }

    [Fact]
    public async Task ABoxElsewhereHoldsNoneOfTheLayer()
    {
        Graticula.Geometries.Geometry cut = await WideFilters.WithinAsync(Box(0, -40, 60, 40), 4326, StatePlane, new Layer(), default);
        Assert.True(cut.Envelope.MaxX < Naperville.MinX && cut.Envelope.MinX > Naperville.MinX - 1);
    }

    [Theory]
    [InlineData(4326, StatePlane, -89, 41, -87, 43)]
    [InlineData(4326, 3857, -180, -90, 180, 90)]
    [InlineData(3435, 26916, -180, -90, 180, 90)]
    public async Task AnyOtherFilterIsLeftAsItCame(int from, int to, double left, double bottom, double right, double top)
    {
        Layer layer = new();
        Graticula.Geometries.Geometry filter = Box(left, bottom, right, top);
        Assert.Same(filter, await WideFilters.WithinAsync(filter, from, to, layer, default));
        Assert.Equal(0, layer.Asked);
    }
}
