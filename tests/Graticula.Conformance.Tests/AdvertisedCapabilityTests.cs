using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// Every capability flag the layer document publishes, checked against what the server does.
/// </summary>
/// <remarks>
/// <para>
/// <b>[Q-101](../../docs/open-questions.md), and the answer is *generated is right and
/// checked is what we can have*.</b> That row asked whether the capability report is a
/// vocabulary somebody maintains or something derived from the code that implements the
/// keys, and named the failure precisely: <em>a hand-maintained vocabulary drifts from
/// the provider it describes and then lies in exactly the situation it exists to
/// prevent</em>.
/// </para>
/// <para>
/// <b>It had already drifted, and the repository says so in its own words.</b>
/// <c>FeatureServerMetadataWriter</c> carries the note that
/// <c>supportsPagination</c> and <c>supportsOrderBy</c> sat <c>false</c> for weeks while
/// both worked, and the rule adopted afterwards was that <em>changing a flag and
/// changing the parser are the same commit</em>. That is a rule enforced by memory.
/// <c>QueryCapabilityConformanceTests</c> exercises each parameter and reads none of the
/// flags, so a flag flipped in either direction passes every test in this suite.
/// </para>
/// <para>
/// <b>So this file reads the flag and drives the parameter, in both directions.</b> A
/// <c>true</c> flag whose parameter is refused is an over-claim — a button that returns
/// an error. A <c>false</c> flag whose parameter works is an under-claim, which is
/// quieter and not harmless: a client reading <c>supportsPagination=false</c> asks for
/// the whole layer at once or gives up on the large ones.
/// </para>
/// <para>
/// <b>What is not exercised is named rather than omitted.</b> Three keys have no request
/// this suite can drive against an arbitrary layer, and they are listed in
/// <see cref="NotExercised"/> with the reason. A test that silently covered the
/// convenient subset would read as a closed loop and be an open one, which is the defect
/// it exists to prevent.
/// </para>
/// </remarks>
/// <b>In the catalogue walk's collection because it reads a layer other tests reconfigure.</b>
/// [D-180](../../docs/architecture-debt.md) made the capability ceiling reach WFS and WMS, and
/// `CeilingReachesEveryReadFaceTests` sets that ceiling on `GRATICULA_TEST_QUERYABLE` to prove
/// it. Before that change the mutation was invisible to most readers; after it, any class
/// querying the same layer in parallel can be answered **403** and report it as its own
/// defect — which is exactly what a CI run did on 2026-09-02, blaming
/// `supportsQueryWithDistance`. Serialising is the fix the collection already exists for.
[Collection("catalogue walk")]
public sealed class AdvertisedCapabilityTests : ArcGisClient
{
    /// <summary>Which layer to exercise — the same one the query suite uses.</summary>
    public const string LayerVariable = "GRATICULA_TEST_QUERYABLE";

    /// <summary>
    /// The keys this suite cannot drive, and why.
    /// </summary>
    /// <remarks>
    /// <b>Listed so the gap is visible.</b> Each needs a shape of request that depends on
    /// something an arbitrary layer may not have, or on a response this server does not
    /// emit at all. They are the ones to add when the fixture grows, not the ones to
    /// forget.
    /// </remarks>
    private static readonly Dictionary<string, string> NotExercised = new(StringComparer.Ordinal)
    {
        ["supportsReturningGeometryCentroid"] =
            "needs a polygon layer, and the fixture layer's geometry type is not guaranteed",
        ["supportsQueryWithResultType"] =
            "`resultType` changes how a server plans rather than what it returns, so a "
            + "successful response does not distinguish honoured from ignored",
        ["supportsQueryAttachments"] =
            "it names an operation of its own, `queryAttachments`, not a parameter of `query`, and "
            + "the fixture layer may hold no attachments; AttachmentsAreQueriedAndReplacedTests "
            + "drives it on a layer it makes and attaches to",
        // ADR-309 §1: the three flags that follow queryAttachments' own parameters, driven where attachments exist.
        ["supportsQueryAttachmentsCountOnly"] =
            "a parameter of `queryAttachments`, not of `query`, and the fixture layer may hold no attachments; "
            + "QueryAttachmentsBinsAndVersionsTests drives returnCountOnly on a layer it makes and attaches to",
        ["supportsQueryAttachmentsWithReturnUrl"] =
            "a parameter of `queryAttachments`, not of `query`; AttachmentsAreQueriedAndReplacedTests asks for returnUrl",
        ["supportsQueryAttachmentOrderByFields"] =
            "a parameter of `queryAttachments`, not of `query` (D-462); QueryAttachmentsBinsAndVersionsTests orders a layer's "
            + "attachments by it on a layer it makes and attaches to",
        ["supportsTopFeaturesQuery"] =
            "it names an operation of its own, `queryTopFeatures`, not a parameter of `query`; "
            + "QueryTopFeaturesTests drives it against the same layer",
    };

