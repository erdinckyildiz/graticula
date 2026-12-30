using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Network.Utility;

/// <summary>What a class of features is in a network — ADR-370 §5.2.</summary>
public enum NetworkUsage
{
    /// <summary>A point that something flows through and that may open, close or feed.</summary>
    Device,

    /// <summary>A point where lines meet.</summary>
    Junction,

    /// <summary>A line that carries the flow.</summary>
    Line,

    /// <summary>A thing that contains others.</summary>
    Assembly,

    /// <summary>A point that carries others: a pole, a manhole.</summary>
    StructureJunction,

    /// <summary>A line that carries others: a duct, a trench.</summary>
    StructureLine,

    /// <summary>An area that carries others: a substation.</summary>
    StructureBoundary,

    /// <summary>The line of a whole subnetwork, which the server writes.</summary>
    SubnetLine,

    /// <summary>A point without a shape, in a table.</summary>
    JunctionObject,

    /// <summary>A line without a shape, in a table.</summary>
    EdgeObject,

    /// <summary>A structure without a shape, in a table: a wall of a manhole, a rack.</summary>
    StructureJunctionObject,

    /// <summary>A structure line without a shape: one duct of a bank.</summary>
    StructureEdgeObject,
}

/// <summary>One kind of feature within a class.</summary>
/// <param name="Code">Its asset type.</param>
/// <param name="Name">Its name.</param>
public sealed record AssetType(int Code, string Name)
{
    /// <summary>The terminals it has; 0 for one.</summary>
    public int TerminalConfigurationId { get; init; }

    /// <summary>Whether a line of it connects along its length, at any vertex, or at its two ends only.</summary>
    public bool ConnectsAnywhere { get; init; }

    /// <summary>What a condition may ask about it: Isolating, Protective, and what else the network names.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary><c>none</c>, <c>container</c> or <c>structure</c>.</summary>
    public string Role { get; init; } = "none";
}

/// <summary>A group of asset types.</summary>
/// <param name="Code">Its code, a subtype's in ArcGIS.</param>
/// <param name="Name">Its name.</param>
/// <param name="Types">Its types.</param>
public sealed record AssetGroup(int Code, string Name, IReadOnlyList<AssetType> Types);

/// <summary>A class of features that takes part in the network.</summary>
/// <param name="SourceId">Its number in the network.</param>
/// <param name="LayerId">Its layer's number in the service.</param>
/// <param name="Usage">What it is.</param>
public sealed record NetworkSource(int SourceId, int LayerId, NetworkUsage Usage)
{
    /// <summary>The domain network it belongs to.</summary>
    public int DomainNetworkId { get; init; } = 1;

    /// <summary>The field that holds the asset group, or null when the class has one.</summary>
    public string? GroupField { get; init; }

    /// <summary>The field that holds the asset type, or null when each group has one.</summary>
    public string? TypeField { get; init; }

    /// <summary>The field that names a feature's terminal path, when its configuration has several.</summary>
    public string? PathField { get; init; }

    /// <summary>The field that says which terminal of a device the line starts at.</summary>
    public string? FromTerminalField { get; init; }

    /// <summary>The field that says which terminal of a device the line ends at.</summary>
    public string? ToTerminalField { get; init; }

    /// <summary>The field that says which way the line flows (1 with its drawing, 2 against, else unknown).</summary>
    public string? FlowField { get; init; }

    /// <summary>The field the server writes a feature's subnetwork into.</summary>
    public string? SubnetworkField { get; init; }

    /// <summary>The field the server writes whether a feature reaches a controller into.</summary>
    public string? ConnectedField { get; init; }

    /// <summary>Its asset groups.</summary>
    public IReadOnlyList<AssetGroup> Groups { get; init; } = [];

    /// <summary>Whether its features are edges of the graph.</summary>
    [JsonIgnore]
    public bool IsEdge => Usage is NetworkUsage.Line or NetworkUsage.EdgeObject;

    /// <summary>Whether its features are junctions of the graph.</summary>
    [JsonIgnore]
    public bool IsJunction => Usage is NetworkUsage.Device or NetworkUsage.Junction or NetworkUsage.JunctionObject;

    /// <summary>Whether a feature of it is somewhere on the map.</summary>
    [JsonIgnore]
    public bool HasGeometry => Usage is not (NetworkUsage.JunctionObject or NetworkUsage.EdgeObject or NetworkUsage.StructureJunctionObject or NetworkUsage.StructureEdgeObject);

    /// <summary>A type of it, or null.</summary>
    /// <param name="group">The group.</param>
    /// <param name="type">The type.</param>
    /// <returns>It.</returns>
    public AssetType? TypeOf(int group, int type) =>
        Groups.FirstOrDefault(g => g.Code == group)?.Types.FirstOrDefault(t => t.Code == type);
}

