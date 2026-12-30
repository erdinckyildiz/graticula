using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Network.Utility;

/// <summary>
/// A network's description in ArcGIS's words: the <c>dataElement</c> of a feature service's <c>queryDataElements</c>, which
/// is how a client learns a network and how a network is brought from one server to another — ADR-370 §5.6.
/// </summary>
public static class ArcGisDataElement
{
    private static readonly (string Name, NetworkUsage Usage)[] Usages =
    [
        ("esriUNFCUTDevice", NetworkUsage.Device), ("esriUNFCUTJunction", NetworkUsage.Junction), ("esriUNFCUTLine", NetworkUsage.Line),
        ("esriUNFCUTAssembly", NetworkUsage.Assembly), ("esriUNFCUTStructureJunction", NetworkUsage.StructureJunction),
        ("esriUNFCUTStructureLine", NetworkUsage.StructureLine), ("esriUNFCUTStructureBoundary", NetworkUsage.StructureBoundary),
        ("esriUNFCUTSubnetLine", NetworkUsage.SubnetLine), ("esriUNFCUTJunctionObject", NetworkUsage.JunctionObject),
        ("esriUNFCUTEdgeObject", NetworkUsage.EdgeObject), ("esriUNFCUTStructureJunctionObject", NetworkUsage.StructureJunctionObject),
        ("esriUNFCUTStructureEdgeObject", NetworkUsage.StructureEdgeObject),
    ];

    private static readonly string[] Roles = ["none", "container", "structure"];

    /// <summary>The part of a network a tier is, kept as one JSON object on the tier.</summary>
    /// <param name="Trace">How its subnetworks are traced when they are updated.</param>
    /// <param name="Controllers">The kinds of device that may control one: group and type.</param>
    /// <param name="Lines">The kinds of line a subnetwork is drawn from; none is every line.</param>
    public sealed record TierRules(JsonElement? Trace, IReadOnlyList<int[]> Controllers, IReadOnlyList<int[]> Lines);

    /// <summary>What a tier says about its subnetworks.</summary>
    /// <param name="tier">The tier.</param>
    /// <returns>It; empty when the tier says nothing.</returns>
    public static TierRules RulesOf(NetworkTier tier)
    {
        ArgumentNullException.ThrowIfNull(tier);

        if (tier.SubnetworkDefinition is not { ValueKind: JsonValueKind.Object } said)
        {
            return new TierRules(null, [], []);
        }

        IReadOnlyList<int[]> Pairs(string name) => said.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(p => p.EnumerateArray().Select(v => v.GetInt32()).ToArray()).Where(p => p.Length == 2)] : [];