    /// <summary>One key, the request that exercises it, and what the request means.</summary>
    private sealed record Probe(string Key, string Parameters, string Means);

    private async Task<(string Path, string Oid, JsonElement Advanced)> LayerAsync()
    {
        string? name = Environment.GetEnvironmentVariable(LayerVariable);

        Assert.False(
            string.IsNullOrWhiteSpace(name),
            $"{LayerVariable} is not set, so these tests FAIL rather than skip. Name a layer "
            + "with several features.");

        string path = $"/rest/services/{name}/FeatureServer/0";
        JsonElement document = await GetJsonAsync(path);

        Assert.True(
            document.TryGetProperty("advancedQueryCapabilities", out JsonElement advanced),
            "The layer document carries no `advancedQueryCapabilities`, which is where the "
            + "ArcGIS REST specification puts these and where clients read them.");

        return (path, document.GetProperty("objectIdField").GetString()!, advanced.Clone());
    }

    private static IEnumerable<Probe> Probes(string oid) =>
    [
        new(
            "supportsPagination",
            "resultOffset=1&resultRecordCount=1&returnGeometry=false",
            "asking for one feature starting at the second"),

        new(
            "supportsOrderBy",
            $"where=1%3D1&orderByFields={oid}&resultRecordCount=2&returnGeometry=false",
            "asking for features in a stated order"),

        new(
            "supportsStatistics",
            "outStatistics=%5B%7B%22statisticType%22%3A%22count%22%2C%22onStatisticField%22%3A%22"
            + oid + "%22%2C%22outStatisticFieldName%22%3A%22n%22%7D%5D",
            "asking for a count as a statistic"),

        new(
            "supportsDistinct",
            $"returnDistinctValues=true&outFields={oid}&returnGeometry=false",
            "asking for distinct combinations"),

        new(
            "supportsReturningQueryExtent",
            "returnExtentOnly=true",
            "asking for the extent of what matched"),

        new(
            "supportsQueryWithDistance",
            "geometry=%7B%22x%22%3A0%2C%22y%22%3A0%7D&geometryType=esriGeometryPoint"
            + "&spatialRel=esriSpatialRelIntersects&distance=10&units=esriSRUnit_Meter"
            + "&returnGeometry=false&returnCountOnly=true",
            "asking for a buffered spatial search"),

        new(
            "supportsHavingClause",
            "outStatistics=%5B%7B%22statisticType%22%3A%22count%22%2C%22onStatisticField%22%3A%22"
            + oid + "%22%2C%22outStatisticFieldName%22%3A%22n%22%7D%5D&havingClause=COUNT%28" + oid + "%29%3E0",
            "asking to filter grouped rows"),

        // <b>An expression in `outStatistics`, which is what the flag is about.</b> Esri's layer reference
        // ties `supportsSqlExpression` to an expression in outStatistics, groupBy or orderBy, with
        // `onStatisticField: "str_angle*100"` as its example. This probe asked for arithmetic in `where`
        // until 2026-09-23, when ADR-083 put ArcGIS's standardized functions into the where grammar — the
        // probe went green where the flag had not moved, because it had been measuring the wrong thing.
        new(
            "supportsSqlExpression",
            "outStatistics=%5B%7B%22statisticType%22%3A%22avg%22%2C%22onStatisticField%22%3A%22"
            + oid + "%2A100%22%2C%22outStatisticFieldName%22%3A%22a%22%7D%5D",
            "asking for an expression as a statistic's field"),

        // <b>A count of distinct values, the one the query reference documents</b> — `returnCountOnly` with
        // `returnDistinctValues`. It was in NotExercised as *a modifier on outStatistics*, which was a guess at what
        // the undefined flag meant; the ArcGIS gap review read it as this pair (ADR-197 §2, INFERRED).
        new(
            "supportsCountDistinct",
            $"returnCountOnly=true&returnDistinctValues=true&outFields={oid}",
            "asking for the number of distinct values"),

        // <b>The probe carries `statisticParameters`, and it has to.</b> A percentile is the
        // one statistic with an argument of its own: Esri requires the fraction and this server
        // refuses a request without it rather than assuming the median. Written before the
        // capability existed, this probe omitted it -- so the day the flag turned true, the
        // check reported an over-claim against a server that was answering correctly.
        new(
            "supportsPercentileStatistics",
            "outStatistics=%5B%7B%22statisticType%22%3A%22percentile_disc%22%2C"
            + "%22statisticParameters%22%3A%7B%22value%22%3A0.5%7D%2C"
            + "%22onStatisticField%22%3A%22" + oid
            + "%22%2C%22outStatisticFieldName%22%3A%22p%22%7D%5D",
            "asking for a percentile"),

        // ADR-078: true on a hosted layer that keeps its history, and the parameter is refused
        // everywhere else — so the flag and the answer agree on either kind of layer.
        new(
            "supportsQueryWithHistoricMoment",
            "historicMoment=1700000000000&returnCountOnly=true",
            "asking for the layer as it was at a moment"),
    ];