/// <summary>What an attribute means to the network itself.</summary>
public enum NetworkAttributeUsage
{
    /// <summary>Whatever its fields hold.</summary>
    None,

    /// <summary>The class's number.</summary>
    SourceId,

    /// <summary>The terminal's number.</summary>
    TerminalId,

    /// <summary>The asset group.</summary>
    AssetGroup,

    /// <summary>The asset type.</summary>
    AssetType,

    /// <summary>1 where a subnetwork begins.</summary>
    IsSubnetworkController,

    /// <summary>A controller's tier's rank.</summary>
    TierRank,

    /// <summary>A controller's tier's number.</summary>
    TierName,

    /// <summary>A line's length.</summary>
    ShapeLength,

    /// <summary>Where on a line a segment begins, 0 to 1.</summary>
    PositionFrom,

    /// <summary>Where on a line a segment ends.</summary>
    PositionTo,

    /// <summary>Which way a line flows.</summary>
    FlowDirection,
}

/// <summary>A value every trace may read, whatever class it is on.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
public sealed record NetworkValue(int Id, string Name)
{
    /// <summary>Whether it is a whole number.</summary>
    public bool Whole { get; init; }

    /// <summary>What it means, when the network itself supplies it.</summary>
    public NetworkAttributeUsage Usage { get; init; }

    /// <summary>Whether a part of a line has its share of the value.</summary>
    public bool Apportionable { get; init; }

    /// <summary>The domain whose descriptions its values have, or null.</summary>
    public string? DomainName { get; init; }

    /// <summary>For a substitution: the attribute whose bits it changes.</summary>
    public string? Substitutes { get; init; }

    /// <summary>The field it is read from, by source.</summary>
    public IReadOnlyList<AttributeField> Fields { get; init; } = [];
}

/// <summary>Where an attribute is read from in one class.</summary>
/// <param name="SourceId">The class.</param>
/// <param name="Field">Its field.</param>
public sealed record AttributeField(int SourceId, string Field);

/// <summary>One side of a device.</summary>
/// <param name="Id">Its number, unlike any other terminal's in the network.</param>
/// <param name="Name">Its name.</param>
/// <param name="Upstream">Whether the flow comes in at it.</param>
public sealed record Terminal(int Id, string Name, bool Upstream);

/// <summary>Which terminals reach each other inside a device.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name, which a feature's path field holds.</param>
/// <param name="Pairs">Pairs of terminals; empty for none, null for all.</param>
public sealed record TerminalPath(int Id, string Name, IReadOnlyList<int[]>? Pairs);

/// <summary>The terminals a kind of device has.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
/// <param name="Directional">Whether the flow only passes from an upstream terminal to the others.</param>
/// <param name="Terminals">The terminals.</param>
public sealed record TerminalConfiguration(int Id, string Name, bool Directional, IReadOnlyList<Terminal> Terminals)
{
    /// <summary>The paths a feature may name; empty for all terminals reaching each other.</summary>
    public IReadOnlyList<TerminalPath> Paths { get; init; } = [];

    /// <summary>The path of a feature that names none.</summary>
    public string? DefaultPath { get; init; }
}

/// <summary>A level of the network: what a subnetwork of it is.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
/// <param name="Rank">1 for the first.</param>
public sealed record NetworkTier(int Id, string Name, int Rank)
{
    /// <summary>The domain network it belongs to.</summary>
    public int DomainNetworkId { get; init; } = 1;

    /// <summary>Whether a subnetwork may have more than one path between two points.</summary>
    public bool Mesh { get; init; }

    /// <summary>What stops a subnetwork of it, and what is counted in one: a trace configuration.</summary>
    public JsonElement? SubnetworkDefinition { get; init; }
}

/// <summary>A domain network.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name.</param>
public sealed record DomainNetwork(int Id, string Name)
{
    /// <summary>Its name for people.</summary>
    public string? Alias { get; init; }

    /// <summary>Whether it is the structure network, which carries the others and nothing flows in.</summary>
    public bool Structure { get; init; }

    /// <summary>Whether its controllers are where the flow ends, as a treatment plant is, and not where it begins.</summary>
    public bool Sink { get; init; }
}

/// <summary>What may connect to what.</summary>
public enum NetworkRuleType
{
    /// <summary>Two junctions by an association.</summary>
    JunctionJunction = 1,

    /// <summary>A container and its content.</summary>
    Containment = 2,

    /// <summary>A structure and what it carries.</summary>
    Attachment = 3,

    /// <summary>A junction and a line that ends at it.</summary>
    JunctionEdge = 4,

    /// <summary>Two lines through a junction, or through none.</summary>
    EdgeJunctionEdge = 5,
}

/// <summary>One side of a rule.</summary>
/// <param name="SourceId">The class.</param>
/// <param name="Group">The asset group.</param>
/// <param name="Type">The asset type.</param>
/// <param name="Terminal">The terminal, or 0 for the only one.</param>
public readonly record struct RuleSide(int SourceId, int Group, int Type, int Terminal);

