using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Linq;
using Graticula.Api.ArcGis;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// What the caller asked the query response to be.
/// </summary>
/// <remarks>
/// <b>One enum rather than four booleans, because they are exclusive.</b>
/// <c>returnCountOnly</c>, <c>returnIdsOnly</c>, <c>returnExtentOnly</c> and
/// <c>outStatistics</c> each replace the response with something else entirely,
/// and a request carrying two of them is refused unless the specification ranks them —
/// guessing a precedence means answering one question and silently dropping the other,
/// but applying the one that is written down is not a guess.
/// </remarks>
internal enum QueryShape
{
    /// <summary>The features themselves.</summary>
    Features,

    /// <summary>How many matched.</summary>
    Count,

    /// <summary>Their object ids.</summary>
    Ids,

    /// <summary>The box around them, and how many.</summary>
    Extent,

    /// <summary>Computed aggregates instead of features.</summary>
    Statistics,
}

/// <summary>
/// Parses the ArcGIS FeatureServer <c>query</c> parameters we support.
/// </summary>
/// <remarks>
/// <para>
/// ADR-008 §2: a parameter we do not implement is refused with a reason rather
/// than accepted and ignored, because a client that asks for
/// <c>outStatistics</c> and receives features has been lied to.
/// </para>
/// <para>
/// <b>The supported set grew when a real client was pointed at it.</b> The first
/// version refused <c>where</c>, <c>outFields=*</c>, <c>resultOffset</c> and
/// <c>returnCountOnly</c> — all four of which the ArcGIS Maps SDK sends as a
/// matter of course, so it failed on its first request. What follows is the
/// difference between a surface that is defensible on paper and one a client can
/// actually use.
/// </para>
/// <para>
/// <b>Three kinds of parameter live here.</b> Supported ones change the answer.
/// <em>Accepted-and-ignored</em> ones cannot change the answer in a way that
/// loses anything — asking for less precision and getting full precision is not
/// a degradation — and each is listed with why. Refused ones would change the
/// answer and we cannot produce it.
/// </para>
/// </remarks>
internal static class FeatureServerQueryParameters
{
    /// <summary>Parameters that change the answer and that we do not implement.</summary>
    private static readonly string[] RefusedParameters =
    [
        // <b>What is left after 2026-08-15, and each is absent for a reason
        // that is not effort.</b> The rest of this list became implemented that
        // day; these five cannot be implemented without something the product
        // does not have.
        //
        //   gdbVersion            — answered on a service that keeps versions since 2026-12-27 (ADR-369, bound before
        //                           this is read). On any other: ignored on a read since 2026-12-10 (D-463,
        //                           IgnoredParameters), refused on an edit (GdbVersionRefusal).
        //   historicMoment        — answered on a layer that keeps its history since
        //                           2026-09-19 (ADR-078), refused on one that does not.
        //   fullText              — needs a tsvector column and an index nobody
        //                           has asked us to create on their table.
        //   uniqueIds /
        //   returnUniqueIdsOnly   — a 12.1 concept with no counterpart here.
        //
        // <b>Refused when they ask for something, not when they are sent empty or false — the ArcGIS veteran's second
        // review, N3 (2026-10-21).</b> A client that sends ArcGIS's defaults explicitly was refused for asking for
        // exactly what it would get; those three are now AcceptedAtDefault and AcceptedWhenFalse, which refuse the
        // value that would change the answer and pass the one that would not.
    ];

    /// <summary>
    /// Parameters accepted and ignored, with the reason each is harmless.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every entry here is a claim that ignoring it cannot lose data.</b>
    /// Quantization asks for <em>less</em> — coarser coordinates — so ignoring it
    /// returns more than was asked for, which costs bandwidth and never accuracy. If an
    /// entry is ever added whose omission changes an answer, this list has become the
    /// silent degradation ADR-008 §2 forbids.
    /// </para>
    /// <para>
    /// <b>And the entry can rot in the other direction, which nothing was watching
    /// for.</b> On 2026-08-20 three of these sentences were false because the code had
    /// grown past them: <c>maxAllowableOffset</c> said <em>geometry is returned
    /// ungeneralised</em> while the parser had been threading the tolerance into the
    /// query and PostGIS had been generalising — 26.2 MB became 4.8 MB on the same
    /// request; <c>token</c> said <em>authentication is by header</em> while
    /// <c>?token=</c> authenticated on every route; <c>datumTransformation</c> said
    /// <em>no reprojection happens</em> while <c>outSR</c> reprojected.
    /// </para>
    /// <para>
    /// <b>A false entry here is worse than a missing one.</b> Each is logged to the
    /// operator verbatim, so the server was telling whoever read the log that it had
    /// dropped a parameter it had honoured — and a client reading the same claim would
    /// build a workaround for a capability it already had. `maxAllowableOffset` left
    /// this table; the other two kept their key, because <see cref="TryUnknown"/>
    /// refuses anything absent from it, and had their sentence corrected.
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, string> IgnoredParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        // <b>Cache-busters and the caller's language — N3.</b> The JS API 3.x sends `dojo.preventCache`, jQuery `_`, and
        // newer clients `lang`/`locale`; ArcGIS ignores all four, and a Web AppBuilder or jQuery app was refused here on
        // its first query. None names data: a stamp, and the language of messages this server writes in English anyway.
        ["_"] = "a cache-busting stamp that names no data",
        ["dojo.preventCache"] = "a cache-busting stamp that names no data",
        ["lang"] = "the language of the answer's messages, which are written in English; it changes no data",
        ["locale"] = "the language of the answer's messages, which are written in English; it changes no data",

        // Read by the f=pbf path, where coordinates are integers on a grid and this names the grid
        // (ADR-073). A json answer has no grid to apply it to and is written at full precision.
        ["quantizationParameters"] = "honoured for f=pbf; a json answer is written at full precision",

        // <b>Ignored on a read, as ArcGIS ignores it here — D-463, 2026-12-10.</b> The reference says the parameter applies
        // only to a layer whose isDataVersioned is true, so on every other layer the one version there is answers whatever
        // name is sent. A layer of a service that keeps versions was bound to the one named before this (ADR-369). ADR-309 §2 refused a name other than the default until then; a map authored
        // against a versioned service and republished here sends its version on every request. An edit still refuses
        // one (Program.EditParameterRefusal): a read answered from the default loses nothing the layer has, a write
        // aimed elsewhere would land somewhere its client did not mean. INFERRED, ADR-309 §5.2.
        ["gdbVersion"] = "it chooses a version where the service keeps them (isDataVersioned is true); elsewhere the default version is read whatever version is named",

        ["returnExceededLimitFeatures"] = "the transfer limit is reported either way",

        // <b>Accepted when false only until 2026-11-08, and the reason it gave was wrong.</b> It said a curve came back as
        // the vertices that approximate it, but no curve is served at all: WkbReader refuses a curve geometry on read
        // (ADR-005 §3.3c), so every geometry in an answer is already the one a true-curve answer would hold, and true
        // cannot change it. ArcGIS Field Maps sends true on the query that fills a map's task list, and the 400 left the
        // list at "Assigned to me (0)" with the task drawn nowhere.
        ["returnTrueCurves"] = "no layer here serves a curve: a curve geometry is refused on read, so every geometry in "
            + "the answer is the same whether true curves are asked for or not",

        // <b>Refused until 2026-09-13, and it cost a map.</b> The ArcGIS Maps SDK 4.29 loads a
        // point layer in one snapshot request carrying `maxRecordCountFactor=4`; the 400 left the
        // owner looking at 3,405 points that did not draw. The factor only raises the ceiling a
        // server may return up to — it never changes which features match or their order — so
        // holding the ceiling where it is gives a shorter page with exceededTransferLimit set,
        // and a client that reads that pages on. A smaller page, not a different answer.
        ["maxRecordCountFactor"] = "the page ceiling stays at maxRecordCount; a longer request is "
            + "cut there and exceededTransferLimit says so",
        ["cacheHint"] = "nothing is cached yet",
        // <b>Reprojection does happen — measured, `outSR=3857` returns Web Mercator
        // metres — so *no reprojection happens* was false.</b> What is missing is the
        // *choice*: PostGIS picks the transformation for the datum pair and a caller
        // cannot name a different one. That is a real difference of up to a few metres
        // on some pairs, and it belongs in the sentence rather than behind it.
        ["datumTransformation"] = "the transformation for the datum pair is the database's "
            + "default and cannot be chosen; coordinates may differ by a few metres from a "
            + "client that names one",
        // <b>It is not ignored, and saying so was wrong for a day.</b> This read
        // *authentication is by header* until 2026-08-20, and by then `?token=`
        // authenticated on every route — which is what the security gate proved by
        // harvesting a live one from the log. What is true is narrower: the parameter
        // works, the header is preferred, and the value never reaches the log
        // (`QueryRedaction`). Kept in this table only so `TryUnknown` does not refuse
        // the request an Esri client has always sent.
        ["token"] = "the token authenticates; the header form is preferred and the value is "
            + "redacted from the log",
        ["resultType"] = "no result-type specialisation exists",

        // <b>Three a client may send by default and none of which can change this server's answer — V-76, the
        // fourth ArcGIS review.</b> `_ts` is a cache-busting stamp that names no data. `timeReferenceUnknownClient`
        // asks for dates in UTC when a layer has a time zone of its own, and no layer here has one: every date
        // is UTC already. `multipatchOption` shapes multipatch geometry, and no layer here is a multipatch.
        ["_ts"] = "a cache-busting stamp that names no data",
        ["timeReferenceUnknownClient"] = "every date is written in UTC already; no layer here has a time reference of its own",
        ["multipatchOption"] = "no layer here has multipatch geometry",
        ["sqlFormat"] = "no SQL is exposed",

        // Not the query's at all: Jsonp wraps the answer in it on the way out (V-85).
        ["callback"] = "the answer is wrapped in the function it names (JSONP) on the way out; it changes no data",