    [Fact]
    public async Task Every_advertised_capability_agrees_with_what_the_server_does()
    {
        (string path, string oid, JsonElement advanced) = await LayerAsync();

        List<string> wrong = [];

        foreach (Probe probe in Probes(oid))
        {
            Assert.True(
                advanced.TryGetProperty(probe.Key, out JsonElement flag),
                $"The layer document does not publish `{probe.Key}`, so a client reading "
                + "advancedQueryCapabilities cannot find out whether it may send it.");

            bool claimed = flag.GetBoolean();
            int status = await StatusOfAsync($"{path}/query?{probe.Parameters}&f=json");

            if (claimed && status != 200)
            {
                wrong.Add(
                    $"`{probe.Key}` is advertised true and {probe.Means} answered {status}. "
                    + "An over-claim puts a button in front of somebody that returns an error.");
            }

            if (!claimed && status == 200)
            {
                wrong.Add(
                    $"`{probe.Key}` is advertised false and {probe.Means} answered 200. Either "
                    + "the flag is stale, or the parameter is being accepted and ignored — and "
                    + "a parameter that is ignored rather than refused is the worse of the two, "
                    + "because the answer looks like it honoured the request.");
            }
        }

        NothingIsWrong(wrong, "capabilities the document and the server disagree about");
    }

    /// <summary>
    /// Fails with every entry on its own line, rather than the first fifty characters of one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Because a CI failure here said almost nothing — 2026-09-02.</b> The run reported
    /// <c>Assert.Empty() Failure: Collection was not empty</c> and then
    /// <c>Collection: ["`supportsQueryWithDistance` is advertised true and"···]</c>. Each of
    /// these entries is a written sentence naming a flag, what was asked, and which of two
    /// things is wrong; xUnit renders a non-empty collection as the first fifty characters of
    /// its first item, so all of it was thrown away — and the run passes locally, which means
    /// the message is the only evidence there is.
    /// </para>
    /// <para>
    /// <b>This is [D-173](../../docs/architecture-debt.md)'s repair reaching a second suite.</b>
    /// The console suite hit the same wall on 2026-08-27 and grew <c>NothingWentWrong</c> for
    /// it; the conformance suite kept <c>Assert.Empty</c> and kept losing the sentence. Fixing
    /// one of the places that carries a behaviour and not the others is
    /// [D-46](../../docs/architecture-debt.md), which is why all three call sites here move
    /// together.
    /// </para>
    /// </remarks>
    /// <param name="found">What went wrong; empty means nothing did.</param>
    /// <param name="what">One line saying what the list is, printed above it.</param>
    private static void NothingIsWrong(List<string> found, string what)
    {
        Assert.True(
            found.Count == 0,
            $"{what} ({found.Count}):\n  " + string.Join("\n  ", found));
    }

    [Fact]
    public async Task The_keys_this_suite_cannot_drive_are_the_ones_it_says_it_cannot()
    {
        // <b>No silent caps.</b> If a key is added to the document and to neither list,
        // this fails — which is the difference between a closed loop and a loop that
        // looks closed. The failure names the key, so whoever added it decides whether
        // it is exercisable rather than inheriting somebody else's silence.
        (_, string oid, JsonElement advanced) = await LayerAsync();

        HashSet<string> accounted = [.. Probes(oid).Select(p => p.Key), .. NotExercised.Keys];
        List<string> unaccounted = [];

        foreach (JsonProperty published in advanced.EnumerateObject())
        {
            if (!accounted.Contains(published.Name))
            {
                unaccounted.Add(published.Name);
            }
        }

        NothingIsWrong(
            unaccounted,
            "keys the document publishes that this suite neither drives nor excuses");

        // And the reverse: a key this suite claims to cover that the document has
        // stopped publishing is a probe testing nothing.
        List<string> gone = [];

        foreach (string key in accounted)
        {
            if (!advanced.TryGetProperty(key, out _))
            {
                gone.Add(key);
            }
        }

        NothingIsWrong(
            gone,
            "keys this suite claims to cover that the document has stopped publishing");
    }
}