/// <summary>A rule.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="From">One side.</param>
/// <param name="To">The other.</param>
/// <param name="Via">The junction between two lines, or null.</param>
public sealed record NetworkRule(NetworkRuleType Kind, RuleSide From, RuleSide To, RuleSide? Via);

/// <summary>The description of a network: its classes, what its values are, and its tiers and rules — ADR-370 §5.2.</summary>
public sealed record UtilityDefinition
{
    /// <summary>The number a junction the server makes itself is answered under.</summary>
    public const int SystemJunctionSource = 2;

    /// <summary>The number an association is answered under.</summary>
    public const int AssociationSource = 1;

    /// <summary>JSON as the store keeps it and Studio sends it.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Its name.</summary>
    public string Name { get; init; } = "Network";

    /// <summary>Whether it is a trace network: lines and junctions with a direction, without tiers.</summary>
    public bool Trace { get; init; }

    /// <summary>How near two ends are one place, in the layers' units.</summary>
    public double Tolerance { get; init; } = 0.001;

    /// <summary>What its layers are called, by their numbers, for a sentence about a feature; not a part of the description.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<int, string>? LayerNames { get; init; }

    /// <summary>The domain networks.</summary>
    public IReadOnlyList<DomainNetwork> DomainNetworks { get; init; } = [];

    /// <summary>The classes.</summary>
    public IReadOnlyList<NetworkSource> Sources { get; init; } = [];

    /// <summary>The attributes.</summary>
    public IReadOnlyList<NetworkValue> Attributes { get; init; } = [];

    /// <summary>The terminal configurations; one with the number 0 has a single terminal.</summary>
    public IReadOnlyList<TerminalConfiguration> TerminalConfigurations { get; init; } = [];

    /// <summary>The tiers.</summary>
    public IReadOnlyList<NetworkTier> Tiers { get; init; } = [];

    /// <summary>The rules; none of a kind means that everything of that kind may connect.</summary>
    public IReadOnlyList<NetworkRule> Rules { get; init; } = [];

    /// <summary>The layer of the service that holds associations, or null for a trace network.</summary>
    public int? AssociationsLayerId { get; init; }

    /// <summary>The layer that holds subnetworks and their controllers.</summary>
    public int? SubnetworksLayerId { get; init; }

    /// <summary>The layer that holds dirty areas and errors.</summary>
    public int? DirtyAreasLayerId { get; init; }

    /// <summary>The layer that shows the rules, which the server writes from <see cref="Rules"/>.</summary>
    public int? RulesLayerId { get; init; }

    /// <summary>A class, or null.</summary>
    /// <param name="sourceId">Its number.</param>
    /// <returns>It.</returns>
    public NetworkSource? Source(int sourceId) => Sources.FirstOrDefault(s => s.SourceId == sourceId);

    /// <summary>The class of a layer, or null.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>It.</returns>
    public NetworkSource? SourceOfLayer(int layerId) => Sources.FirstOrDefault(s => s.LayerId == layerId);

    /// <summary>An attribute by name, whatever its case, or null.</summary>
    /// <param name="name">The name.</param>
    /// <returns>It.</returns>
    public NetworkValue? Attribute(string? name) => name is null ? null
        : Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A tier by name, or null.</summary>
    /// <param name="domain">Its domain network's name, or null for any.</param>
    /// <param name="name">Its name.</param>
    /// <returns>It.</returns>
    public NetworkTier? Tier(string? domain, string? name) => Tiers.FirstOrDefault(t =>
        t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrEmpty(domain) || DomainNetworks.Any(d => d.Id == t.DomainNetworkId
            && d.Name.Equals(domain, StringComparison.OrdinalIgnoreCase))));

    /// <summary>A terminal configuration: the one with a single terminal when there is no such.</summary>
    /// <param name="id">Its number.</param>
    /// <returns>It.</returns>
    public TerminalConfiguration Terminals(int id) => TerminalConfigurations.FirstOrDefault(t => t.Id == id) ?? OneTerminal;

    /// <summary>One terminal, which every other junction has.</summary>
    public static TerminalConfiguration OneTerminal { get; } = new(0, "Single terminal", false, [new Terminal(1, "Single Terminal", false)]);

    /// <summary>Reads a stored definition.</summary>
    /// <param name="json">It.</param>
    /// <returns>The definition.</returns>
    public static UtilityDefinition Read(string json) =>
        JsonSerializer.Deserialize<UtilityDefinition>(json, Json) ?? throw new JsonException("The network definition is empty.");

    /// <summary>It as the store keeps it.</summary>
    /// <returns>The JSON.</returns>
    public string Write() => JsonSerializer.Serialize(this, Json);
}