        // <b>Not a REST parameter at all, and the ArcGIS API for Python sends it on every query.</b>
        // It is the API's own switch — page through on the client until the server stops reporting
        // exceededTransferLimit — and it travels with the request only because the API's query model
        // serialises it. Refusing it meant `FeatureLayer.query()` failed on its defaults (measured
        // 2026-10-14, arcgis 2.4.3). Either value is answered with the same page, and the paging is
        // the client's.
        ["returnAllRecords"] = "the client's own paging switch; the page and exceededTransferLimit are the same either way",
    };

    /// <summary>
    /// Parameters whose <c>false</c> is the answer this server gives anyway, and whose <c>true</c>
    /// would ask for something it does not produce — each with the reason <c>true</c> is refused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Written 2026-09-15, after a review from an ArcGIS user's side.</b> <c>returnZ=false</c>
    /// was refused as a parameter this server did not understand, so a client or a script that
    /// sends the ArcGIS defaults explicitly — <c>returnZ=false&amp;returnM=false</c> — could not
    /// query at all, for asking for exactly what it would have got.
    /// </para>
    /// <para>
    /// <b>Not on <see cref="IgnoredParameters"/>, because <c>true</c> is not harmless.</b> The
    /// geometry writer puts out x and y and nothing else, so a layer whose table carries a Z would
    /// silently lose it to a caller who asked for it — the degradation that table's remarks forbid.
    /// Only the value that cannot change the answer is let through.
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, string> AcceptedWhenFalse = new(StringComparer.OrdinalIgnoreCase)
    {
        // N3: sent false by clients that write out every default.
        ["returnUniqueIdsOnly"] = "unique ids are an ArcGIS 12.1 concept with no counterpart in this server",
        ["applyVCSProjection"] = "no layer here has a vertical coordinate system to project",

        // V-76: the default of each is the answer this server gives; the other value asks for something it does not.
        ["returnQueryGeometry"] = "the query geometry is not echoed back in the answer",
        ["returnGeodetic"] = "geometries are planar in the reference they are served in",
    };

    /// <summary>
    /// Parameters accepted only at their ArcGIS default, each with that default and the reason another value is
    /// refused — V-76.
    /// </summary>
    private static readonly Dictionary<string, (string Default, string Otherwise)> AcceptedAtDefault = new(StringComparer.OrdinalIgnoreCase)
    {
        ["featureEncoding"] = ("esriDefault", "only the default encoding is written; compact geometry is not"),

        // N3: each empty, or at ArcGIS's own default, asks for nothing; given a value, it would change the answer.
        ["text"] = ("", "a literal search on the display field is not implemented; ask for it with where"),
        ["fullText"] = ("", "full-text search needs a tsvector column and an index on your table"),
        ["uniqueIds"] = ("", "unique ids are an ArcGIS 12.1 concept with no counterpart in this server"),
        ["timeRelation"] = ("esriTimeRelationOverlaps", "a time filter here is the overlap of the window and the feature's time"),
        ["outTimeReference"] = ("", "every date is written in UTC; no other time zone is produced"),

        // <b>New at 12.2 for hosted layers, and refused rather than guessed — ADR-309 §3.</b> The public reference names it in
        // the 12.2 list of changes and does not describe its value, its unit or what it adds to the answer, so no behaviour
        // can be implemented from public documentation, and ignoring it would answer a question with a missing column.
        // Sent empty it asks for nothing and is accepted; given a value it is refused here by name instead of falling
        // through to *not a parameter this server understands*, which told a 12.2 client nothing.
        ["outDistance"] = ("", "outDistance is new at ArcGIS Enterprise 12.2 and its output is not described in the public reference, so it is not computed here"),
    };

    /// <summary>Parses, or explains why not.</summary>
    /// <param name="parameters">The query string.</param>
    /// <param name="objectIdColumn">
    /// Always requested, whatever <c>outFields</c> says. An ArcGIS response
    /// whose <c>objectIdFieldName</c> names a field the features do not carry is
    /// one a client cannot page or select against.
    /// </param>
    /// <param name="layerSrid">The layer's SRID, for checking <c>outSR</c>.</param>
    /// <param name="servedWkt">
    /// The written reference the service is served in, when it named one instead of a code —
    /// owner decision 2026-09-06. Used only when the caller asked for no <c>outSR</c> of their
    /// own, for the same reason <paramref name="servedSrid"/> is.
    /// </param>
    /// <param name="servedSrid">
    /// The reference the owning service is served in, or null for the layer's own. It is the
    /// answer when the caller names none, which is what makes it the service's reference rather
    /// than a suggestion.
    /// </param>
    /// <param name="allFields">
    /// Every column, for expanding <c>outFields=*</c>. Taken from the database.
    /// </param>
    /// <param name="query">The parsed query.</param>
    /// <param name="shape">What the caller asked the response to be.</param>
    /// <param name="error">Why it could not be parsed.</param>
    /// <param name="cost">
    /// What one request may cost this layer's service, or null for the server's own
    /// figures (Q-113). Narrows and never widens.
    /// </param>
    /// <param name="serverDefaultRecordCount">
    /// The server's page size, for a service that set none — <c>ServerPageSize</c>, V-70.
    /// </param>
    /// <param name="serverMaximumRecordCount">
    /// The most rows this deployment will return, whatever the caller or the service asks for.
    /// Configurable since 2026-08-19; it was `FeatureQuery.MaximumLimit` and nothing else.
    /// </param>
    /// <param name="timeField">
    /// The column <c>time</c> filters on — the layer's time field — or null for a layer without one,
    /// where <c>time</c> is refused.
    /// </param>
    /// <param name="archived">
    /// Whether the layer keeps its history — ADR-078. <c>historicMoment</c> is answered where it does and
    /// refused where it does not.
    /// </param>
    /// <param name="topFeatures">Whether this is <c>queryTopFeatures</c>, which requires <c>topFilter</c>.</param>
    /// <param name="centroids">Whether the layer reads polygon centroids, so <c>returnCentroid</c> is honoured.</param>
    public static bool TryParse(
        IQueryCollection parameters,
        string objectIdColumn,
        int layerSrid,
        IReadOnlyList<FieldDescription> allFields,
        [NotNullWhen(true)] out FeatureQuery? query,
        out QueryShape shape,
        [NotNullWhen(false)] out string? error,
        ServiceCostCeilings? cost = null,
        int serverDefaultRecordCount = DefaultRecordCount,
        int serverMaximumRecordCount = FeatureQuery.MaximumLimit,
        int? servedSrid = null,
        string? servedWkt = null,
        string? timeField = null,
        bool archived = false,
        bool topFeatures = false,
        bool centroids = false)
    {
        query = null;
        shape = QueryShape.Features;
        error = null;

        foreach (string refused in RefusedParameters)
        {
            if (parameters.ContainsKey(refused))
            {
                error =
                    $"'{refused}' is not supported. It is refused rather than ignored: answering "
                    + "a different question than the one asked would be worse than saying so. "
                    + $"{WhyRefused(refused)}";
                return false;
            }
        }

        // Each step sets `error` on failure. Written as separate statements
        // rather than a chain of ||, because the nullable analysis cannot see
        // through the chain that `error` is non-null when any of them returns
        // false — and silencing it with a ! would be asserting exactly the thing
        // worth having checked.
        if (!TryUnknown(parameters, out error)) { return Fail(out error, error); }
        if (!TryLimit(parameters, cost ?? ServiceCostCeilings.Unset, serverDefaultRecordCount,
                serverMaximumRecordCount,
                out int limit, out error))
        {
            return Fail(out error, error);
        }
        if (!TryOffset(parameters, out int offset, out error)) { return Fail(out error, error); }
        if (!TrySpatial(
                parameters, layerSrid, out SpatialFilter? spatial, out Envelope? box,
                out int? filterSrid, out error))
        {
            return Fail(out error, error);
        }

        if (!TryOutSpatialReference(
                parameters, layerSrid, servedSrid, out int? outSrid, out error))
        {
            return Fail(out error, error);
        }

        // <b>Parsed before the field list, because it decides what the field list is.</b> A distinct
        // query must not carry the object id — see `TryFields` — and until 2026-08-19 this flag was read
        // two hundred lines later, so nothing could act on it in time.
        bool distinct = Flag(parameters, "returnDistinctValues", defaultValue: false);

        if (!TryFields(parameters, objectIdColumn, distinct, allFields,
                out List<string> fields, out error))
        {
            return Fail(out error, error);
        }

        if (!TryWhere(parameters, allFields, out ParsedWhere? where, out error))
        {
            return Fail(out error, error);
        }

        if (!TryTime(parameters, allFields, timeField, ref where, out error))
        {
            return Fail(out error, error);
        }

        if (!TryObjectIds(parameters, out List<long> objectIds, out error))
        {
            return Fail(out error, error);
        }

        if (!TryHistoricMoment(parameters, archived, out DateTimeOffset? moment, out error))
        {
            return Fail(out error, error);
        }

        if (!TryPositiveInt(parameters, "geometryPrecision", out int? precision, out error))
        {
            return Fail(out error, error);
        }

        if (!TryPositiveDouble(parameters, "maxAllowableOffset", out double? tolerance, out error))
        {
            return Fail(out error, error);
        }

        List<GroupExpression> groupExpressions = [];

        if (!TryStatistics(parameters, allFields, out List<StatisticRequest> statistics,
                out List<string> groupBy, out string? having, out error, groupExpressions))
        {
            return Fail(out error, error);
        }

        // queryTopFeatures' topFilter: required there and refused on a plain query, where ArcGIS does not take it.
        TopFilter? top = null;
        string topText = First(parameters, "topFilter");

        if (!topFeatures && topText.Length > 0)
        {
            return Fail(out error, "'topFilter' is queryTopFeatures' parameter; a plain query does not take it.");
        }

        if (topFeatures)
        {
            if (!TryTopFilter(topText, allFields, out top, out string? topError))
            {
                return Fail(out error, topError);
            }
        }

        // Q-109: the having clause, parsed against the layer's fields and the grouping; refused without statistics,
        // which is the only statement it filters.
        ParsedWhere? havingParsed = null;
        if (First(parameters, "havingClause") is { Length: > 0 } havingText)
        {
            if (statistics.Count == 0)
            {
                return Fail(out error,
                    "'havingClause' filters the groups of an 'outStatistics' query, and this query computes none.");
            }

            if (!HavingClause.TryParse(
                    havingText,
                    allFields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Type, StringComparer.OrdinalIgnoreCase),
                    groupBy,
                    LayerDefinition.Quote,
                    out ParsedWhere parsedHaving,
                    out string? havingError))
            {
                return Fail(out error, havingError);
            }

            havingParsed = parsedHaving;
        }

        // <b>After the statistics, because their output names may be ordered by — V-71, the fourth ArcGIS
        // review.</b> "The ten most common values" is a grouped count ordered by the count, and
        // `orderByFields=value DESC` was refused as *not a field of this layer* while both providers already
        // ordered by a statistic's name. The names come from the parsed statistics, which are identifiers
        // checked there, so the whitelist is still the safety.
        if (!TryOrderBy(parameters, allFields, statistics.Select(s => s.OutName),
                out List<Graticula.Features.SortKey> orderBy, out error))
        {
            return Fail(out error, error);
        }

        if (!TryShape(parameters, statistics.Count > 0, out shape, out error))
        {
            return Fail(out error, error);
        }

        // A count or ids asked for beside statistics: the statistics give way, as ArcGIS Server's do (TryShape).
        if (shape is QueryShape.Count or QueryShape.Ids && statistics.Count > 0)
        {
            HashSet<string> named = new(statistics.Select(s => s.OutName), StringComparer.OrdinalIgnoreCase);
            orderBy.RemoveAll(k => named.Contains(k.Field));
            statistics.Clear();
            groupBy.Clear();
            groupExpressions.Clear();
            havingParsed = null;
        }

        if (distinct && Flag(parameters, "returnGeometry", defaultValue: true)
            && parameters.ContainsKey("returnGeometry"))
        {
            error =
                "'returnDistinctValues' needs 'returnGeometry=false'. Two features with identical "
                + "attributes still have different shapes, so distinct rows and returned geometry "
                + "cannot both be honoured — ArcGIS requires the same combination.";
            return false;
        }

        // <b>`returnZ` and `returnM` — ADR-077, step 3.</b> Refused as true until the model could carry them;
        // now a layer whose geometry has an elevation or a measure returns it to a caller who asks.
        GeometryOrdinates keep =
            (Flag(parameters, "returnZ", defaultValue: false) ? GeometryOrdinates.Z : GeometryOrdinates.None)
            | (Flag(parameters, "returnM", defaultValue: false) ? GeometryOrdinates.M : GeometryOrdinates.None);

        // <b>M through a generalization is refused, because PostGIS drops it there and says nothing.</b>
        // Measured 2026-09-16 on PostGIS 3.4.3 / GEOS 3.11.1: ST_SimplifyPreserveTopology and
        // ST_ReducePrecision keep Z and return no M. The owner's rule is that a vertex an operation keeps
        // keeps its M (ADR-077 §5), and a measure that vanished because a map asked for fewer vertices is
        // the silent loss that rule exists to prevent.
        if ((keep & GeometryOrdinates.M) != 0 && (precision is not null || tolerance is not null))
        {
            error = "'returnM=true' is refused with 'maxAllowableOffset' or 'geometryPrecision': simplifying "
                + "or rounding a geometry discards its measures in the database, so the answer would carry no "
                + "M while claiming to. Ask for M without them, or for the generalized shape without M.";
            return false;
        }

        query = new FeatureQuery(
            limit,
            box,
            fields,
            offset,

            // Distinct implies no geometry, and asking for the ids or the count
            // means nobody is going to read a shape.
            includeGeometry: !distinct
                && shape is QueryShape.Features
                && Flag(parameters, "returnGeometry", defaultValue: true),
            orderBy,
            spatial,
            objectIds,
            distinct,
            statistics,
            groupBy,
            having,
            precision,
            tolerance,
            outSrid,
            where,
            filterSrid)
        {
            KeepOrdinates = keep,
            HistoricMoment = moment,
            Having = havingParsed,
            GroupExpressions = groupExpressions,
            Top = top,
            // <b>Answered where the layer can, and still not refused where it cannot</b> — refusing it once broke every
            // polygon layer in the Maps SDK, which sends it whatever the document says. Where a layer says
            // supportsReturningGeometryCentroid false, the client places its own labels.
            ReturnCentroid = centroids && Flag(parameters, "returnCentroid", defaultValue: false),

            // <b>Only when the caller did not name a reference of their own.</b> `outSR` is the
            // client asking for a code; a service served in a written definition still has to
            // honour that, because a client that asked for 4326 and got a national grid has no
            // way to know. The definition governs the default, not the request.
            OutWkt = outSrid is null ? servedWkt : null,
        };

        return true;
    }

    /// <summary>Why a refused parameter is refused, said specifically.</summary>
    private static string WhyRefused(string name) => name switch
    {
        _ => $"'{name}' cannot be answered here.",
    };

    /// <summary>What the caller asked the response to be.</summary>
    private static bool TryShape(
        IQueryCollection parameters, bool statistics, out QueryShape shape, out string? error)
    {
        error = null;
        shape = QueryShape.Features;

        List<string> asked = [];

        if (Flag(parameters, "returnCountOnly", false)) { asked.Add("returnCountOnly"); }
        if (Flag(parameters, "returnIdsOnly", false)) { asked.Add("returnIdsOnly"); }
        if (Flag(parameters, "returnExtentOnly", false)) { asked.Add("returnExtentOnly"); }
        if (statistics) { asked.Add("outStatistics"); }

        // <b>The precedence the specification writes down is applied, and nothing past it.</b>
        // The query reference says of returnCountOnly: *"This option supersedes the
        // returnIdsOnly parameter. If returnCountOnly is true, the response will return both
        // the count and the extent"* — the second half when returnExtentOnly is also true, which
        // is exactly what the Extent shape already answers. Until 2026-09-13 this refused both
        // pairs as a guess it would not make, and it was not a guess: the ArcGIS Maps SDK for
        // JavaScript 4.29 opens every point layer with `returnIdsOnly=true&returnCountOnly=true`,
        // took the 400 as the layer failing, and drew nothing. Found by the owner on the
        // showcase, a GeoParquet point layer with 3,405 points and an empty map; a PostGIS
        // point layer asks the same question. Ids with extent, and statistics with the extent,
        // have no written rank and are still refused.
        //
        // <b>Statistics give way to a count or to ids, as ArcGIS Server's do (observed 2026-12-26).</b>
        // ArcGIS Dashboards asks how many groups a chart has with `returnIdsOnly=true&returnCountOnly=true`
        // beside `outStatistics`, `groupByFieldsForStatistics` and `returnDistinctValues`; refused here, every
        // chart and pie put a 400 in the console. Three hosted layers of a production ArcGIS Enterprise
        // portal answered that query with `{"count": n}`, n the number of distinct values of `outFields`
        // (98, 2,700 and 2,541); `returnCountOnly` with statistics and no distinct values answered the
        // layer's feature count, and `returnIdsOnly` with statistics answered the ids. The statistics were
        // dropped each time, and the caller (`TryParse`) drops them, their grouping and the order by their
        // names, so what is left is the count or the ids ArcGIS gave.
        if (asked.Contains("returnCountOnly") || asked.Contains("returnIdsOnly"))
        {
            asked.Remove("outStatistics");
        }

        if (asked.Contains("returnCountOnly"))
        {
            asked.Remove("returnIdsOnly");

            if (asked.Contains("returnExtentOnly"))
            {
                asked.Remove("returnCountOnly");
            }
        }

        if (asked.Count > 1)
        {
            error =
                $"{string.Join(" and ", asked)} were all asked for, and each replaces the "
                + "response with something different. Ask for one.";
            return false;
        }

        shape = asked.Count == 0 ? QueryShape.Features : asked[0] switch
        {
            "returnCountOnly" => QueryShape.Count,
            "returnIdsOnly" => QueryShape.Ids,
            "returnExtentOnly" => QueryShape.Extent,
            _ => QueryShape.Statistics,
        };

        return true;
    }


    /// <summary>Every parameter this class understands, in any capacity.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "where", "objectIds",
        "geometry", "geometryType", "spatialRel", "relationParam", "distance", "units",
        "inSR", "outSR", "defaultSR",
        "outFields", "orderByFields", "returnGeometry", "returnCentroid",
        "maxAllowableOffset", "geometryPrecision", "returnZ", "returnM",
        "resultRecordCount", "resultOffset",
        "returnCountOnly", "returnIdsOnly", "returnExtentOnly", "returnDistinctValues",
        "outStatistics", "groupByFieldsForStatistics", "havingClause", "topFilter",

        // Checked for its value in `TryUnknown`, which is the one parameter here whose name is
        // always sent and whose value decides whether the answer is the one asked for.
        "f",

        // Filtered on the layer's time field since 2026-09-15, and refused on a layer without one.
        "time",

        // The layer as it was, on a layer that keeps its history — ADR-078 — and refused on one that does not.
        "historicMoment",
    };

    /// <summary>The formats a query is answered in.</summary>
    /// <remarks>
    /// <b>Refused otherwise since 2026-09-15.</b> <c>f</c> sat on the ignored list with the reason
    /// <i>any other format returns json</i>, so <c>f=geojson</c> came back as Esri JSON under
    /// <c>application/json</c> and a caller found out only when its parser did — the silent
    /// substitution the refusal rule above exists to prevent, on the parameter every client sends.
    /// <c>pjson</c> is ArcGIS's pretty-printed JSON, and the same document without the whitespace is
    /// the same answer.
    /// </remarks>
    private static readonly string[] Formats = ["json", "pjson", "html", "pbf", "geojson"];

    /// <summary>Whether <c>f</c> asks for GeoJSON — V-55.</summary>
    /// <param name="parameters">The request's parameters.</param>
    /// <returns>True for <c>f=geojson</c>.</returns>
    internal static bool WantsGeoJson(IQueryCollection parameters) =>
        parameters["f"].Any(value => string.Equals(value?.Trim(), "geojson", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Refuses a parameter this class has never heard of.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The hole this closes.</b> Until now anything absent from the refused
    /// list passed silently, so <c>returnCentroid</c> — which changes what
    /// geometry comes back — was accepted and ignored without anybody deciding
    /// it should be. That is the silent degradation ADR-008 §2 forbids, arrived
    /// at by omission rather than by choice, and it was invisible precisely
    /// because nothing complained.
    /// </para>
    /// <para>
    /// <b>The cost is real and accepted.</b> A client sending a harmless
    /// parameter nobody has catalogued gets refused. That is the trade §2 asks
    /// for: an unknown parameter might change the answer, we cannot know which,
    /// and saying so is better than guessing it did not matter.
    /// </para>
    /// </remarks>
    private static bool TryUnknown(IQueryCollection parameters, out string? error)
    {
        error = null;

        // <b>Every value, not the joined string.</b> A client that repeats `f` — the conformance
        // suite's own helper does — sends `f=json&f=json`, which reads as `json,json` when joined,
        // and the first version of this refused it: CI caught it on 2026-09-15, forty requests
        // later.
        foreach (string? given in parameters["f"])
        {
            string format = (given ?? string.Empty).Trim();

            if (format.Length > 0 && !Formats.Contains(format, StringComparer.OrdinalIgnoreCase))
            {
                error =
                    $"'f={format}' is not produced here: a query is answered as json, geojson, pbf or html "
                    + "(supportedQueryFormats says JSON, geoJSON, PBF). It is refused rather than answered as json, "
                    + "which a client asking for another format would parse as the wrong document.";
                return false;
            }
        }

        foreach (string name in parameters.Keys)
        {
            // <b>Names in any case — N3.</b> ArcGIS reads `Where` as `where`, and so does every value read here (the query
            // collection is case-insensitive); only this list compared them exactly, so `Where=1=1` was refused.
            if (Known.Contains(name)
                || IgnoredParameters.ContainsKey(name)
                || RefusedParameters.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (AcceptedAtDefault.TryGetValue(name, out (string Default, string Otherwise) atDefault))
            {
                string given = parameters[name].ToString().Trim();

                if (given.Length == 0 || string.Equals(given, atDefault.Default, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                error = $"'{name}={given}' is refused: {atDefault.Otherwise}. '{name}={atDefault.Default}' is accepted.";
                return false;
            }

            if (AcceptedWhenFalse.TryGetValue(name, out string? whenTrue))
            {
                string value = parameters[name].ToString().Trim();

                if (value.Length == 0 || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                error = $"'{name}={value}' is refused: {whenTrue}. '{name}=false' is accepted.";
                return false;
            }

            error =
                $"'{name}' is not a parameter this server understands, so it is refused rather "
                + "than ignored: it might change the answer, and assuming it does not is how a "
                + "client comes to be given a different result than the one it asked for. If it "
                + "is harmless, it belongs on the accepted-and-ignored list with a reason.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// <c>time</c>, as a window on the layer's time field, added to <paramref name="where"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Refused for every layer until 2026-09-15</b>, with the reason that no layer declared
    /// timeInfo — which was true of the document and not of the layer, since a time field could be
    /// set for WMS. The layer document now reports that field as <c>timeInfo</c>, and this filters
    /// on it.
    /// </para>
    /// <para>
    /// <b>ArcGIS's shape</b>: epoch milliseconds, one instant or <c>start,end</c>, with
    /// <c>null</c> for an open end. With only a start field a feature is in the window when its
    /// moment is, ends included. Joined to the <c>where</c> as one predicate, so every dialect emits
    /// it from the tree rather than from a second string.
    /// </para>
    /// </remarks>
    private static bool TryTime(
        IQueryCollection parameters,
        IReadOnlyList<FieldDescription> allFields,
        string? timeField,
        ref ParsedWhere? where,
        out string? error)
    {
        error = null;
        string raw = First(parameters, "time");

        if (raw.Length == 0)
        {
            return true;
        }

        // <b>Ignored on a layer without a time field, as ArcGIS ignores it on one that is not time-aware</b> (veteran
        // review V-84, 2026-10-17). A map with a time slider sends it to every layer it draws, so refusing it here
        // blanked the layers that were never about time; the layer's document says no timeInfo, which is how a
        // client knows this one did not filter.
        if (timeField is null)
        {
            return true;
        }

        string[] ends = raw.Split(',', StringSplitOptions.TrimEntries);

        if (ends.Length > 2)
        {
            error = "'time' is one instant or 'start,end' in epoch milliseconds.";
            return false;
        }

        DateTimeOffset? from = null;
        DateTimeOffset? until = null;

        for (int i = 0; i < ends.Length; i++)
        {
            if (ends[i].Length == 0 || ends[i].Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!long.TryParse(ends[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)
                || ms < DateTimeOffset.MinValue.ToUnixTimeMilliseconds()
                || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                error = $"'time' has '{ends[i]}', which is not epoch milliseconds.";
                return false;
            }

            DateTimeOffset moment = DateTimeOffset.FromUnixTimeMilliseconds(ms);

            if (i == 0)
            {
                from = moment;
            }
            else
            {
                until = moment;
            }
        }

        if (ends.Length == 1)
        {
            until = from;
        }

        if (from is { } a && until is { } b && a > b)
        {
            error = "'time' starts after it ends.";
            return false;
        }

        AttributePredicate? window = null;

        if (from is { } start)
        {
            window = new AttributePredicate.Comparison(timeField, ComparisonOperator.GreaterThanOrEqual, start);
        }

        if (until is { } end)
        {
            AttributePredicate upper = new AttributePredicate.Comparison(timeField, ComparisonOperator.LessThanOrEqual, end);
            window = window is null ? upper : new AttributePredicate.Conjunction(window, upper);
        }

        if (window is null)
        {
            return true;
        }

        AttributePredicate combined = where is { Predicate: { } asked }
            ? new AttributePredicate.Conjunction(asked, window)
            : window;

        if (!PredicateSql.TryEmit(combined, [.. allFields.Select(f => f.Name)], LayerDefinition.Quote, out ParsedWhere emitted, out error,
                dialect: PredicateSql.PostgreSqlFor(allFields, arcGisText: true)))
        {
            return false;
        }

        where = emitted;
        return true;
    }

    /// <summary>Only an envelope is understood as a spatial filter.</summary>
    private static bool TryGeometryType(IQueryCollection parameters, out string? error)
    {
        error = null;

        if (!parameters.TryGetValue("geometryType", out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
        {
            return true;
        }

        if (values[0]!.Equals("esriGeometryEnvelope", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        error =
            $"'geometryType' of '{values[0]}' is not supported as a spatial filter. Only "
            + "esriGeometryEnvelope is, because a bounding box is what the spatial index can "
            + "answer. Filtering by an arbitrary shape needs the geometry engine on the request "
            + "path (ADR-003).";
        return false;
    }

    /// <summary>
    /// Parses <c>orderByFields</c>, which every ArcGIS client sends.
    /// </summary>
    /// <remarks>
    /// <b>Field names are checked against the layer, never passed through.</b>
    /// This is the one place a client-supplied identifier reaches an ORDER BY,
    /// and an identifier cannot be bound as a parameter — so the whitelist is
    /// the safety, exactly as it is for the select list (ADR-008 §4.6).
    /// </remarks>
    private static bool TryOrderBy(
        IQueryCollection parameters,
        IReadOnlyList<FieldDescription> allFields,
        IEnumerable<string> computed,
        out List<Graticula.Features.SortKey> orderBy,
        out string? error)
    {
        orderBy = [];
        error = null;

        if (!parameters.TryGetValue("orderByFields", out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
        {
            return true;
        }

        string[] known = [.. allFields.Select(f => f.Name), .. computed];

        // <b>A group expression is ordered by as written — 2026-11-20 (ADR-083 condition 2).</b> ArcGIS Map Viewer orders a
        // date histogram by the same CASE it groups by; the expression is answered as EXPR_1, EXPR_2… (D-301, D-430), so the text is
        // matched to the group it names, in the order TryStatistics names them, and never passed on.
        Dictionary<string, string> grouped = new(StringComparer.Ordinal);

        if (parameters.TryGetValue("groupByFieldsForStatistics", out Microsoft.Extensions.Primitives.StringValues groups)
            && !string.IsNullOrWhiteSpace(groups[0]))
        {
            HashSet<string> fieldNames = new(allFields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

            foreach (string part in groups[0]!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!fieldNames.Contains(part) && StatisticExpression.IsExpression(part))
                {
                    string name = StatisticExpression.GroupName(grouped.Count + 1);
                    grouped[Spaced(part)] = name;
                    known = [.. known, name];
                }
            }
        }

        foreach (string written in values[0]!.Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clause = written;
            string[] words = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool last = words.Length > 1 && words[^1] is { } tail
                && (tail.Equals("asc", StringComparison.OrdinalIgnoreCase) || tail.Equals("desc", StringComparison.OrdinalIgnoreCase));
            string body = last ? string.Join(' ', words[..^1]) : clause;

            if (grouped.TryGetValue(Spaced(body), out string? expressionName))
            {
                clause = last ? $"{expressionName} {words[^1]}" : expressionName;
            }

            string[] parts = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            bool descending = parts.Length > 1
                && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);

            if (parts.Length > 2
                || (parts.Length == 2 && !descending
                    && !parts[1].Equals("asc", StringComparison.OrdinalIgnoreCase)))
            {
                error = $"'{clause}' is not a field name with an optional ASC or DESC.";
                return false;
            }

            // UPPER(name) and LOWER(name), as ArcGIS Pro orders parcels: the function is ours to write, the field is the layer's.
            string named = parts[0];
            Graticula.Features.TextFold fold = Graticula.Features.TextFold.None;

            if (System.Text.RegularExpressions.Regex.Match(
                    named, @"^(upper|lower)\(([^()]+)\)\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } folded
                && First(parameters, "outStatistics").Length == 0
                && Named([.. allFields.Where(f => f.Type == FieldType.Text).Select(f => f.Name)], folded.Groups[2].Value) is { } text)
            {
                named = text;
                fold = folded.Groups[1].Value.Equals("upper", StringComparison.OrdinalIgnoreCase)
                    ? Graticula.Features.TextFold.Upper : Graticula.Features.TextFold.Lower;
            }

            if (Named(known, named) is not { } column)
            {
                error =
                    $"Cannot order by '{parts[0]}': it is not a field of this layer. Fields come "
                    + "from the database rather than from the request.";
                return false;
            }

            orderBy.Add(new Graticula.Features.SortKey(column, descending, fold));
        }

        return true;
    }

    /// <summary>The name in a list that a request means: as written, or else the one that differs only in case.</summary>
    /// <remarks>
    /// <b>ArcGIS does not tell field names apart by case, and its clients count on it</b>: ArcGIS Pro reads a utility network's
    /// dirty areas by <c>Status</c> and <c>ErrorMessage</c> whatever the layer calls them (measured 2026-12-30). PostgreSQL can
    /// hold two columns that differ only in case, so the name as written is looked for first, and two others are no answer.
    /// </remarks>
    /// <param name="names">The names there are.</param>
    /// <param name="asked">The name in the request.</param>
    /// <returns>The name in the list, or <see langword="null"/>.</returns>
    internal static string? Named(IReadOnlyCollection<string> names, string asked)
    {
        if (names.Contains(asked, StringComparer.Ordinal))
        {
            return asked;
        }

        string[] alike = [.. names.Where(n => n.Equals(asked, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).Take(2)];
        return alike.Length == 1 ? alike[0] : null;
    }

    /// <summary>Text with every run of white space made one space, for matching an expression as written twice.</summary>
    private static string Spaced(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Whether two spatial-reference identifiers name the same system.
    /// </summary>
    /// <remarks>
    /// <b>102100 is not a mistake for 3857 — it is Esri's own code for the same
    /// projection</b>, Web Mercator Auxiliary Sphere, and every ArcGIS client
    /// sends it. Comparing the numbers alone refuses the SDK on every request
    /// against a 3857 layer, which is exactly what happened. 102113 is the older
    /// spelling of the same thing.
    /// </remarks>
    private static bool SameSpatialReference(int a, int b) => Canonical(a) == Canonical(b);

    /// <summary>
    /// Defers to <see cref="ArcGisGeometryReader.Canonical"/>, which is the one implementation.
    /// </summary>
    /// <remarks>
    /// <b>There were two, and one of them was missing the rule.</b> This file canonicalised for `inSR`,
    /// `outSR` and envelope filters; `ArcGisGeometryReader` — which every non-envelope filter and every
    /// `applyEdits` geometry goes through — compared integers, so an ArcGIS client's 102100 was honoured
    /// for a box and refused for a polygon. Found by the independent Correctness gate, 2026-08-19. One
    /// function now, in the layer that reads geometry.
    /// </remarks>
    private static int Canonical(int wkid) => ArcGisGeometryReader.Canonical(wkid);

    /// <summary>Restates a failure so the compiler can see the message is set.</summary>
    private static bool Fail(out string error, string? message)
    {
        error = message ?? "The query could not be parsed.";
        return false;
    }

    /// <summary>The page size a server has before anybody sets one.</summary>
    /// <remarks>
    /// <b>A named constant since Q-113, and it was a literal 1000 inside the parser
    /// before.</b> A number a service can override has to be readable from the place
    /// that overrides it, and a number nobody can find is a number nobody tunes. Since
    /// V-70 (ADR-084) it is the default of the server's page size, which an operator sets
    /// from the console, and ArcGIS Server's own default besides.
    /// </remarks>
    public const int DefaultRecordCount = 1000;

    private static bool TryLimit(
        IQueryCollection parameters,
        ServiceCostCeilings cost,
        int serverDefault,
        int serverCeiling,
        out int limit,
        out string? error)
    {
        // <b>The deployment's ceiling, clamped to the model's own.</b> `FeatureQuery` refuses a limit
        // above `MaximumLimit` outright, so a setting larger than that would surface as a 500 on every
        // query rather than as a configuration error.
        int ceiling = Math.Clamp(serverCeiling, 1, FeatureQuery.MaximumLimit);

        // <b>One number, ArcGIS's `maxRecordCount` — V-70, ADR-084.</b> The page a query
        // naming none gets, and the most any query gets: the service's own when it set one,
        // the server's otherwise, and never above the deployment's ceiling. There was a
        // default page beside a maximum, and a document giving the one over a query answering
        // the other is how a script paging by the document skipped rows.
        int pageSize = cost.PageSize(serverDefault, ceiling);

        limit = pageSize;
        error = null;

        if (!parameters.TryGetValue("resultRecordCount", out Microsoft.Extensions.Primitives.StringValues count)
            || count.Count == 0 || string.IsNullOrWhiteSpace(count[0]))
        {
            return true;
        }

        if (!int.TryParse(count[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit)
            || limit < 1)
        {
            error = "resultRecordCount must be a positive integer.";
            return false;
        }

        // Clamped, not refused: a client asking for everything is asking a
        // reasonable question badly, and exceededTransferLimit is how the
        // response tells them there is more.
        //
        // <b>Clamped by the service's ceiling as well as the server's, and by the
        // smaller of the two</b> — Q-113. A service may ask for less and never for
        // more, or a per-service setting would make the server-wide figure advisory
        // and an operator who lowered it globally would not have lowered it.
        // <b>Three numbers narrow this, and the smallest wins.</b> The caller's request, the
        // service's ceiling (ADR-031, Q-113) and the deployment's — which the owner asked for on
        // 2026-08-19, because a service-by-service setting leaves every newly published service at the
        // model's maximum: *"düşünsene 3 milyonluk record'u olan bir veriye n tane request atıldığını."*
        limit = Math.Min(limit, pageSize);
        return true;
    }

    private static bool TryOffset(IQueryCollection parameters, out int offset, out string? error)
    {
        offset = 0;
        error = null;

        if (!parameters.TryGetValue("resultOffset", out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
        {
            return true;
        }

        if (!int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out offset)
            || offset < 0)
        {
            error = "resultOffset must be a non-negative integer.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// The whole spatial filter: geometry, type, relation, buffer.
    /// </summary>
    /// <param name="parameters">The query string.</param>
    /// <param name="layerSrid">The layer's reference, which the filter must be in.</param>
    /// <param name="spatial">A rich filter, when the request needs one.</param>
    /// <param name="boundingBox">The fast path, when an envelope-intersects will do.</param>
    /// <param name="filterSrid">
    /// The reference the filter is in when it differs from the layer's, so the
    /// provider can transform it; null when they are the same.
    /// </param>
    /// <param name="error">Why it was refused.</param>
    /// <remarks>
    /// <para>
    /// <b>Two outputs, because one of the two cases is worth keeping fast.</b>
    /// An envelope with the default relation and no buffer is the overwhelming
    /// majority of real traffic and compiles to the index operator alone. Every
    /// other combination becomes a <see cref="SpatialFilter"/>. At most one is
    /// ever set.
    /// </para>
    /// <para>
    /// <b><c>inSR</c> must match the layer, still.</b> Reprojecting the filter
    /// would mean transforming the caller's geometry before comparing it, and
    /// the failure when that is skipped is silent — boxes in different units
    /// simply never meet and the answer is zero features with no error, which is
    /// exactly the defect that made every 4326 tile empty (Q-96). Output
    /// reprojection is a different question and is now supported; see
    /// <see cref="TryOutSpatialReference"/>.
    /// </para>
    /// </remarks>
    private static bool TrySpatial(
        IQueryCollection parameters,
        int layerSrid,
        out SpatialFilter? spatial,
        out Envelope? boundingBox,
        out int? filterSrid,
        out string? error)
    {
        spatial = null;
        boundingBox = null;
        filterSrid = null;
        error = null;

        string raw = First(parameters, "geometry");

        if (!TryWkid(parameters, "inSR", out int? inSrid, out error))
        {
            return false;
        }

        inSrid ??= Wkid(First(parameters, "defaultSR"));

        // <b>A differing inSR is accepted and transformed, and until 2026-08-16 it
        // was refused.</b> The refusal's reasoning was sound and its conclusion was
        // not: comparing two references silently yields zero features (Q-96), so
        // something must transform — but declining the request makes the caller do
        // it, and the caller is often an ArcGIS client that cannot. An ArcGIS JS
        // MapView in Web Mercator sends inSR=102100 on every query it issues; a
        // layer stored in EPSG:4326 therefore answered 400 to every such client,
        // whoever wrote it. Registered data makes that unanswerable rather than
        // merely awkward: the table belongs to somebody else and reprojecting it is
        // not ours to require. So the filter is carried with its own reference and
        // ST_Transform brings it to the layer's in the database (ADR-022 §4).
        filterSrid = inSrid is { } given && !SameSpatialReference(given, layerSrid)
            ? given
            : null;

        if (raw.Length == 0)
        {
            // <b>Refused only on unambiguous intent, and the distinction is one
            // the query page forced.</b> An HTML form submits every select it
            // has, so `spatialRel=esriSpatialRelIntersects` arrives on every
            // submission whether or not anybody touched the control — and the
            // first version of this check refused the form's own default query,
            // which is a server refusing a request its own page generated.
            //
            // A distance, a relate pattern, or a relationship that is not the
            // default cannot come from an untouched form. Those still refuse,
            // because ignoring them would answer an unfiltered query for a
            // caller who believes they sent a filter.
            string asked = First(parameters, "spatialRel");

            bool deliberate =
                First(parameters, "distance").Length > 0
                || First(parameters, "relationParam").Length > 0
                || (asked.Length > 0
                    && !asked.Equals("esriSpatialRelIntersects", StringComparison.OrdinalIgnoreCase));

            if (deliberate)
            {
                error =
                    "'spatialRel', 'distance' and 'relationParam' describe how to compare against "
                    + "a filter geometry, and no 'geometry' was given. Send one, or drop them.";
                return false;
            }

            return true;
        }

        if (!TryRelation(parameters, out SpatialRelation relation, out string? pattern, out error))
        {
            return false;
        }

        if (!TryDistance(parameters, layerSrid, out double distance, out error))
        {
            return false;
        }

        string kind = First(parameters, "geometryType");

        // The fast path, and the shape of it is the reason it is worth
        // detecting: a bare envelope-intersects is the index operator alone.
        //
        // <b>`esriSpatialRelEnvelopeIntersects` and `esriSpatialRelIndexIntersects` take it too —
        // [D-265](../../docs/architecture-debt.md).</b> Against an envelope all three relations ask the same
        // question: whether two rectangles meet. Only `esriSpatialRelIntersects` was listed here, so a client
        // asking the cheapest spatial question ArcGIS has fell through to the feature-geometry reader, which
        // refused an envelope in a sentence about rings and paths.
        bool plainEnvelope =
            distance == 0
            && relation is SpatialRelation.Intersects or SpatialRelation.EnvelopeIntersects
                or SpatialRelation.IndexIntersects
            && (kind.Length == 0
                || kind.Equals("esriGeometryEnvelope", StringComparison.OrdinalIgnoreCase));

        if (plainEnvelope
            && TryParseEnvelope(raw, layerSrid, out boundingBox, out int? declaredSrid))
        {
            // The geometry's own reference wins; inSR is the fallback for geometry
            // that does not declare one.
            filterSrid = declaredSrid ?? filterSrid;
            return true;
        }

        if (!TryFilterGeometry(raw, kind, layerSrid, out Geometry? geometry, out error))
        {
            return false;
        }

        spatial = new SpatialFilter(geometry!, relation, pattern, distance);
        return true;
    }

    /// <summary>
    /// The filter geometry, from either the simple syntax or ArcGIS JSON.
    /// </summary>
    /// <remarks>
    /// <b>The comma syntax is only defined for envelopes and points</b>, which is
    /// what the ArcGIS documentation says; everything else must be JSON. A
    /// four-number string with <c>geometryType=esriGeometryPolygon</c> is a
    /// client mistake worth naming rather than guessing at.
    /// </remarks>
    private static bool TryFilterGeometry(
        string raw, string kind, int layerSrid, out Geometry? geometry, out string? error)
    {
        geometry = null;
        error = null;

        bool json = raw.StartsWith('{');

        // <b>An envelope is a filter geometry in every relation, not only in the fast path —
        // [D-265](../../docs/architecture-debt.md).</b> `ArcGisGeometryReader` reads the shapes a feature
        // has, and says so when handed an envelope; an envelope with `esriSpatialRelContains` is a
        // legitimate ArcGIS query, so it becomes the rectangle it describes here rather than a refusal
        // there.
        if (json && TryParseEnvelope(raw, layerSrid, out Envelope? envelope, out _) && envelope is { } rectangle)
        {
            geometry = Rectangle(rectangle);
            return true;
        }

        if (!json)
        {
            string[] parts = raw.Split(',', StringSplitOptions.TrimEntries);

            if (parts.Length == 4
                && (kind.Length == 0
                    || kind.Equals("esriGeometryEnvelope", StringComparison.OrdinalIgnoreCase)))
            {
                if (!TryParseEnvelope(raw, layerSrid, out Envelope? box, out _) || box is null)
                {
                    error = "The envelope must be four numbers: xmin,ymin,xmax,ymax.";
                    return false;
                }

                geometry = Rectangle(box.Value);
                return true;
            }

            if (parts.Length == 2
                && kind.Equals("esriGeometryPoint", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                {
                    error = "A point in the short syntax must be two numbers: x,y.";
                    return false;
                }

                geometry = new Point(x, y);
                return true;
            }

            error =
                $"'geometry' is '{raw}', which is not a shape this server can read. The "
                + "comma-separated form is defined only for an envelope (xmin,ymin,xmax,ymax) and "
                + "a point (x,y); anything else must be ArcGIS geometry JSON.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);

            if (!ArcGisGeometryReader.TryRead(document.RootElement, layerSrid, out geometry, out error))
            {
                return false;
            }

            return true;
        }
        catch (JsonException e)
        {
            error = $"'geometry' is not valid JSON: {e.Message}";
            return false;
        }
    }

    /// <summary>A DE-9IM pattern read from the other geometry's side: rows and columns exchanged.</summary>
    /// <param name="pattern">Nine characters, row by row.</param>
    /// <returns>The transpose.</returns>
    internal static string Transposed(string pattern) =>
        new([pattern[0], pattern[3], pattern[6], pattern[1], pattern[4], pattern[7], pattern[2], pattern[5], pattern[8]]);

    /// <summary>One of ArcGIS's nine relations.</summary>
    private static bool TryRelation(
        IQueryCollection parameters,
        out SpatialRelation relation,
        out string? pattern,
        out string? error)
    {
        relation = SpatialRelation.Intersects;
        pattern = null;
        error = null;

        string raw = First(parameters, "spatialRel");

        if (raw.Length > 0)
        {
            // <b>ArcGIS reads a relation with the query geometry first — V-68, the fourth ArcGIS review.</b>
            // `esriSpatialRelEnum`: *Contains — Query Geometry Contains Target Geometry*; *Within — Query
            // Geometry is Within Target Geometry*. So "the features inside the polygon I drew" is
            // `esriSpatialRelContains`, and it returned the features that contain the polygon instead — every
            // selection-by-shape from Pro, the Maps SDK and Experience Builder came back as the other set,
            // with a 200. `SpatialRelation` keeps the feature on the left, which is what WFS and OGC mean and
            // what the providers compile, so the two are exchanged here, at the ArcGIS face, and nowhere else.
            relation = raw.ToLowerInvariant() switch
            {
                "esrispatialrelintersects" => SpatialRelation.Intersects,
                "esrispatialrelcontains" => SpatialRelation.Within,
                "esrispatialrelcrosses" => SpatialRelation.Crosses,
                "esrispatialrelenvelopeintersects" => SpatialRelation.EnvelopeIntersects,
                "esrispatialrelindexintersects" => SpatialRelation.IndexIntersects,
                "esrispatialreloverlaps" => SpatialRelation.Overlaps,
                "esrispatialreltouches" => SpatialRelation.Touches,
                "esrispatialrelwithin" => SpatialRelation.Contains,
                "esrispatialrelrelation" => SpatialRelation.Relate,
                _ => (SpatialRelation)(-1),
            };

            if ((int)relation < 0)
            {
                error =
                    $"'spatialRel' of '{raw}' is not one of the nine ArcGIS relationships.";
                return false;
            }
        }

        pattern = First(parameters, "relationParam");

        if (relation == SpatialRelation.Relate)
        {
            if (pattern.Length == 0)
            {
                error =
                    "esriSpatialRelRelation needs 'relationParam', a nine-character DE-9IM "
                    + "pattern such as FFFTTT***. Without one there is no relation to test.";
                return false;
            }

            // <b>Checked here because it reaches ST_Relate as a value, and a
            // value is bound — so this is a usefulness check, not a safety
            // one.</b> A malformed pattern would otherwise surface as a database
            // error with our SQL in it.
            if (pattern.Length != 9 || pattern.Any(c => !"012TF*".Contains(c, StringComparison.Ordinal)))
            {
                error =
                    $"'relationParam' must be nine characters from 0 1 2 T F *, and '{pattern}' "
                    + "is not.";
                return false;
            }
        }
        else if (pattern.Length > 0)
        {
            error =
                "'relationParam' only means something with spatialRel=esriSpatialRelRelation. "
                + "Accepting it here would let a caller believe a pattern was applied.";
            return false;
        }

        // <b>And a DE-9IM pattern names the query geometry's rows first, for the same reason</b>, so it is
        // transposed to the feature-first order `ST_Relate(feature, filter, …)` reads: row and column swap,
        // which is what reading the matrix from the other geometry's side is.
        if (relation == SpatialRelation.Relate && pattern.Length == 9)
        {
            pattern = Transposed(pattern);
        }

        if (pattern.Length == 0)
        {
            pattern = null;
        }

        return true;
    }

    /// <summary>
    /// The buffer distance, in metres.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A geographic layer was refused, and now its provider measures on the ellipsoid.</b> A
    /// distance in metres against degrees is not a unit conversion — the number of metres in a
    /// degree of longitude depends on where you are — so there is no factor to apply here. Until
    /// 2026-09-15 that was answered by refusing, which on the showcase refused every *near me*
    /// query against most of its layers, all of them stored in 4326. The provider now casts to
    /// <c>geography</c> for a geographic layer, which is the doing-it-properly this sentence used
    /// to say was missing.
    /// </para>
    /// <para>
    /// <b>And the refusal only ever caught 4326.</b> A layer in any other geographic reference —
    /// 4258, 4674 — was sent the metres as though they were its own units, which is degrees, so a
    /// ten-kilometre search was a ten-thousand-degree one. The provider asks
    /// <c>AxisOrder.IsGeographic</c> rather than comparing with one code.
    /// </para>
    /// </remarks>
    private static bool TryDistance(
        IQueryCollection parameters, int layerSrid, out double distance, out string? error)
    {
        distance = 0;
        error = null;

        string raw = First(parameters, "distance");

        if (raw.Length == 0)
        {
            return true;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || value < 0)
        {
            error = "'distance' must be a non-negative number.";
            return false;
        }

        if (value == 0)
        {
            return true;
        }

        string units = First(parameters, "units");

        double metres = units.ToLowerInvariant() switch
        {
            "" or "esrisrunit_meter" => 1,
            "esrisrunit_foot" => 0.3048,
            "esrisrunit_kilometer" => 1000,
            "esrisrunit_statutemile" => 1609.344,
            "esrisrunit_nauticalmile" => 1852,
            "esrisrunit_usnauticalmile" => 1852,
            _ => double.NaN,
        };

        if (double.IsNaN(metres))
        {
            error =
                $"'units' of '{units}' is not one this server knows. Use esriSRUnit_Meter, "
                + "esriSRUnit_Foot, esriSRUnit_Kilometer, esriSRUnit_StatuteMile, "
                + "esriSRUnit_NauticalMile or esriSRUnit_USNauticalMile.";
            return false;
        }

        // The layer's units are metres for every projected reference this server
        // serves; Web Mercator's are metres that stretch with latitude, which is
        // its own well-known distortion and not something to correct here.
        distance = value * metres;
        return true;
    }

    /// <summary>The output reference, which the database will transform into.</summary>
    /// <remarks>
    /// <b>Three answers in order, and the third is the service's.</b> `outSR` is what this
    /// caller asked for; `defaultSR` is ArcGIS's older spelling of the same request; and when
    /// neither is there, the service's own reference decides — ADR-057 §5c, migration 39. A
    /// service composed from tables stored in three systems answers in one, and *which one* is
    /// a property of the service rather than of whichever table a client happened to open.
    /// <para>
    /// <b>Null still means the layer's own, at both ends.</b> A service that has chosen nothing
    /// leaves `servedSrid` null and this behaves exactly as it did before 2026-09-05; a service
    /// that has chosen the reference its tables are already in collapses to null in the same
    /// comparison an explicit `outSR` does, so it costs no transform.
    /// </para>
    /// </remarks>
    private static bool TryOutSpatialReference(
        IQueryCollection parameters,
        int layerSrid,
        int? servedSrid,
        out int? outSrid,
        out string? error)
    {
        if (!TryWkid(parameters, "outSR", out outSrid, out error))
        {
            return false;
        }

        outSrid ??= Wkid(First(parameters, "defaultSR"));

        // <b>GeoJSON is WGS 84 unless the caller names another reference</b> — RFC 7946, and ArcGIS since
        // 10.8. Ahead of the service's own reference, because that is a default for Esri JSON and a format
        // with a reference of its own has already decided.
        if (WantsGeoJson(parameters))
        {
            outSrid ??= Graticula.Formats.GeoJsonWriter.Srid;
        }

        // <b>And then the service's, which is what makes it the service's reference.</b>
        // Held back for a day on a measurement: with this line alone the document still
        // reported the table's reference and a query answered the service's — 3857 against
        // 4326 on the same layer, a contract the response contradicts. The document moves its
        // extent now (`ServedExtent`), so the two agree and this can be what it was written to
        // be. D-229.
        outSrid ??= servedSrid;

        if (outSrid is { } wanted && SameSpatialReference(wanted, layerSrid))
        {
            // Asking for what it already is costs a transform that changes
            // nothing, and reports a different wkid for identical coordinates.
            outSrid = null;
        }

        return true;
    }

    /// <summary>A wkid parameter, or null when absent.</summary>
    private static bool TryWkid(
        IQueryCollection parameters, string name, out int? wkid, out string? error)
    {
        wkid = null;
        error = null;

        string raw = First(parameters, name);

        if (raw.Length == 0)
        {
            return true;
        }

        // A client may send a bare wkid or a spatial reference object. Both are
        // read; the object form is what the ArcGIS SDK sends.
        if (raw.StartsWith('{'))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(raw);

                foreach (string property in (string[])["latestWkid", "wkid"])
                {
                    if (document.RootElement.TryGetProperty(property, out JsonElement value)
                        && value.TryGetInt32(out int found))
                    {
                        wkid = found;
                        return true;
                    }
                }
            }
            catch (JsonException)
            {
                // Falls through to the message below.
            }

            error = $"'{name}' is an object with no wkid in it.";
            return false;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            error = $"'{name}' must be a numeric wkid or a spatial reference object; '{raw}' is not.";
            return false;
        }

        wkid = parsed;
        return true;
    }

    private static int? Wkid(string raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;

    /// <summary>The attribute predicate, parsed rather than forwarded.</summary>
    /// <remarks>
    /// <para>
    /// <b>A comparison of two literals is answered here, not parsed.</b> The grammar has
    /// no rule for comparing two constants — deliberately, because it is the shape every
    /// injection attempt starts with — and it is also what ArcGIS clients send to mean
    /// *everything* and *nothing*. Recognising the shape here keeps the grammar closed and
    /// the clients working.
    /// </para>
    /// <para>
    /// <b><c>1=0</c> was refused until 2026-08-18, and that was a real gap.</b> Only the
    /// literal <c>1=1</c> was special-cased, so the other half of the same idiom answered
    /// <em>400: '1' is not a field of this layer</em> — and <c>where=1=0</c> is how a
    /// client asks for a layer's schema without its rows, which Esri's own documentation
    /// uses and which is the cheapest possible metadata request. Measured on the running
    /// server before the fix: <c>1=1</c> returned 12 features, <c>1=0</c>, <c>1=2</c> and
    /// <c>1=0&amp;returnCountOnly=true</c> were all refused.
    /// </para>
    /// <para>
    /// <b>Any two integers, compared with <c>=</c>, and nothing else.</b> Not general
    /// constant folding: <c>1&lt;2</c>, <c>'a'='a'</c> and <c>1=1 or 1=1</c> stay refused,
    /// because each one widens the shape the grammar exists to keep closed and none of them
    /// is an idiom a client actually sends. A false constant becomes a predicate no row
    /// satisfies rather than an empty filter, so the layer's fields still come back — which
    /// is the whole point of the request.
    /// </para>
    /// </remarks>
    private static bool TryWhere(
        IQueryCollection parameters,
        IReadOnlyList<FieldDescription> allFields,
        out ParsedWhere? where,
        out string? error)
    {
        where = null;
        error = null;

        string raw = First(parameters, "where").Trim();

        if (raw.Length == 0)
        {
            return true;
        }

        (bool? constant, raw) = Reduce(raw);

        if (constant is { } decided)
        {
            // True is no filter at all. False is a predicate nothing satisfies, expressed
            // with no parameters, so it costs the database a constant-false plan.
            where = decided ? null : Nothing;
            return true;
        }

        // <b>The types as well as the names, so a date literal binds as a date.</b>
        // Q-124: the grammar has no date literal and does not need one, but without
        // knowing which columns hold timestamps the parser bound a quoted date as text
        // and PostgreSQL refused the comparison. The last field wins on a duplicate
        // name, which cannot happen on a real layer and would otherwise throw here.
        Dictionary<string, FieldType> types = new(StringComparer.OrdinalIgnoreCase);

        foreach (FieldDescription field in allFields)
        {
            types[field.Name] = field.Type;
        }

        if (!WhereClause.TryParse(
                raw,
                [.. allFields.Select(f => f.Name)],
                LayerDefinition.Quote,
                out ParsedWhere parsed,
                out error,
                types))
        {
            error = $"'where' could not be parsed. {error}";
            return false;
        }

        where = parsed;
        return true;
    }

    /// <summary>
    /// Whether a where clause is two integers compared, and what it comes to.
    /// </summary>
    /// <param name="raw">The clause as the client sent it.</param>
    /// <returns>
    /// <see langword="true"/> or <see langword="false"/> for a constant comparison,
    /// <see langword="null"/> when it is something the grammar should look at.
    /// </returns>
    /// <remarks>
    /// <b>Whitespace removed first, then a single <c>=</c> with an integer either side.</b>
    /// That is narrow on purpose: it admits <c>1=1</c>, <c>1=0</c>, <c>1=2</c> and
    /// <c>0=0</c> — every form of the idiom clients use — and admits nothing that could
    /// carry a field, a function, a string, or a second clause.
    /// </remarks>
    private static bool? ConstantPredicate(string raw)
    {
        string tight = raw.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\t", string.Empty, StringComparison.Ordinal);

        int split = tight.IndexOf('=', StringComparison.Ordinal);

        if (split <= 0 || split == tight.Length - 1)
        {
            return null;
        }

        // One `=` and no other operator, so `1=1=1` and `1=1or1=1` are not this shape.
        if (tight.IndexOf('=', split + 1) >= 0)
        {
            return null;
        }

        return long.TryParse(
                tight[..split], NumberStyles.Integer, CultureInfo.InvariantCulture, out long left)
            && long.TryParse(
                tight[(split + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture,
                out long right)
            ? left == right
            : null;
    }

    /// <summary>The predicate no row satisfies — a false constant, with no parameters.</summary>
    internal static ParsedWhere Nothing { get; } =
        new("false", Array.Empty<object?>(), new AttributePredicate.MatchesNothing());

    /// <summary>
    /// A where clause with the ArcGIS constant idioms answered: <c>true</c> for everything, <c>false</c> for
    /// nothing, or <c>null</c> with the clause the grammar should parse — V-45.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One place, because four entry points take a where clause.</b> The query parameter, a MapServer
    /// <c>layerDefs</c> clause, <c>calculate</c> and <c>validateSQL</c> all hand text to the grammar, and only
    /// the first knew the idiom. <c>calculate</c> was the worst of it: with no <c>where</c> it defaulted to the
    /// literal <c>1=1</c> and handed that to a grammar that refuses it.
    /// </para>
    /// <para>
    /// <b>`(1=1) AND …`, found by the third ArcGIS review.</b> A client that joins a definition expression to a
    /// user's filter writes <c>(1=1) AND (…)</c> or <c>… AND 1=1</c> — Dashboards, Experience Builder's filter
    /// widget and the JS API's expression joining all do — and only the bare comparison was recognised. A constant
    /// conjunct is taken off the front or the back and the rest is parsed as it always was; the grammar stays
    /// closed, which is why this is a string of the same narrow shape and not a rule.
    /// </para>
    /// </remarks>
    /// <param name="raw">The clause as the client sent it.</param>
    /// <returns>What the constants decided, and what is left for the grammar.</returns>
    internal static (bool? Constant, string Clause) Reduce(string raw)
    {
        string rest = WithoutConstantConjuncts(raw ?? string.Empty, out bool nothing);

        if (nothing)
        {
            return (false, string.Empty);
        }

        if (rest.Length == 0)
        {
            return (true, string.Empty);
        }

        return ConstantPredicate(rest) is { } constant ? (constant, string.Empty) : (null, rest);
    }

    /// <summary>A constant comparison, bare or in its own parentheses, as a conjunct.</summary>
    /// <remarks>
    /// <b>Anchored to the clause's start or end and to an <c>AND</c> beside it</b>, so it cannot reach inside a
    /// string: a quoted value that ends in <c>AND 1=1</c> ends in its closing quote, and one that begins with it
    /// begins with its opening quote.
    /// </remarks>
    private static readonly System.Text.RegularExpressions.Regex LeadingConstant = new(
        @"^\s*(?:\(\s*(?<l>\d+)\s*=\s*(?<r>\d+)\s*\)|(?<l>\d+)\s*=\s*(?<r>\d+))\s+AND\s+(?<rest>.+)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly System.Text.RegularExpressions.Regex TrailingConstant = new(
        @"^(?<rest>.+?)\s+AND\s+(?:\(\s*(?<l>\d+)\s*=\s*(?<r>\d+)\s*\)|(?<l>\d+)\s*=\s*(?<r>\d+))\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly System.Text.RegularExpressions.Regex WrappedConstant = new(
        @"^\s*\(\s*(?<l>\d+)\s*=\s*(?<r>\d+)\s*\)\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    /// <summary>Whether a clause has an <c>OR</c> outside every parenthesis and quoted string.</summary>
    /// <param name="clause">The clause.</param>
    /// <returns>True when an OR joins terms at the top level.</returns>
    internal static bool HasTopLevelOr(string clause)
    {
        int depth = 0;
        bool quoted = false;

        for (int i = 0; i < clause.Length; i++)
        {
            char c = clause[i];

            if (c == '\'')
            {
                // A doubled quote inside a string is an escaped quote and leaves it open.
                quoted = !quoted;
                continue;
            }

            if (quoted)
            {
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (depth == 0
                && (c is 'O' or 'o')
                && i + 1 < clause.Length
                && (clause[i + 1] is 'R' or 'r')
                && (i == 0 || !char.IsLetterOrDigit(clause[i - 1]) && clause[i - 1] != '_')
                && (i + 2 == clause.Length || !char.IsLetterOrDigit(clause[i + 2]) && clause[i + 2] != '_'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A where clause with its constant conjuncts taken off — <c>(1=1) AND x</c> is <c>x</c>, and <c>(1=1)</c> is
    /// nothing — V-45.
    /// </summary>
    /// <param name="raw">The clause as the client sent it.</param>
    /// <param name="matchesNothing">Whether a conjunct was a false constant, so no row can match.</param>
    /// <returns>The clause without them; the same string when there were none.</returns>
    internal static string WithoutConstantConjuncts(string raw, out bool matchesNothing)
    {
        matchesNothing = false;
        string clause = raw.Trim();

        for (int rounds = 0; rounds < 8; rounds++)
        {
            System.Text.RegularExpressions.Match wrapped = WrappedConstant.Match(clause);

            if (wrapped.Success)
            {
                // A number too long for a long is not an idiom anybody sends; leave it to the grammar.
                if (!long.TryParse(wrapped.Groups["l"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)
                    || !long.TryParse(wrapped.Groups["r"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r))
                {
                    return clause;
                }

                matchesNothing |= l != r;
                return string.Empty;
            }

            // <b>Not beside an OR — V-65, the fourth ArcGIS review.</b> AND binds tighter than OR, so in
            // `a OR b AND 1=0` the constant is the last term's partner and not the clause's: taking it off the
            // end and deciding *nothing matches* turned 248 rows into an empty answer with a 200. A clause with
            // an OR at its top level is left whole, and the grammar refuses it with a sentence as it did before.
            if (HasTopLevelOr(clause))
            {
                return clause;
            }

            System.Text.RegularExpressions.Match found = LeadingConstant.Match(clause);

            if (!found.Success)
            {
                found = TrailingConstant.Match(clause);
            }

            if (!found.Success
                || !long.TryParse(found.Groups["l"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long left)
                || !long.TryParse(found.Groups["r"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long right))
            {
                return clause;
            }

            matchesNothing |= left != right;
            clause = found.Groups["rest"].Value.Trim();
        }

        return clause;
    }

    /// <summary>A comma-separated list of object ids.</summary>
    private static bool TryObjectIds(
        IQueryCollection parameters, out List<long> ids, out string? error)
    {
        ids = [];
        error = null;

        string raw = First(parameters, "objectIds");

        if (raw.Length == 0)
        {
            return true;
        }

        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
            {
                error =
                    $"'objectIds' must be a comma-separated list of integers, and '{part}' is not "
                    + "one. An object id is an integer by definition (ADR-013 §2a).";
                return false;
            }

            ids.Add(id);
        }

        // Bound, because the list becomes an array parameter and a caller could
        // otherwise post a million of them to build one query.
        if (ids.Count > MaximumObjectIds)
        {
            error =
                $"'objectIds' carries {ids.Count} ids and the limit is {MaximumObjectIds}. Use a "
                + "'where' clause, which the database can index.";
            return false;
        }

        return true;
    }

    /// <summary>How many ids one request may name.</summary>
    /// <remarks>
    /// ArcGIS's own documentation warns that performance drops past a thousand.
    /// Ten times that is generous and still bounded.
    /// </remarks>
    public const int MaximumObjectIds = 10_000;

    /// <summary>
    /// Reads <c>topFilter</c> — <c>{"groupByFields":"a,b","topCount":3,"orderByFields":"c DESC"}</c> — checking every
    /// name against the layer's fields, so nothing the caller wrote reaches SQL but a field this layer has.
    /// </summary>
    private static bool TryTopFilter(
        string text, IReadOnlyList<FieldDescription> allFields, out TopFilter? top, out string? error)
    {
        top = null;
        error = null;

        if (text.Length == 0)
        {
            error = "queryTopFeatures needs 'topFilter': {\"groupByFields\":\"field\",\"topCount\":3,\"orderByFields\":\"field DESC\"}.";
            return false;
        }

        JsonElement root;
        try
        {
            root = JsonDocument.Parse(text).RootElement;
        }
        catch (JsonException e)
        {
            error = $"'topFilter' is not valid JSON: {e.Message}";
            return false;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "'topFilter' is an object with groupByFields, topCount and orderByFields.";
            return false;
        }

        string? Named(string wanted) =>
            allFields.Where(f => string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase)).Select(f => f.Name).FirstOrDefault();

        List<string> groups = [];
        foreach (string part in Text(root, "groupByFields").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Named(part) is not { } field)
            {
                error = $"'topFilter' groups by '{part}', which is not a field of this layer.";
                return false;
            }

            groups.Add(field);
        }

        if (groups.Count == 0)
        {
            error = "'topFilter' needs 'groupByFields': the fields whose values make a group.";
            return false;
        }

        if (!root.TryGetProperty("topCount", out JsonElement countElement)
            || countElement.ValueKind != JsonValueKind.Number
            || !countElement.TryGetInt32(out int count)
            || count < 1 || count > TopFilter.MaximumCount)
        {
            error = $"'topFilter' needs 'topCount', a whole number from 1 to {TopFilter.MaximumCount}.";
            return false;
        }

        List<Graticula.Features.SortKey> order = [];
        foreach (string part in Text(root, "orderByFields").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool descending = words.Length > 1 && string.Equals(words[^1], "DESC", StringComparison.OrdinalIgnoreCase);
            bool ascending = words.Length > 1 && string.Equals(words[^1], "ASC", StringComparison.OrdinalIgnoreCase);

            if (words.Length > 2 || (words.Length == 2 && !descending && !ascending) || Named(words[0]) is not { } field)
            {
                error = $"'topFilter' orders by '{part}', which is not a field of this layer followed by ASC or DESC.";
                return false;
            }

            order.Add(new Graticula.Features.SortKey(field, descending));
        }

        top = new TopFilter(groups, count, order).Validated();
        return true;
    }

    /// <summary>Statistics, their grouping, and the filter over them.</summary>
    private static bool TryStatistics(
        IQueryCollection parameters,
        IReadOnlyList<FieldDescription> allFields,
        out List<StatisticRequest> statistics,
        out List<string> groupBy,
        out string? having,
        out string? error,
        List<GroupExpression>? groupExpressions = null)
    {
        statistics = [];
        groupBy = [];
        having = null;
        error = null;

        string raw = First(parameters, "outStatistics");
        string groups = First(parameters, "groupByFieldsForStatistics");
        // <b>Refused from 2026-08-16 — D-41 — and parsed since the ArcGIS gap review of 2026-10-17 (Q-109).</b>
        // This used to take the caller's text and PostGisFeatureSource appended it to the statement unparsed, so
        // `havingClause` was SQL injection on any layer shared to public. The string `having` stays null for ever;
        // the clause travels as HavingClause's parsed SQL instead, read below once the grouping is known.
        having = null;

        HashSet<string> known = new(allFields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

        foreach (string field in groups.Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // D-301: an expression groups too, answered as EXPR_1, EXPR_2… as ArcGIS's hosted layers answer it (D-430), each parsed and bound by
            // the where grammar with placeholders of its own.
            if (!known.TryGetValue(field, out string? actual) && groupExpressions is not null && StatisticExpression.IsExpression(field))
            {
                if (!StatisticExpression.TryParse(
                        field,
                        allFields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First().Type, StringComparer.OrdinalIgnoreCase),
                        LayerDefinition.Quote,
                        1000 + groupExpressions.Count,
                        out BoundExpression? grouped,
                        out error))
                {
                    error = error!.Replace("'onStatisticField'", "'groupByFieldsForStatistics'", StringComparison.Ordinal);
                    return false;
                }

                groupExpressions.Add(new GroupExpression(StatisticExpression.GroupName(groupExpressions.Count + 1), grouped!));
                continue;
            }

            if (actual is null)
            {
                error = $"'groupByFieldsForStatistics' names '{field}', which is not a field.";
                return false;
            }

            groupBy.Add(actual);
        }

        if (raw.Length == 0)
        {
            if (groupBy.Count > 0 || groupExpressions is { Count: > 0 })
            {
                error =
                    "'groupByFieldsForStatistics' only means something with 'outStatistics'. "
                    + "Without it there is nothing to group.";
                return false;
            }

            return true;
        }

        JsonElement definitions;

        try
        {
            definitions = JsonDocument.Parse(raw).RootElement;
        }
        catch (JsonException e)
        {
            error = $"'outStatistics' is not valid JSON: {e.Message}";
            return false;
        }

        if (definitions.ValueKind != JsonValueKind.Array)
        {
            error = "'outStatistics' must be an array of statistic definitions.";
            return false;
        }

        foreach (JsonElement definition in definitions.EnumerateArray())
        {
            if (!TryStatistic(definition, known, allFields, statistics.Count, out StatisticRequest statistic, out error))
            {
                return false;
            }

            statistics.Add(statistic);
        }

        if (statistics.Count == 0)
        {
            error = "'outStatistics' is empty, so there is nothing to compute.";
            return false;
        }

        return true;
    }

    private static bool TryStatistic(
        JsonElement definition,
        HashSet<string> known,
        IReadOnlyList<FieldDescription> allFields,
        int index,
        out StatisticRequest statistic,
        out string? error)
    {
        statistic = default;
        error = null;

        string type = Text(definition, "statisticType");
        string field = Text(definition, "onStatisticField");
        string outName = Text(definition, "outStatisticFieldName");

        StatisticKind kind = type.ToLowerInvariant() switch
        {
            "count" => StatisticKind.Count,
            "sum" => StatisticKind.Sum,
            "min" => StatisticKind.Min,
            "max" => StatisticKind.Max,
            "avg" => StatisticKind.Avg,
            "stddev" => StatisticKind.StdDev,
            "var" => StatisticKind.Var,
            "percentile_cont" => StatisticKind.PercentileContinuous,
            "percentile_disc" => StatisticKind.PercentileDiscrete,
            _ => (StatisticKind)(-1),
        };

        if ((int)kind < 0)
        {
            error =
                $"'statisticType' of '{type}' is not supported. Use count, sum, min, max, avg, "
                + "stddev, var, percentile_cont or percentile_disc.";
            return false;
        }

        // <b>A percentile carries its own argument, and it is the only statistic that does.</b>
        // Esri puts it in `statisticParameters` with `value` from 0 to 1 and an optional
        // `orderBy`; PostgreSQL takes the same fraction as the function's argument and the
        // column as the ordering. <b>Required rather than defaulted to the median</b>: a
        // percentile with no fraction is a request nobody meant to make, and answering it with
        // the median would be inventing the question.
        double fraction = 0;
        bool descending = false;

        if (kind is StatisticKind.PercentileContinuous or StatisticKind.PercentileDiscrete)
        {
            if (!definition.TryGetProperty("statisticParameters", out JsonElement parameters)
                || parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("value", out JsonElement at)
                || at.ValueKind != JsonValueKind.Number
                || !at.TryGetDouble(out fraction))
            {
                error =
                    $"'{type}' needs 'statisticParameters' with a numeric 'value' — the fraction "
                    + "of the way through the sorted column to read, from 0 to 1. 0.5 is the "
                    + "median.";
                return false;
            }

            if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
            {
                error =
                    $"'statisticParameters.value' is {fraction.ToString(CultureInfo.InvariantCulture)}, "
                    + "and a percentile is a fraction from 0 to 1.";
                return false;
            }

            if (parameters.TryGetProperty("orderBy", out JsonElement order)
                && order.ValueKind == JsonValueKind.String)
            {
                string direction = order.GetString() ?? string.Empty;

                if (direction.Equals("DESC", StringComparison.OrdinalIgnoreCase))
                {
                    descending = true;
                }
                else if (!direction.Equals("ASC", StringComparison.OrdinalIgnoreCase))
                {
                    error =
                        $"'statisticParameters.orderBy' of '{direction}' is neither 'ASC' nor "
                        + "'DESC'.";
                    return false;
                }
            }
        }

        // <b>`count` of `*` is every row, and ArcGIS Pro asks for it first — 2026-10-14.</b> Pro counts a layer it
        // adds with `[{"statisticType":"count","onStatisticField":"*"}]`. It was refused as a field that does not
        // exist, and Pro fell back to `returnCountOnly`, one refused request per layer. A count over a column that
        // cannot be null is a count of rows, and the object id is such a column. A layer with no such column is
        // still refused, with the way round it.
        // `count` of `1` is the same count — ArcGIS Map Viewer's histogram asks it that way (dev, 2026-11-20).
        if (field is "*" or "1" && kind == StatisticKind.Count)
        {
            if (allFields.FirstOrDefault(f => !f.Nullable) is not { Name.Length: > 0 } every)
            {
                error = "'onStatisticField' of '*' counts rows, and this layer has no column that cannot be null to "
                    + "count them by. Ask with 'returnCountOnly=true' instead.";
                return false;
            }

            field = every.Name;
        }

        // <b>An SQL expression — `str_angle*100`, Esri's example — since the ArcGIS gap review of 2026-10-17</b>
        // (supportsSqlExpression). Parsed by the where grammar and bound; it needs a name of the caller's, since there
        // is no field to name the answer after.
        if (!known.Contains(field) && StatisticExpression.IsExpression(field))
        {
            if (outName.Length == 0)
            {
                error = $"'onStatisticField' of '{field}' is an expression, and a statistic over an expression needs an "
                    + "'outStatisticFieldName' to be answered under.";
                return false;
            }

            if (!StatisticExpression.TryParse(
                    field,
                    allFields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Type, StringComparer.OrdinalIgnoreCase),
                    LayerDefinition.Quote,
                    index,
                    out BoundExpression? expression,
                    out error))
            {
                return false;
            }

            // A count, a minimum and a maximum take any value; the rest are arithmetic and need a number.
            if (kind is not (StatisticKind.Count or StatisticKind.Min or StatisticKind.Max)
                && expression!.Kind is ExpressionKind.Text or ExpressionKind.Date or ExpressionKind.Boolean)
            {
                error = $"'{type}' is computed over numbers, and '{field}' is {expression.Kind.ToString().ToLowerInvariant()}.";
                return false;
            }

            if (!IsIdentifier(outName))
            {
                error =
                    $"'outStatisticFieldName' of '{outName}' is not a plain identifier. Use letters, "
                    + "digits and underscores, up to 63 characters.";
                return false;
            }

            statistic = new StatisticRequest(kind, field, outName, fraction, descending, expression);
            return true;
        }

        if (!known.TryGetValue(field, out string? actual))
        {
            error = $"'onStatisticField' names '{field}', which is not a field of this layer.";
            return false;
        }

        if (outName.Length == 0)
        {
            outName = $"{type.ToLowerInvariant()}_{actual}";
        }

        // <b>The output name reaches SQL as an identifier and cannot be bound.</b>
        // Restricted to what an identifier may contain rather than escaped,
        // because a name that needs escaping to be safe is a name worth
        // refusing — ADR-008 §4.6.
        if (!IsIdentifier(outName))
        {
            error =
                $"'outStatisticFieldName' of '{outName}' is not a plain identifier. Use letters, "
                + "digits and underscores, up to 63 characters.";
            return false;
        }

        statistic = new StatisticRequest(kind, actual, outName, fraction, descending);
        return true;
    }

    private static bool IsIdentifier(string name) =>
        name.Length is > 0 and <= 63 && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool TryPositiveInt(
        IQueryCollection parameters, string name, out int? value, out string? error)
    {
        value = null;
        error = null;

        string raw = First(parameters, name);

        if (raw.Length == 0)
        {
            return true;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            || parsed < 0)
        {
            error = $"'{name}' must be a non-negative integer.";
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryPositiveDouble(
        IQueryCollection parameters, string name, out double? value, out string? error)
    {
        value = null;
        error = null;

        string raw = First(parameters, name);

        if (raw.Length == 0)
        {
            return true;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            || parsed < 0)
        {
            error = $"'{name}' must be a non-negative number.";
            return false;
        }

        value = parsed;
        return true;
    }

    /// <summary>
    /// A box as a closed, clockwise polygon.
    /// </summary>
    /// <remarks>
    /// <b>ST_Relate and its siblings compare geometries, and an envelope is not
    /// one.</b> The ring is closed explicitly — the first point repeated as the
    /// last — because a ring that is not closed is not a ring, and the omission
    /// is the kind that produces a PostGIS error a long way from here.
    /// </remarks>
    private static Polygon Rectangle(Envelope box) =>
        new(new LinearRing(XySequence.Wrap(
        [
            box.MinX, box.MinY,
            box.MaxX, box.MinY,
            box.MaxX, box.MaxY,
            box.MinX, box.MaxY,
            box.MinX, box.MinY,
        ])));

    /// <summary>The first value of a parameter, or the empty string.</summary>
    private static string First(IQueryCollection parameters, string name) =>
        parameters.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values)
        && values.Count > 0
            ? (values[0] ?? string.Empty).Trim()
            : string.Empty;

    /// <summary>
    /// Resolves <c>outFields</c>, including the star.
    /// </summary>
    /// <remarks>
    /// <b><c>*</c> was refused until the catalogue could describe columns.</b>
    /// The reason given then — that we could not honestly name types for fields
    /// nobody asked for — stopped being true when <c>DescribeAsync</c> arrived,
    /// and a refusal whose stated reason has expired is just an obstacle.
    /// </remarks>
    private static bool TryFields(
        IQueryCollection parameters,
        string objectIdColumn,
        bool distinct,
        IReadOnlyList<FieldDescription> allFields,
        out List<string> fields,
        out string? error)
    {
        error = null;

        // <b>The object id is in every field list except a distinct one, and leaving it in a distinct
        // one made `returnDistinctValues` a lie.</b> `DISTINCT ON` is built from exactly this list, and
        // an object id is unique per row by definition — so the clause could never remove anything.
        // Measured 2026-08-19 by the independent Correctness gate: `tr_yol` holds 46,041 rows and two
        // distinct values of `sinif`, and a distinct query returned 1,000 rows with
        // `exceededTransferLimit` while `returnCountOnly` said 46,041. Every layer document advertises
        // `supportsDistinct: true`.
        //
        // <b>The sibling case was already right, which is what makes this an oversight rather than a
        // gap.</b> A distinct query with `returnGeometry=true` is refused a few lines above, because
        // *two features with identical attributes still have different shapes*. Two features with
        // identical attributes also have different object ids, and that half was missed.
        fields = distinct ? [] : [objectIdColumn];

        parameters.TryGetValue("outFields", out Microsoft.Extensions.Primitives.StringValues outFields);

        string requested = outFields.Count > 0 ? (outFields[0] ?? string.Empty).Trim() : string.Empty;

        if (requested.Length == 0)
        {
            if (distinct)
            {
                error =
                    "'returnDistinctValues' needs 'outFields'. Distinct over every column of a layer "
                    + "is the layer's own row count with extra steps — ArcGIS asks which columns the "
                    + "combination is over, and so does this.";

                return false;
            }

            return true;
        }

        IEnumerable<string> names = requested == "*"
            ? allFields.Select(f => f.Name)
            : requested.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string[] known = [.. allFields.Select(f => f.Name)];

        foreach (string written in names)
        {
            string name = Named(known, written) ?? written;

            // <b>Skipped because the object id is already in position zero — and it is not, for a
            // distinct query.</b> Getting that wrong produced `distinct on ()` and a PostgreSQL syntax
            // error answered as *a database this server depends on is unreachable*: `outFields=objectid`
            // was the one request where the only column asked for was the one being skipped. Which is
            // the same class of mistake as the defect being fixed — a list assembled in one place and
            // consumed in another — found by asking for the object id on purpose, as a control.
            if (!distinct && string.Equals(name, objectIdColumn, StringComparison.Ordinal))
            {
                continue;
            }

            // Named explicitly and not there. Silently dropping it would give a
            // client a response missing a column it asked for, with nothing to
            // say why.
            if (!known.Contains(name))
            {
                error =
                    $"'{name}' is not a field of this layer. Fields come from the database rather "
                    + "than the request, so a name that is not there cannot be returned.";
                return false;
            }

            // Once, as ArcGIS answers it: two spellings of one field are one field.
            if (!fields.Contains(name, StringComparer.Ordinal))
            {
                fields.Add(name);
            }
        }

        // <b>Belt and braces, because the shape this guards against is unrepresentable in SQL.</b>
        // `distinct on ()` is a syntax error, and a syntax error reaches the caller as *the database is
        // unreachable* — a sentence that sends an operator to look at a database that is working.
        if (fields.Count == 0)
        {
            error =
                "No field survived 'outFields', so there is nothing to return. Name at least one "
                + "column of the layer.";

            return false;
        }

        return true;
    }

    /// <summary>Reads a boolean parameter, tolerating the spellings clients use.</summary>
    private static bool Flag(IQueryCollection parameters, string name, bool defaultValue)
    {
        if (!parameters.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
        {
            return defaultValue;
        }

        string value = values[0]!.Trim();

        return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1"
            || (!value.Equals("false", StringComparison.OrdinalIgnoreCase) && value != "0" && defaultValue);
    }

    /// <summary>
    /// Parses an envelope in either form clients send.
    /// </summary>
    /// <remarks>
    /// The comma-separated form is what a URL-built request uses; the JSON object
    /// is what the ArcGIS SDKs send. Supporting one is a compatibility surface
    /// that works for half of them.
    /// </remarks>
    /// <summary>
    /// <c>historicMoment</c> — the layer as it was at that instant, epoch milliseconds (ADR-078).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Refused on a layer that keeps no history, and it used to be ignored there.</b> Until
    /// 2026-09-19 it sat on the ignored list with <i>"there is no history"</i>, and ignoring it
    /// answered <i>now</i> to a question about <i>then</i> — a different answer, which that list
    /// exists to never contain (ADR-008 §2). A layer document without <c>isDataArchived</c> is the
    /// client's warning; this is the server keeping to it.
    /// </para>
    /// <para>
    /// <b>An empty value is no moment</b>, which is how the query form sends a field left blank.
    /// </para>
    /// </remarks>
    private static bool TryHistoricMoment(
        IQueryCollection parameters, bool archived, out DateTimeOffset? moment, [NotNullWhen(false)] out string? error)
    {
        moment = null;
        error = null;

        string? raw = parameters["historicMoment"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!archived)
        {
            error = "'historicMoment' is refused: this layer does not keep its history (its document says "
                + "isDataArchived=false), so the only answer available is the present, which is not what was asked. "
                + "History is turned on per hosted layer by its owner.";
            return false;
        }

        if (!long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long milliseconds)
            || milliseconds < -62135596800000L || milliseconds > 253402300799999L)
        {
            error = $"'historicMoment' must be milliseconds since 1970-01-01 UTC; '{raw}' is not.";
            return false;
        }

        moment = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        return true;
    }

    private static bool TryParseEnvelope(
        string value, int layerSrid, out Envelope? envelope, out int? declaredSrid)
    {
        envelope = null;
        declaredSrid = null;
        string text = value.Trim();

        if (text.StartsWith('{'))
        {
            try
            {
                using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(text);
                System.Text.Json.JsonElement root = document.RootElement;

                if (!root.TryGetProperty("xmin", out System.Text.Json.JsonElement minX)
                    || !root.TryGetProperty("ymin", out System.Text.Json.JsonElement minY)
                    || !root.TryGetProperty("xmax", out System.Text.Json.JsonElement maxX)
                    || !root.TryGetProperty("ymax", out System.Text.Json.JsonElement maxY))
                {
                    return false;
                }

                // <b>The SDK puts the spatial reference inside the geometry rather
                // than only in inSR, and this is the hot path for it.</b> An
                // ArcGIS JS FeatureLayer drawing itself sends exactly this: an
                // envelope carrying `spatialReference: {wkid: 102100}`, with
                // `inSR` beside it. Refusing it — which this did until 2026-08-16
                // — meant no ArcGIS JS map in Web Mercator could draw a layer
                // stored in EPSG:4326, whoever wrote the client.
                //
                // It is reported rather than rejected, and the geometry's own
                // reference wins over `inSR` when both are present, which is the
                // ArcGIS rule: inSR exists for geometry that does not say.
                if (root.TryGetProperty("spatialReference", out System.Text.Json.JsonElement reference)
                    && reference.TryGetProperty("wkid", out System.Text.Json.JsonElement wkid)
                    && wkid.TryGetInt32(out int declared)
                    && !SameSpatialReference(declared, layerSrid))
                {
                    declaredSrid = declared;
                }

                envelope = new Envelope(
                    minX.GetDouble(), minY.GetDouble(), maxX.GetDouble(), maxY.GetDouble());
                return true;
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
            {
                return false;
            }
        }

        string[] parts = text.Split(',');

        if (parts.Length != 4)
        {
            return false;
        }

        Span<double> ordinates = stackalloc double[4];

        for (int i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out ordinates[i]))
            {
                return false;
            }
        }

        envelope = new Envelope(ordinates[0], ordinates[1], ordinates[2], ordinates[3]);
        return true;
    }

    /// <summary>
    /// Why a <c>gdbVersion</c> is refused on an edit, or null when it names the one version this server has — ADR-309 §2.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Edits only since 2026-12-10 (D-463).</b> The read faces ignore it, as ArcGIS does on a layer that is not
    /// versioned; see the <c>gdbVersion</c> entry of the ignored parameters. What follows is the reasoning that still
    /// holds for a write.
    /// </para>
    /// <para>
    /// <b>Empty, <c>sde.DEFAULT</c> and <c>DEFAULT</c>, in any case, name the default version</b>: ArcGIS's reference gives
    /// <c>SDE.DEFAULT</c> as the example and says the published map's version applies when none is named. A server has no
    /// other version, so the answer for any other name would silently be the default's. The reference says the parameter
    /// applies only where a layer's <c>isDataVersioned</c> is true, which since ADR-369 is a service with versions turned on;
    /// this is asked of the others, where ArcGIS itself would ignore it; refusing is the stricter reading, taken because ignoring a name that is not the default hides a client's
    /// mistake about where its edits or its reads land (INFERRED, ADR-309 §2). One helper so the read and edit faces agree.
    /// </para>
    /// </remarks>
    /// <param name="value">What the caller sent.</param>
    /// <returns>The refusal, or null.</returns>
    internal static string? GdbVersionRefusal(string? value)
    {
        string version = (value ?? string.Empty).Trim();

        if (version.Length == 0
            || string.Equals(version, "sde.DEFAULT", StringComparison.OrdinalIgnoreCase)
            || string.Equals(version, "DEFAULT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"'gdbVersion={version}' is refused: this service keeps no versions, so the answer would be the default "
            + "version's and not the one asked for. Send no gdbVersion, or 'sde.DEFAULT'.";
    }

    /// <summary>Whether a parameter is knowingly ignored, and why.</summary>
    /// <remarks>Exposed so the endpoint can log it rather than leave it invisible.</remarks>
    public static bool IsIgnored(string name, out string reason) =>
        IgnoredParameters.TryGetValue(name, out reason!);

    /// <summary>Every parameter this server knowingly ignores.</summary>
    /// <remarks>
    /// <b>Exposed so a test can walk the list rather than restate it, which is
    /// [D-130](../../docs/architecture-debt.md)'s second check.</b> Three of these
    /// sentences were false on 2026-08-20 because the code had grown past them, and each
    /// is logged to the operator verbatim — so the server was reporting that it had
    /// dropped a parameter it had honoured. A test with the names copied into it would
    /// have the same rot in a second place; walking this collection means adding an entry
    /// adds a case.
    /// </remarks>
    public static IReadOnlyCollection<string> Ignored => IgnoredParameters.Keys;
}