        return new TierRules(
            said.TryGetProperty("traceConfiguration", out JsonElement trace) && trace.ValueKind == JsonValueKind.Object ? trace : null,
            Pairs("controllers"), Pairs("lines"));
    }

    /// <summary>Reads a data element.</summary>
    /// <param name="element">The <c>dataElement</c> object.</param>
    /// <param name="layerOf">Which layer here one of the element's layer ids is, or null when it is left out.</param>
    /// <param name="rules">The rows of its rules table, as attributes, when the element's owner sent them.</param>
    /// <returns>The description; its layers' fields are the ones ArcGIS's networks have, by name.</returns>
    /// <exception cref="JsonException">It is not one.</exception>
    public static UtilityDefinition Read(JsonElement element, Func<int, int?> layerOf, IEnumerable<JsonElement>? rules = null)
    {
        ArgumentNullException.ThrowIfNull(layerOf);

        if (element.ValueKind != JsonValueKind.Object || Get(element, "domainNetworks") is not { ValueKind: JsonValueKind.Array } domains)
        {
            throw new JsonException("It has no 'domainNetworks'. Send the 'dataElement' of the utility network's layer, from queryDataElements.");
        }

        List<DomainNetwork> networks = [];
        List<NetworkSource> sources = [];
        List<NetworkTier> tiers = [];
        Dictionary<int, int> sourceOfLayer = [];

        foreach (JsonElement domain in domains.EnumerateArray())
        {
            int id = Whole(domain, "domainNetworkId");
            networks.Add(new DomainNetwork(id, Text(domain, "domainNetworkName") ?? $"Network{id}")
            {
                Alias = Text(domain, "domainNetworkAliasName"), Structure = Flag(domain, "isStructureNetwork"),
                Sink = Text(domain, "subnetworkControllerType")?.Contains("Sink", StringComparison.OrdinalIgnoreCase) == true,
            });

            foreach (JsonElement source in Each(domain, "junctionSources").Concat(Each(domain, "edgeSources")))
            {
                string? said = Text(source, "utilityNetworkFeatureClassUsageType");
                (string Name, NetworkUsage Usage) usage = Usages.FirstOrDefault(u => u.Name.Equals(said, StringComparison.OrdinalIgnoreCase));

                if (usage.Name is null || layerOf(Whole(source, "layerId")) is not { } layer)
                {
                    continue;
                }

                int sourceId = Whole(source, "sourceId");
                sourceOfLayer[Whole(source, "layerId")] = sourceId;


                if (usage.Usage == NetworkUsage.SubnetLine)
                {
                    sources.Add(new NetworkSource(sourceId, layer, usage.Usage) { DomainNetworkId = id });
                    continue;
                }

                sources.Add(new NetworkSource(sourceId, layer, usage.Usage)
                {
                    DomainNetworkId = id, GroupField = "assetgroup", TypeField = Text(source, "assetTypeFieldName")?.ToLowerInvariant() ?? "assettype",
                    PathField = usage.Usage is NetworkUsage.Device or NetworkUsage.JunctionObject ? "terminalconfiguration" : null,
                    FromTerminalField = usage.Usage is NetworkUsage.Line ? "fromdeviceterminal" : null,
                    ToTerminalField = usage.Usage is NetworkUsage.Line ? "todeviceterminal" : null,
                    SubnetworkField = usage.Usage.ToString().StartsWith("Structure", StringComparison.Ordinal) ? null : "subnetworkname",
                    ConnectedField = "isconnected",
                    Groups = [.. Each(source, "assetGroups").Select(g => new AssetGroup(
                        Whole(g, "assetGroupCode"), Text(g, "assetGroupName") ?? string.Empty, [.. Each(g, "assetTypes").Select(TypeOf)]))],
                });
            }

            tiers.AddRange(Each(domain, "tiers").Select(tier => new NetworkTier(
                Whole(tier, "tierID"), Text(tier, "name") ?? "Tier", Whole(tier, "rank"))
            {
                DomainNetworkId = id, Mesh = Text(tier, "tierTopology")?.Contains("Mesh", StringComparison.OrdinalIgnoreCase) == true,
                SubnetworkDefinition = JsonSerializer.SerializeToElement(new JsonObject
                {
                    ["traceConfiguration"] = Get(tier, "updateSubnetworkTraceConfiguration") is { ValueKind: JsonValueKind.Object } trace
                        ? JsonNode.Parse(trace.GetRawText()) : null,
                    ["controllers"] = Pairs(tier, "validSubnetworkControllers"), ["lines"] = Pairs(tier, "aggregatedLinesForSubnetLine"),
                }),
            }));
        }

        List<NetworkRule> read = [];

        foreach (JsonElement row in rules ?? [])
        {
            JsonElement r = Get(row, "attributes") is { ValueKind: JsonValueKind.Object } attributes ? attributes : row;
            RuleSide Side(string which) => new(
                Whole(r, which + "networksourceid"), Whole(r, which + "assetgroup"), Whole(r, which + "assettype"), Whole(r, which + "terminalid"));

            if (Enum.IsDefined((NetworkRuleType)Whole(r, "ruletype")))
            {
                read.Add(new NetworkRule((NetworkRuleType)Whole(r, "ruletype"), Side("from"), Side("to"), Whole(r, "vianetworksourceid") > 0 ? Side("via") : null));
            }
        }

        return new UtilityDefinition
        {
            Name = Text(element, "name") ?? "Network", DomainNetworks = networks, Sources = sources, Tiers = tiers, Rules = read,
            Attributes = [.. Each(element, "networkAttributes").Select(a => AttributeOf(a, sourceOfLayer))],
            TerminalConfigurations = [.. Each(element, "terminalConfigurations").Select(ConfigurationOf)],
        };
    }

    private static AssetType TypeOf(JsonElement t) => new(Whole(t, "assetTypeCode"), Text(t, "assetTypeName") ?? string.Empty)
    {
        TerminalConfigurationId = Whole(t, "terminalConfigurationId"),
        ConnectsAnywhere = Text(t, "connectivityPolicy") == "esriNECPAnyVertex",
        Categories = [.. Each(t, "categories").Select(c => c.ValueKind == JsonValueKind.String ? c.GetString()! : Text(c, "name") ?? string.Empty).Where(c => c.Length > 0)],
        Role = Text(t, "associationRoleType")?.Replace("esriART", string.Empty, StringComparison.Ordinal).ToLowerInvariant() ?? "none",
    };

    private static NetworkValue AttributeOf(JsonElement a, Dictionary<int, int> sourceOfLayer)
    {
        string usage = (Text(a, "usageType") ?? string.Empty).Replace("esriUNAUT", string.Empty, StringComparison.Ordinal);

        return new NetworkValue(Whole(a, "id"), Text(a, "name") ?? "Attribute")
        {
            Whole = Text(a, "dataType") is "esriNADTInteger",
            Usage = Enum.TryParse(usage, true, out NetworkAttributeUsage known) ? known : NetworkAttributeUsage.None,
            Apportionable = Flag(a, "isApportionable"), DomainName = Text(a, "domainName"),
            Substitutes = Text(a, "networkAttributeToSubstitute"),
            Fields =
            [
                .. Each(a, "assignments").Where(x => sourceOfLayer.ContainsKey(Whole(x, "layerId")))
                    .Select(x => (Source: sourceOfLayer[Whole(x, "layerId")], Field: Get(x, "evaluator") is { ValueKind: JsonValueKind.Object } e ? Text(e, "fieldName") : null))
                    .Where(x => x.Field is not null && !x.Field.Contains('(', StringComparison.Ordinal))
                    .Select(x => new AttributeField(x.Source, x.Field!.ToLowerInvariant())),
            ],
        };
    }

    private static TerminalConfiguration ConfigurationOf(JsonElement c) => new(
        Whole(c, "terminalConfigurationId"), Text(c, "terminalConfigurationName") ?? string.Empty,
        Text(c, "traversabilityModel") == "esriUNTMDirectional",
        [.. Each(c, "terminals").Select(t => new Terminal(Whole(t, "terminalId"), Text(t, "terminalName") ?? string.Empty, Flag(t, "isUpstreamTerminal")))])
    {
        DefaultPath = Text(c, "defaultConfiguration"),
        Paths =
        [
            .. Each(c, "validConfigurationPaths").Select(p => new TerminalPath(
                Whole(p, "id"), Text(p, "name") ?? string.Empty,
                Text(p, "name") is "All" ? null : [.. Each(p, "terminalPaths").Select(x => new[] { Whole(x, "fromTerminalId"), Whole(x, "toTerminalId") })])),
        ],
    };

    /// <summary>Writes a network's data element.</summary>
    /// <param name="definition">The network.</param>
    /// <param name="network">The network's own layer id.</param>
    /// <param name="created">When it was made.</param>
    /// <returns>The element, without its extent and spatial reference, which the server adds.</returns>
    public static JsonObject Write(UtilityDefinition definition, int network, DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(definition);
        long made = created.ToUnixTimeMilliseconds();
        JsonArray Of(IEnumerable<JsonNode?> all) => new([.. all]);

        JsonArray domains = Of(definition.DomainNetworks.Select(domain =>
        {
            NetworkSource[] sources = [.. definition.Sources.Where(s => s.DomainNetworkId == domain.Id)];
            NetworkTier[] tiers = [.. definition.Tiers.Where(t => t.DomainNetworkId == domain.Id)];

            return (JsonNode)new JsonObject
            {
                ["creationTime"] = made, ["releaseNumber"] = 1, ["isStructureNetwork"] = domain.Structure, ["domainNetworkId"] = domain.Id,
                ["domainNetworkName"] = domain.Name, ["domainNetworkAliasName"] = domain.Alias ?? domain.Name,
                ["subnetworkLayerId"] = sources.FirstOrDefault(s => s.Usage == NetworkUsage.SubnetLine)?.LayerId ?? -1,
                ["subnetworkLabelFieldName"] = tiers.Length > 0 ? "SUBNETWORKNAME" : string.Empty,
                ["tierDefinition"] = tiers.Length == 0 ? "esriTDNone" : tiers.Any(t => t.Mesh) ? "esriTDHierarchical" : "esriTDPartitioned",
                ["subnetworkControllerType"] = tiers.Length == 0 ? string.Empty : domain.Sink ? "Sink" : "Source",
                ["tierGroups"] = new JsonArray(),
                ["tiers"] = Of(tiers.Select(t => TierOf(t, definition, made))),
                ["junctionSources"] = Of(sources.Where(s => !IsEdge(s)).Select(s => SourceOf(s, made))),
                ["edgeSources"] = Of(sources.Where(IsEdge).Select(s => SourceOf(s, made))),
            };
        }));

        return new JsonObject
        {
            ["name"] = definition.Name, ["creationTime"] = made, ["schemaGeneration"] = 5, ["layerId"] = network, ["userIdentity"] = string.Empty,
            ["minimalDirtyAreaSize"] = 1, ["createDirtyAreaForAnyAttributeUpdate"] = false,
            // Always there, though empty: ArcGIS Pro 3.7 ends without a word when a network's document has none (2026-12-30).
            ["properties"] = new JsonObject { ["type"] = "PropertySet", ["propertySetItems"] = new JsonArray() },
            ["associationSource"] = new JsonObject
            {
                ["sourceId"] = UtilityDefinition.AssociationSource, ["layerId"] = definition.AssociationsLayerId, ["elementType"] = "esriNETEdge",
            },
            ["systemJunctionSource"] = new JsonObject { ["sourceId"] = UtilityDefinition.SystemJunctionSource, ["elementType"] = "esriNETJunction" },
            ["domainNetworks"] = domains,
            ["networkAttributes"] = Of(definition.Attributes.Select(a => AttributeOf(a, definition, made))),
            ["terminalConfigurations"] = Of(definition.TerminalConfigurations.Prepend(UtilityDefinition.OneTerminal).DistinctBy(c => c.Id)
                .Select(c => ConfigurationOf(c, made))),
            ["categories"] = Of(definition.Sources.SelectMany(s => s.Groups).SelectMany(g => g.Types).SelectMany(t => t.Categories)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(c => (JsonNode)new JsonObject { ["creationTime"] = made, ["name"] = c })),
        };
    }

    private static bool IsEdge(NetworkSource s) => s.Usage is NetworkUsage.Line or NetworkUsage.EdgeObject or NetworkUsage.StructureLine or NetworkUsage.SubnetLine or NetworkUsage.StructureEdgeObject;

    private static JsonObject SourceOf(NetworkSource s, long made)
    {
        JsonArray supports = s.Usage == NetworkUsage.SubnetLine ? ["esriNSSPSupportsNone"]
            : ["esriNSSPSupportsContainment", "esriNSSPSupportsCategories", "esriNSSPSupportsNetworkAttributes"];

        if (s.Usage is NetworkUsage.Device or NetworkUsage.JunctionObject)
        {
            supports.Add("esriNSSPSupportsTerminals");
        }

        return new JsonObject
        {
            ["sourceId"] = s.SourceId, ["layerId"] = s.LayerId, ["usesGeometry"] = s.HasGeometry,
            ["shapeType"] = !s.HasGeometry ? "esriGeometryNull" : IsEdge(s) ? "esriGeometryLine"
                : s.Usage == NetworkUsage.StructureBoundary ? "esriGeometryPolygon" : "esriGeometryPoint",
            ["utilityNetworkFeatureClassUsageType"] = Usages.First(u => u.Usage == s.Usage).Name,
            ["assetTypeFieldName"] = (s.TypeField ?? "assettype").ToUpperInvariant(), ["supportedProperties"] = supports,
            ["assetGroups"] = new JsonArray([.. s.Groups.Select(g => (JsonNode)new JsonObject
            {
                ["creationTime"] = made, ["assetGroupCode"] = g.Code, ["assetGroupName"] = g.Name,
                ["assetTypes"] = new JsonArray([.. g.Types.Select(t => (JsonNode)new JsonObject
                {
                    ["creationTime"] = made, ["assetTypeCode"] = t.Code, ["assetTypeName"] = t.Name, ["containmentViewScale"] = 0,
                    ["associationDeleteType"] = "esriADTRestricted",
                    ["associationRoleType"] = "esriART" + (Roles.FirstOrDefault(r => r == t.Role) is { } role ? char.ToUpperInvariant(role[0]) + role[1..] : "None"),
                    ["isTerminalConfigurationSupported"] = s.Usage is NetworkUsage.Device or NetworkUsage.JunctionObject,
                    ["terminalConfigurationId"] = t.TerminalConfigurationId, ["isLinearConnectivityPolicySupported"] = IsEdge(s),
                    ["connectivityPolicy"] = t.ConnectsAnywhere ? "esriNECPAnyVertex" : "esriNECPEndVertex",
                    ["categories"] = new JsonArray([.. t.Categories.Select(c => (JsonNode)c)]), ["splitContent"] = false,
                })]),
            })]),
        };
    }

    private static JsonObject TierOf(NetworkTier t, UtilityDefinition definition, long made)
    {
        TierRules rules = RulesOf(t);
        JsonArray Grouped(IEnumerable<int[]> pairs) => new([.. pairs.GroupBy(p => p[0]).Select(g => (JsonNode)new JsonObject
        {
            ["assetGroupCode"] = g.Key,
            ["assetTypes"] = new JsonArray([.. g.Select(p => (JsonNode)new JsonObject { ["assetTypeCode"] = p[1] })]),
        })]);
        IEnumerable<int[]> All(NetworkUsage usage) => definition.Sources.Where(s => s.DomainNetworkId == t.DomainNetworkId && s.Usage == usage)
            .SelectMany(s => s.Groups.SelectMany(g => g.Types.Select(y => new[] { g.Code, y.Code })));

        return new JsonObject
        {
            ["creationTime"] = made, ["tierID"] = t.Id, ["name"] = t.Name, ["rank"] = t.Rank, ["tierTopology"] = t.Mesh ? "esriTTTMesh" : "esriTTTRadial",
            ["supportDisjointSubnetwork"] = false, ["subnetworkFieldName"] = string.Empty, ["tierGroupName"] = string.Empty,
            ["updateSubnetworkEditModeForDefaultVersion"] = "esriUSEMWithoutEventing", ["updateSubnetworkEditModeForNamedVersion"] = "esriUSEMWithoutEventing",
            ["updateSubnetworkOnStructures"] = false, ["updateSubnetworkOnContainers"] = false, ["updateSubnetworkOnSubnetLines"] = true,
            ["validateLocatability"] = false, ["validDevices"] = Grouped(All(NetworkUsage.Device)), ["validSubnetworkControllers"] = Grouped(rules.Controllers),
            ["validLines"] = Grouped(All(NetworkUsage.Line)), ["validJunctions"] = Grouped(All(NetworkUsage.Junction)),
            ["validJunctionObjects"] = Grouped(All(NetworkUsage.JunctionObject)), ["validJunctionObjectSubnetworkControllers"] = new JsonArray(),
            ["validEdgeObjects"] = Grouped(All(NetworkUsage.EdgeObject)), ["aggregatedLinesForSubnetLine"] = Grouped(rules.Lines),
            ["diagramTemplates"] = new JsonArray(),
            ["updateSubnetworkTraceConfiguration"] = rules.Trace is { } trace ? JsonNode.Parse(trace.GetRawText()) : new JsonObject(),
        };
    }

    private static JsonObject AttributeOf(NetworkValue a, UtilityDefinition definition, long made) => new JsonObject
    {
        ["creationTime"] = made, ["id"] = a.Id, ["name"] = a.Name, ["networkAttributeToSubstitute"] = a.Substitutes ?? string.Empty,
        ["dataType"] = a.Whole ? "esriNADTInteger" : "esriNADTDouble", ["fieldType"] = a.Whole ? "esriFieldTypeInteger" : "esriFieldTypeDouble",
        ["usageType"] = "esriUNAUT" + a.Usage switch
        {
            NetworkAttributeUsage.None => "Unknown", NetworkAttributeUsage.SourceId => "SourceID", NetworkAttributeUsage.TerminalId => "TerminalID",
            _ => a.Usage.ToString(),
        },
        ["isEmbedded"] = false, ["isApportionable"] = a.Apportionable, ["isOverridable"] = false, ["isSubstitution"] = a.Substitutes is not null,
        ["isNullable"] = a.Usage == NetworkAttributeUsage.None, ["domainName"] = a.DomainName ?? string.Empty, ["bitPosition"] = 0, ["bitSize"] = 0,
        ["junctionWeightId"] = (a.Id * 2) - 1, ["edgeWeightId"] = a.Id * 2,
        ["assignments"] = new JsonArray([.. a.Fields.Select(f => (JsonNode)new JsonObject
        {
            ["layerId"] = definition.Source(f.SourceId)?.LayerId, ["networkSourceId"] = f.SourceId,
            ["evaluator"] = new JsonObject { ["fieldName"] = f.Field },
        })]),
    };

    private static JsonObject ConfigurationOf(TerminalConfiguration c, long made) => new JsonObject
    {
        ["creationTime"] = made, ["terminalConfigurationId"] = c.Id, ["terminalConfigurationName"] = c.Name,
        ["traversabilityModel"] = c.Directional ? "esriUNTMDirectional" : "esriUNTMBidirectional",
        ["terminals"] = new JsonArray([.. c.Terminals.Select(t => (JsonNode)new JsonObject
        {
            ["terminalId"] = t.Id, ["terminalName"] = t.Name, ["isUpstreamTerminal"] = t.Upstream,
        })]),
        ["validConfigurationPaths"] = new JsonArray([.. c.Paths.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id, ["name"] = p.Name, ["description"] = p.Name,
            ["terminalPaths"] = new JsonArray([.. (p.Pairs ?? []).Select(x => (JsonNode)new JsonObject { ["fromTerminalId"] = x[0], ["toTerminalId"] = x[1] })]),
        })]),
        ["defaultConfiguration"] = c.DefaultPath ?? "All",
    };

    private static JsonArray Pairs(JsonElement owner, string name) => new([.. Each(owner, name).SelectMany(g =>
        Each(g, "assetTypes").Select(t => (JsonNode)new JsonArray(Whole(g, "assetGroupCode"), Whole(t, "assetTypeCode"))))]);

    private static JsonElement? Get(JsonElement o, string name)
    {
        if (o.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in o.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return p.Value;
                }
            }
        }

        return null;
    }

    private static JsonElement[] Each(JsonElement o, string name) =>
        Get(o, name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];

    private static string? Text(JsonElement o, string name) =>
        Get(o, name) is { ValueKind: JsonValueKind.String } s && !string.IsNullOrWhiteSpace(s.GetString()) ? s.GetString() : null;

    private static bool Flag(JsonElement o, string name) => Get(o, name) is { ValueKind: JsonValueKind.True };

    private static int Whole(JsonElement o, string name) =>
        Get(o, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double d) ? (int)d : 0;
}
