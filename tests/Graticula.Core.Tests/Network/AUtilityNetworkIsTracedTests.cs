using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Graticula.Network.Utility;
using Xunit;

namespace Graticula.Core.Tests.Network;

/// <summary>
/// A small network by hand — ADR-370: a source, a switch, two loads and the lines between them, with a switch cabinet that
/// contains the switch. What the traces answer was compared with ArcGIS on a real network; this holds it still.
/// </summary>
/// <remarks>
/// <code>
/// source ──main──► switch ──feeder──┬──left──► load 1
///                                   └──right──► load 2
/// </code>
/// </remarks>
public sealed class AUtilityNetworkIsTracedTests
{
    private const int Devices = 3, Lines = 4, Cabinets = 5;
    private const int SourceType = 1, SwitchType = 2, LoadType = 3;

    private static readonly Guid Source = Id(1), Switch = Id(2), LoadOne = Id(3), LoadTwo = Id(4);
    private static readonly Guid Main = Id(11), Feeder = Id(12), Left = Id(13), Right = Id(14), Cabinet = Id(21);

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    private static UtilityDefinition Definition(params NetworkRule[] rules) => new()
    {
        Name = "Small", Tolerance = 0.01, Rules = rules,
        DomainNetworks = [new DomainNetwork(1, "Electric")],
        Tiers = [new NetworkTier(1, "Medium", 1)],
        TerminalConfigurations = [new TerminalConfiguration(1, "In and out", false, [new Terminal(2, "In", true), new Terminal(3, "Out", false)])],
        Attributes = [new NetworkValue(1, "Status") { Fields = [new AttributeField(Devices, "status")] },
            new NetworkValue(2, "Shape length") { Usage = NetworkAttributeUsage.ShapeLength, Apportionable = true }],
        Sources =
        [
            new NetworkSource(Devices, 0, NetworkUsage.Device)
            {
                Groups = [new AssetGroup(1, "Devices",
                [
                    new AssetType(SourceType, "Source"),
                    new AssetType(SwitchType, "Switch") { TerminalConfigurationId = 1, Categories = ["Isolating"] },
                    new AssetType(LoadType, "Load"),
                ])],
            },
            new NetworkSource(Lines, 1, NetworkUsage.Line) { Groups = [new AssetGroup(1, "Lines", [new AssetType(1, "Line")])] },
            new NetworkSource(Cabinets, 2, NetworkUsage.Assembly) { Groups = [new AssetGroup(1, "Cabinets", [new AssetType(1, "Cabinet") { Role = "container" }])] },
        ],
    };

    private static UtilitySnapshot Snapshot(double status = 0, double drop = 0)
    {
        UtilitySnapshot all = new();
        long next = 1;

        void Add(int source, Guid id, int type, double value, params double[] xy)
        {
            double[] c = [.. Enumerable.Range(0, xy.Length / 2).SelectMany(i => new[] { xy[2 * i], xy[(2 * i) + 1], 0 })];
            double length = 0;

            for (int i = 2; i < xy.Length; i += 2)
            {
                length += Math.Sqrt(Math.Pow(xy[i] - xy[i - 2], 2) + Math.Pow(xy[i + 1] - xy[i - 1], 2));
            }

            all.Elements[id] = new UtilityElement
            {
                SourceId = source, GlobalId = id, ObjectId = next++, Group = 1, Type = type, Coordinates = c, Length = length,
                Values = [value, double.NaN], FromTerminal = id == Feeder ? 3 : 0, ToTerminal = id == Main ? 2 : 0,
            };
        }

        Add(Devices, Source, SourceType, 0, 0, 0);
        Add(Devices, Switch, SwitchType, status, 10, 0);
        Add(Devices, LoadOne, LoadType, 0, 20, 5);
        Add(Devices, LoadTwo, LoadType, 0, 20, -5);
        Add(Lines, Main, 1, double.NaN, 0, 0, 10, 0);
        Add(Lines, Feeder, 1, double.NaN, 10, 0, 15 + drop, 0);
        Add(Lines, Left, 1, double.NaN, 15, 0, 20, 5);
        Add(Lines, Right, 1, double.NaN, 15, 0, 20, -5);
        Add(Cabinets, Cabinet, 1, double.NaN, 10, 1);
        all.Associations[Id(31)] = new UtilityAssociation(Id(31), AssociationKind.Containment, Cabinets, Cabinet, 0, Devices, Switch, 0, 0, true);
        return all;
    }

    private static readonly UtilityController[] Controllers = [new(Source, 1, 1, "S1", "Source 1")];

    private static HashSet<Guid> Trace(
        TraceType type, UtilitySnapshot snapshot, Guid start, string configuration = "{}", int terminal = 0, UtilityDefinition? definition = null)
    {
        UtilityTopology topology = new(definition ?? Definition(), snapshot);
        using JsonDocument read = JsonDocument.Parse(configuration);
        TraceResult found = UtilityTracer.Run(topology, new TraceRequest
        {
            Type = type, Configuration = TraceConfiguration.Read(read.RootElement.Clone()), Starts = [new TraceLocation(start, terminal, null)],
            Controllers = Controllers,
        });
        return [.. found.Elements.Where(e => e.Element >= 0).Select(e => topology.Elements[e.Element].GlobalId)];
    }

    private const string OpenStops =
        """{"conditionBarriers":[{"name":"Status","type":"networkAttribute","operator":"equal","value":1,"combineUsingOr":false,"isSpecificValue":true}]}""";

    [Fact]
    public void Everything_that_touches_is_connected() =>
        Assert.Superset(new HashSet<Guid> { Source, Main, Switch, Feeder, Left, LoadOne, Right, LoadTwo }, Trace(TraceType.Connected, Snapshot(), LoadOne));

    [Fact]
    public void An_open_switch_stops_a_trace_that_says_so()
    {
        HashSet<Guid> reached = Trace(TraceType.Connected, Snapshot(status: 1), LoadOne, OpenStops);
        Assert.Contains(LoadTwo, reached);
        Assert.Contains(Switch, reached);
        Assert.DoesNotContain(Main, reached);
        Assert.DoesNotContain(Source, reached);
    }

    [Fact]
    public void Upstream_is_the_way_to_the_source_and_downstream_the_way_from_it()
    {
        const string tier = """{"domainNetworkName":"Electric","tierName":"Medium"}""";
        HashSet<Guid> up = Trace(TraceType.Upstream, Snapshot(), LoadOne, tier);
        Assert.Contains(Source, up);
        Assert.DoesNotContain(LoadTwo, up);
        HashSet<Guid> down = Trace(TraceType.Downstream, Snapshot(), Switch, tier, terminal: 3);
        Assert.Contains(LoadOne, down);
        Assert.Contains(LoadTwo, down);
        Assert.DoesNotContain(Source, down);
    }

    [Fact]
    public void A_subnetwork_is_what_its_controller_feeds()
    {
        HashSet<Guid> fed = Trace(TraceType.Subnetwork, Snapshot(status: 1), Source, """{"domainNetworkName":"Electric","tierName":"Medium",""" + OpenStops[1..]);
        Assert.Contains(Main, fed);
        Assert.DoesNotContain(Feeder, fed);
    }

    [Fact]
    public void Lines_that_do_not_meet_do_not_connect()
    {
        HashSet<Guid> reached = Trace(TraceType.Connected, Snapshot(drop: -1), LoadOne);
        Assert.Contains(LoadTwo, reached);
        Assert.DoesNotContain(Feeder, reached);
    }

    [Fact]
    public void A_rule_that_is_missing_is_an_error_and_the_two_are_not_connected()
    {
        RuleSide line = new(Lines, 1, 1, 0);
        UtilityDefinition only = Definition(
            new NetworkRule(NetworkRuleType.JunctionEdge, new RuleSide(Devices, 1, SourceType, 1), line, null),
            new NetworkRule(NetworkRuleType.JunctionEdge, new RuleSide(Devices, 1, SwitchType, 2), line, null),
            new NetworkRule(NetworkRuleType.JunctionEdge, new RuleSide(Devices, 1, SwitchType, 3), line, null),
            new NetworkRule(NetworkRuleType.EdgeJunctionEdge, line, line, new RuleSide(Devices, 1, SwitchType, 1)));
        UtilityTopology topology = new(only, Snapshot());

        // Neither load may take a line; where three lines meet alone, the rule through a junction is enough.
        Assert.Equal(2, topology.Errors.Count(e => e.Code == UtilityErrorCode.NoJunctionEdgeRule));
        Assert.DoesNotContain(topology.Errors, e => e.Code == UtilityErrorCode.NoEdgeRule);
        HashSet<Guid> reached = Trace(TraceType.Connected, Snapshot(), Source, definition: only);
        Assert.Contains(Left, reached);
        Assert.DoesNotContain(LoadOne, reached);
    }

    [Fact]
    public void What_was_validated_is_read_back_as_it_was_and_an_edit_is_the_only_difference()
    {
        UtilitySnapshot before = UtilitySnapshot.Read(Snapshot().Write());
        Assert.Empty(before.Changed(Snapshot()));
        DirtyElement edited = Assert.Single(before.Changed(Snapshot(drop: -1)));
        Assert.Equal(Feeder, edited.GlobalId);
    }

    [Fact]
    public void A_description_is_read_back_as_it_was_written()
    {
        UtilityDefinition it = Definition(new NetworkRule(NetworkRuleType.JunctionEdge, new RuleSide(Devices, 1, 1, 1), new RuleSide(Lines, 1, 1, 0), null));
        Assert.Equal(it.Write(), UtilityDefinition.Read(it.Write()).Write());
    }

    [Fact]
    public void ArcGis_s_data_element_says_the_same_network()
    {
        UtilityDefinition it = Definition();
        using JsonDocument element = JsonDocument.Parse(ArcGisDataElement.Write(it, 500000, DateTimeOffset.UnixEpoch).ToJsonString());
        UtilityDefinition back = ArcGisDataElement.Read(element.RootElement, id => id);
        Assert.Equal(it.Sources.Select(s => (s.SourceId, s.LayerId, s.Usage)).Order(), back.Sources.Select(s => (s.SourceId, s.LayerId, s.Usage)).Order());
        Assert.Equal("Isolating", Assert.Single(back.Source(Devices)!.TypeOf(1, SwitchType)!.Categories));
        Assert.Equal(1, back.Source(Devices)!.TypeOf(1, SwitchType)!.TerminalConfigurationId);
        Assert.Equal("Medium", Assert.Single(back.Tiers).Name);
        Assert.Equal(NetworkAttributeUsage.ShapeLength, back.Attribute("Shape length")!.Usage);

        // ArcGIS Pro 3.7 ends without a word when the document has no property set.
        Assert.Equal("PropertySet", element.RootElement.GetProperty("properties").GetProperty("type").GetString());
    }
}
