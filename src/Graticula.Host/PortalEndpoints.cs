using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Routing;

namespace Graticula.Host;

/// <summary>
/// The portal surface an ArcGIS client connects to, at <c>/sharing/rest</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists</b> — [ADR-040](../../docs/adr/ADR-040-the-portal-surface-is-how-arcgis-pro-connects.md).
/// ArcGIS Pro's *New ArcGIS Server* connection never reaches `/rest`: it probes
/// `/admin/generateToken` and then posts a SOAP body to `/services`, and stops
/// there. Its other connection type, *New Portal*, speaks the ArcGIS REST API
/// instead — which is JSON, is publicly documented, and is the road Esri's own
/// users are on. So the browse workflow is served from here rather than by
/// building a SOAP catalogue.
/// </para>
/// <para>
/// <b>An item is a published service and nothing is stored.</b> Its id is the
/// service's own id, its <c>url</c> is the FeatureServer or VectorTileServer
/// address that already answers, and its <c>access</c> is the sharing scope
/// [ADR-018](../../docs/adr/ADR-018-authorization-and-roles.md) already decides.
/// There is no second copy of the catalogue here, so there is nothing for the two
/// to disagree about — which is the property that makes this surface cheap to keep
/// and is the first thing that would be lost if an item ever held state of its own.
/// </para>
/// <para>
/// <b>Since ADR-079 one kind of item does: a saved web map.</b> It is stored in its own
/// table, authoritative for its own owner and scope, and listed here beside the services
/// under the same <see cref="LayerAccess"/> rule — a second source for this listing, which
/// ADR-079 condition 3 says the next item kind must not become a third of.
/// </para>
/// <para>
/// <b>The same filtering as everywhere else.</b> `VisibleAsync` evaluates sharing
/// through <see cref="LayerAccess"/> rather than reimplementing it, so an
/// anonymous caller's search returns what an anonymous caller may see and learns
/// nothing about the rest.
/// </para>
/// </remarks>
internal static partial class PortalEndpoints
{
    /// <summary>Where the surface lives.</summary>
    public const string Path = "/sharing/rest";

    /// <summary>
    /// The version this server reports to a portal client.
    /// </summary>
    /// <remarks>
    /// <b>It is a number a client compares against, not a description of us.</b>
    /// Pro decides which operations to attempt from it, so it names the portal API
    /// level this surface implements rather than the product's own version, which
    /// would mean nothing to the reader.
    /// <para>
    /// <b>ArcGIS Enterprise 12.1's, with the server's 12.1 — owner decision 2026-10-19</b> (<i>"12.1'de kalalım. hem
    /// server hem studio 12.1 olsun"</i>, V-58). Measured that day on two public Enterprise 12.1 portals, whose
    /// <c>/sharing/rest</c> both answer <c>currentVersion "2026.1"</c>, <c>enterpriseVersion "12.1.0"</c>,
    /// <c>enterpriseBuild "786"</c>, and whose hosting servers answer <c>12.1</c>. It was 11.2 for the portal and 12.1
    /// for the server, a pair no Enterprise ever shipped, and 2025.1 / 11.5.0 while Pro published (ADR-191), which
    /// put a server newer than its portal.
    /// </para>
    /// </remarks>
    public const string PortalVersion = "2026.1";

    /// <summary>
    /// The ArcGIS Enterprise release this server answers as, beside <see cref="PortalVersion"/>.
    /// </summary>
    /// <remarks>
    /// <b>An Enterprise portal says it next to its API level</b> (<c>"enterpriseVersion": "11.5.0"</c> at
    /// <c>/portal/sharing/rest</c> on a real one), and Pro's Share pane read its absence as a server too old for the
    /// data: <i>"The dataset version is later than is supported by your server. Minimum version: 11.2"</i> (dev,
    /// 2026-10-17, ADR-191 condition 2). The same release as the server's own <c>/rest/info</c> <c>fullVersion</c>.
    /// </remarks>
    public static string EnterpriseVersion => Graticula.Api.ArcGis.FeatureServerMetadataWriter.FullVersion;

    /// <summary>The build an Enterprise 12.1 portal names beside <see cref="EnterpriseVersion"/> (measured 2026-10-19).</summary>
    public const string EnterpriseBuild = "786";

    /// <summary>
    /// The portal API level said to a client — a real Enterprise's pair while Pro's publishing is measured.
    /// </summary>
    /// <remarks>
    /// An Enterprise 11.5 portal says <c>currentVersion "2025.1"</c> with <c>enterpriseVersion "11.5.0"</c>; this one
    /// said <c>"11.2"</c>, which as an API level is years older, and Pro's analyzer still said the server is too old
    /// for the data with <see cref="EnterpriseVersion"/> beside it (dev, 2026-10-17). It is the number Pro reads: with
    /// the real pair the analyzer passed. Where Pro may publish (ADR-191) that pair is sent; a deployment that turns
    /// publishing off keeps the old one.
    /// </remarks>
    // One pair whether or not Pro may publish — 2026-10-19: the 11.5 pair Pro was measured with is one the 12.1 pair
    // follows, and a server newer than its portal is not a deployment Enterprise ships.
    private static string PortalVersionOf(HttpContext context) => PortalVersion;

    private static string EnterpriseVersionOf(HttpContext context) => EnterpriseVersion;

    /// <summary>Maps the surface.</summary>
    /// <param name="app">The application.</param>
    public static void MapPortal(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // <b>GET and HEAD together, because Pro leads with HEAD.</b> It sends
        // HEAD before every probe here and reads a 405 as a dead end — measured:
        // `HEAD /sharing/rest/portals/self` answered 405, the GET after it answered
        // 200, and the connection still failed. HTTP says a resource answering GET
        // answers HEAD, and [D-121](../../docs/architecture-debt.md) records that
        // the rest of this server still does not.
        Discoverable(app, Path, InfoAsync).Governed(SharingGovernedExtensions.Public);
        Discoverable(app, $"{Path}/info", InfoAsync).Governed(SharingGovernedExtensions.Public);

        // <b>The file Pro needs before it will believe a URL is a portal.</b>
        // Measured three times: without it Pro tries `/arcgisuris.xml/sharing/rest`
        // and gives up, with `<Name>Graticula</Name>` it decides this is ArcGIS
        // Online and leaves for arcgis.com, and the working Enterprise portals this
        // was compared against answer `<Name>Portal for ArcGIS</Name>`. The name is
        // a token a client matches on rather than anything shown to a person — the
        // same category as the `currentVersion` `/rest/info` already reports.
        Discoverable(app, "/arcgisuris.xml", UriListAsync)
            .Governed(SharingGovernedExtensions.Public);

        // <b>Deleted by an edit and caught by a test, which is the point of the
        // test.</b> Rewriting the block above took these two with it, and the
        // surface still answered every discovery request — a client would have got
        // all the way to signing in before finding out. The conformance suite found
        // it in the same run.
        app.MapGet($"{Path}/generateToken", TokenAsync)
            .Governed(SharingGovernedExtensions.Public);

        app.MapPost($"{Path}/generateToken", TokenAsync)
            .Governed(SharingGovernedExtensions.Public);

        Discoverable(app, $"{Path}/portals/self", PortalSelfAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The organisation by id, under both of its names.</b> Pro asks for
        // `accounts/{id}` — the older spelling — right after it has read the user's
        // profile, and answered 404 it reports the sign-in as a failed connection.
        // `portals/{id}` is the same document under the current name, and a client
        // that used one and not the other would find half a portal.
        //
        // <b>The id has to be the one this server just gave out.</b> Pro takes it
        // from `portals/self` and asks for it back; anything else is a portal
        // describing an organisation it does not have.
        Discoverable(app, $"{Path}/accounts/{{id}}", OrganizationAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        Discoverable(app, $"{Path}/portals/{{id}}", OrganizationAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        Discoverable(app, $"{Path}/community/self", CommunitySelfAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>What Pro asks for immediately after signing in.</b> It generated a
        // token, then fetched this, got 404 and reported *unable to connect* — a
        // sign-in that had already succeeded, failing on the profile behind it.
        Discoverable(app, $"{Path}/community/users/{{username}}", UserAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>A user's tags</b>, which Pro asks for on every sign-in and the Share pane fills its Tags box from: a 404
        // with no body was the one request of Pro's sign-in that failed (traced 2026-10-17, ADR-191 condition 2). Empty is
        // true — tags here belong to items, not to a person's list of favourites.
        Discoverable(app, $"{Path}/community/users/{{username}}/tags", (HttpContext context, string username) =>
            Self(context, username) is null ? Unknown("User") : Results.Ok(new { tags = Array.Empty<object>() }))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The caller's licence, since 2026-11-08</b> (ADR-077 condition 5). ArcGIS Field Maps asks it after signing in
        // and got 404, and never offered Collect. The shape is the one Esri's REST reference documents for
        // `community/users/{name}/userLicenseType` — `id`, `name`, `apps`, `extensions` — with the id this server already
        // writes as `userLicenseTypeId`. The one bundle listed is the documented Field Apps bundle, for every type: in
        // ArcGIS a Viewer also opens Field Maps, and what it may do there is decided by the id, not by the bundle.
        Discoverable(app, $"{Path}/community/users/{{username}}/userLicenseType", (HttpContext context, string username) =>
            Self(context, username) is null ? Unknown("User") : Results.Ok(LicenseType(context)))
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>POST as well as GET, because Pro posts its searches.</b> Its query is
        // long enough to be a paragraph — thirty negated type clauses — so it uses
        // a body, and a GET-only route answers 405 to the one request that lists
        // anybody's content.
        app.MapMethods($"{Path}/search", ["GET", "HEAD", "POST"], SearchAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>A group's own content search — ADR-184, 2026-10-15.</b> The Maps SDK's basemap gallery lists a group's
        // Web Maps here rather than through `search?q=group:`, and found nothing but a 404 until this existed.
        app.MapMethods($"{Path}/content/groups/{{groupId}}/search", ["GET", "HEAD", "POST"], GroupSearchAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // The signed-in user's own content, which is the first thing Pro opens.
        Discoverable(app, $"{Path}/content/users/{{username}}", UserContentAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>And its folders — ADR-114.</b> The folder's id is 32 hexadecimal digits, as Portal's are, which also
        // keeps this route clear of the operations below.
        Discoverable(app, $"{Path}/content/users/{{username}}/{{folderId:length(32)}}", UserFolderContentAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);
        app.MapPost($"{Path}/content/users/{{username}}/createFolder", CreateFolderAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{Path}/content/users/{{username}}/{{folderId:length(32)}}/delete", DeleteFolderAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{Path}/content/users/{{username}}/items/{{id}}/move", MoveItemAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();

        // <b>And from inside a folder</b> — the ArcGIS veteran's review of 2026-11-02, B. The portal documents
        // `content/users/{user}/[{folderId}]/items/{id}/move`, and the ArcGIS API for Python writes the item's
        // `ownerFolder` into the path whenever it has one, so moving an item out of a folder met a 404 here while
        // update, delete, share and unshare already answered both forms. The folder in the path names where the item
        // is, which the move does not need; `moveItems` has no folder form in the portal API, so it has none here.
        app.MapPost($"{Path}/content/users/{{username}}/{{folderId:length(32)}}/items/{{id}}/move", MoveItemAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{Path}/content/users/{{username}}/moveItems", MoveItemsAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();

        // <b>Two documents an organisation has and this one does not.</b> A
        // subscription it is not sold under and a category schema nobody has
        // defined. Each answers with an empty truth rather than a 404, because Pro
        // asks four times and reads the absence as a broken portal. There were
        // three until 2026-09-09, and the third was not an absence — see
        // <see cref="GroupsAsync"/>.
        Discoverable(app, $"{Path}/portals/{{id}}/subscriptionInfo", SubscriptionAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        Discoverable(app, $"{Path}/portals/{{id}}/categorySchema", CategorySchemaAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The organisation's stored resources, which are none — 2026-10-17, V-86.</b> A portal keeps logos,
        // localised properties and app themes here; clients list it on opening and met a 404.
        Discoverable(app, $"{Path}/portals/{{id}}/resources", ResourcesAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The servers federated with this portal, which is one: itself — 2026-10-13.</b> Pro asks for
        // portals/self/servers twice after signing in, and answered 404 it had no hosting server to add data to.
        Discoverable(app, $"{Path}/portals/{{id}}/servers", ServersAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The regions a portal may be set to, of which this one names the world — 2026-10-14.</b> Pro asks
        // for portals/regions when it signs in, and was answered 400 by the {id} route mistaking it for an
        // organisation.
        Discoverable(app, $"{Path}/portals/regions", RegionsAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The organisation's roles — D-523, 2026-12-10.</b> The ArcGIS API for Python asks portals/self/roles to name a
        // member's role whenever it reads a user, and was answered 404.
        Discoverable(app, $"{Path}/portals/{{id}}/roles", RolesAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // POST as well as GET, because a portal search is a search: Pro sends `q`
        // in a form body when it is long enough to be worth one.
        app.MapMethods($"{Path}/community/groups", ["GET", "HEAD", "POST"], GroupsAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>One group by its id — 2026-10-17.</b> Pro asks it for the basemap gallery's group while sharing a web map,
        // and met a 404 while the same group was found by community/groups?q=id:… (another session's trace of Pro).
        Discoverable(app, $"{Path}/community/groups/{{id:length(32)}}", GroupAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        Discoverable(app, $"{Path}/content/items/{{id}}", ItemAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The item's own data, of which these items have none.</b> Pro asks for
        // it as the last step of adding a layer to a map — after it has already
        // read the FeatureServer document successfully — and a 404 there stops the
        // add. A portal item that is a pointer to a service carries no data
        // document; the service is the data. So this answers *nothing*, which is
        // true, rather than *no such thing*, which is not.
        Discoverable(app, $"{Path}/content/items/{{id}}/data", ItemDataAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        // <b>The item's picture — V-50, the third ArcGIS review.</b> The server draws every layer's
        // thumbnail and keeps it (ADR-071), and the console shows them; a portal client did not, because
        // the item named no `thumbnail` and this address did not exist, so Pro's catalogue and every
        // Online-style gallery showed the grey placeholder for every service. The file name is whatever
        // the item says; the route answers for the one it says and 404s the rest.
        Discoverable(app, $"{Path}/content/items/{{id}}/info/thumbnail/{{file}}", ItemThumbnailAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        MapProPublish(app);
        MapProShare(app);
        MapProPublishCapture(app);
        MapItemWrites(app);
        MapItemControls(app);
        MapRecycleBinDoors(app);   // ADR-214 §5c — PortalEndpoints.RecycleBin.cs
        MapGroupWrites(app);
        MapGroupMembers(app);      // ADR-256 §5a — PortalEndpoints.GroupMembers.cs
        MapContentAdds(app); // ADR-257: analyze and createService, beside addItem and publish
        MapUsers(app);       // ADR-262: the organization's users — PortalEndpoints.Users.cs
        MapGroupPackages(app);  // ADR-383: a group's content in a file — PortalEndpoints.GroupPackages.cs
        MapItemExport(app);  // ADR-263: item.export — PortalEndpoints.ItemExport.cs
        MapAppItems(app);    // ADR-264: apps, links and item resources — PortalEndpoints.AppItems.cs
        MapSites(app);       // ADR-386: sites by name, and their feeds — PortalEndpoints.Sites.cs
        MapTasks(app);       // ADR-385: tasks run on a schedule — PortalEndpoints.Tasks.cs
        MapUserResources(app); // ADR-321 §5.7, D-504: a member's app resources — PortalEndpoints.UserResources.cs
        MapItemMetadataAndComments(app); // ADR-267: metadata and comments — PortalEndpoints.ItemMetadataComments.cs
        MapPortalSettings(app); // ADR-382: the banner and the access notices — PortalEndpoints.Settings.cs
        MapWebhooks(app);    // ADR-266: the organization's webhooks — PortalEndpoints.Webhooks.cs
        MapCollaborations(app); // ADR-372: distributed collaborations — PortalEndpoints.Collaborations.cs
    }

    /// <summary>
    /// What an administrator may do, in the words a portal client reads.
    /// </summary>
    /// <remarks>
    /// <b>What this account may do, and nothing it may not.</b> A client reads
    /// these to decide which buttons to offer, so a generous list is a set of
    /// actions that fail when somebody presses them — the same failure as
    /// advertising an operator the filter reader refuses.
    /// </remarks>
    private static readonly string[] AdministratorPrivileges =
    [
        "portal:user:viewOrgItems",
        "portal:user:viewOrgUsers",
        "portal:admin:viewItems",
    ];

    /// <summary>What everybody else may do.</summary>
    private static readonly string[] MemberPrivileges = ["portal:user:viewOrgItems"];

    /// <summary>
    /// The portal privileges this account holds, in the words a portal client reads.
    /// </summary>
    /// <remarks>
    /// <b>Editing is said when it is true</b> (gap review, 2026-10-17). The list named only viewing, so a client that
    /// gates its edit tools on <c>features:user:edit</c> — Field Maps and the JS Editor widget among them (INFERRED) —
    /// could hide editing from an administrator who may edit everything here. <c>features:user:edit</c> and
    /// <c>features:user:fullEdit</c> follow this server's own <see cref="Privilege.FeaturesEdit"/> and
    /// <see cref="Privilege.FeaturesFullEdit"/>. <c>portal:user:createItem</c> follows <see cref="Privilege.ContentCreate"/>
    /// since ADR-257, where <c>addItem</c> takes a member's file as Studio's upload does; before it there was no portal
    /// write a member who may not publish could make, and a privilege for an action that fails is the generous list
    /// this guards against.
    /// </remarks>
    private static string[] PrivilegesOf(RequestPrincipal current, bool administrator, bool publishing)
    {
        List<string> held = [.. administrator ? AdministratorPrivileges : MemberPrivileges];

        // ADR-191 §5.4: where Pro may publish, a member is told what their own role lets them do — publish, and share
        // to groups, the organization or everyone — so that Pro enables Analyze and Publish for exactly those.
        if (publishing)
        {
            if (current.Authorization.Allows(Privilege.ContentPublishFeatures))
            {
                held.Add("portal:publisher:publishFeatures");

                // ADR-299: a map image layer that references registered data is published to the federated server,
                // and Pro's Share › Web Layer pane keeps Analyze and Publish disabled for an account that does not
                // say it may publish server services — measured 2026-11-15: every field filled, no exception in Pro,
                // both buttons disabled, while arcpy published the same layer, because arcpy does not ask. The job
                // behind it (PublishServiceDefinition) admits exactly this privilege, so the list says what it does.
                held.Add("portal:publisher:publishServerServices");
            }

            // ADR-257: whoever may create content may add an item, publisher or not.
            if (current.Authorization.Allows(Privilege.ContentCreate))
            {
                held.Add("portal:user:createItem");
            }

            if (current.Authorization.Allows(Privilege.GroupsShareTo))
            {
                held.Add("portal:user:shareToGroup");
            }

            if (current.Authorization.Allows(Privilege.SharingShareToOrganization))
            {
                held.Add("portal:user:shareToOrg");
            }

            if (current.Authorization.Allows(Privilege.SharingShareToPublic))
            {
                held.Add("portal:user:shareToPublic");
            }

            if (current.Authorization.Allows(Privilege.SharingShareToAllOrganizations))
            {
                held.Add("graticula:user:shareToAllOrganizations");
            }
        }

        // ADR-222 §5.8b (INFERRED): an analysis writes a hosted layer, so whoever may publish one may run one — and Map
        // Viewer looks for this word before it offers its Analysis pane.
        if (current.Authorization.Allows(Privilege.ContentPublishFeatures))
        {
            held.Add("premium:user:spatialanalysis");

            // ADR-325 §5.9 (INFERRED): GenerateRaster writes a hosted image service, by the same rule; ArcGIS's word for
            // raster analysis, which a client may look for before it offers it.
            held.Add("premium:publisher:rasteranalysis");
        }

        if (current.Authorization.Allows(Privilege.FeaturesEdit))
        {
            held.Add("features:user:edit");
        }

        if (current.Authorization.Allows(Privilege.FeaturesFullEdit))
        {
            held.Add("features:user:fullEdit");
        }

        // <b>Group writes, ADR-256 §5.4</b>: each word is said where Studio's act would let this caller do it.
        // createGroup is Studio's groups:create. Joining asks for no privilege — it is the caller's own membership, and the
        // group's policy decides — so every signed-in member holds joinGroup. An administrator changes and deletes any
        // group (admin:manageAllContent), and adds anybody to one with groups:manageMembers beside it (INFERRED: the
        // nearest of ArcGIS's administrative group privileges).
        if (current.Authorization.Allows(Privilege.GroupsCreate))
        {
            held.Add("portal:user:createGroup");
        }

        if (!current.Principal.IsAnonymous)
        {
            held.Add("portal:user:joinGroup");
        }

        if (current.Authorization.Allows(Privilege.AdminManageAllContent))
        {
            held.AddRange(["portal:admin:updateGroups", "portal:admin:deleteGroups"]);

            if (current.Authorization.Allows(Privilege.GroupsManageMembers))
            {
                held.Add("portal:admin:assignToGroups");
            }
        }

        return [.. held];
    }

    /// <summary>Maps a resource route: GET, HEAD, and POST, which ArcGIS's REST resources all take.</summary>
    /// <remarks>
    /// <b>POST since 2026-10-29</b> (ADR-222 condition 6): the ArcGIS API for Python reads an item by
    /// <c>POST content/items/&lt;id&gt;</c> — <c>gis.content.get</c>, and every analysis result it opens — and was answered
    /// 405 here. A token in the form is read as one in the query is (<c>Authentication</c>); nothing here writes.
    /// </remarks>
    private static RouteHandlerBuilder Discoverable(
        WebApplication app, string pattern, Delegate handler) =>
        app.MapMethods(pattern, ["GET", "HEAD", "POST"], handler);

    /// <summary>
    /// Where the portal is, for a client given only a host.
    /// </summary>
    /// <remarks>
    /// <b>Only the fields that point somewhere real.</b> A working portal's file
    /// also carries a basemap query, a Bing adaptor on Esri's own servers and a
    /// speed-test download; none of those exist here, and a client following a link
    /// to nothing is worse than a client finding a shorter list.
    /// </remarks>
    private static IResult UriListAsync(HttpContext context)
    {
        string origin = Origin(context) + "/";

        string xml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
            + "<ArcGISOnlineURIList>"
            + "<Name>Portal for ArcGIS</Name>"
            + $"<Base>{origin}</Base>"
            + $"<Secure>{origin}</Secure>"
            + $"<Update>{origin}updates/</Update>"
            + $"<PingTest>{origin}</PingTest>"
            + $"<NewAccount>{origin}rest/login</NewAccount>"
            + "<ForgottenPassword></ForgottenPassword>"
            + "</ArcGISOnlineURIList>";

        return Results.Content(xml, "text/xml; charset=utf-8");
    }

    /// <summary>
    /// Version and how to authenticate, which is where a portal client starts.
    /// </summary>
    /// <remarks>
    /// <b>The token URL it names must be one that answers.</b> `/rest/info` pointed
    /// at an endpoint speaking a different vocabulary for four days, and an ArcGIS
    /// client read that as *your password is wrong*. The same mistake is one line
    /// away here.
    /// </remarks>
    private static IResult InfoAsync(HttpContext context) => Results.Ok(new
    {
        currentVersion = PortalVersionOf(context),
        enterpriseVersion = EnterpriseVersionOf(context),
        enterpriseBuild = EnterpriseBuild,
        authInfo = new
        {
            isTokenBasedSecurity = true,
            tokenServicesUrl = $"{Origin(context)}{Path}/generateToken",
        },
    });

    /// <summary>
    /// The third spelling of one operation, and it shares the other two's lock.
    /// </summary>
    /// <remarks>
    /// <b>ADR-040 condition 3.</b> `/rest/generateToken`, `/admin/generateToken`
    /// and this one differ in error shape and in nothing else: one
    /// <see cref="LoginService"/>, one throttle, one audit record, one session
    /// store. A third door is where a copy usually appears.
    /// </remarks>
    private static async Task TokenAsync(
        HttpContext context, LoginService login, CancellationToken cancellation)
    {
        // The exchange a federated server's client asks for — AuthEndpoints.TryExchangeAsync.
        if (await AuthEndpoints.TryExchangeAsync(context, cancellation).ConfigureAwait(false) is { Asked: true } exchanged)
        {
            if (exchanged.Error is { } refusal)
            {
                await PortalError(context, exchanged.Status, refusal).ConfigureAwait(false);
                return;
            }

            await Results.Json(new
            {
                token = exchanged.Token,
                expires = exchanged.Expires.ToUnixTimeMilliseconds(),
                ssl = context.RequestServices.GetRequiredService<HostSettings>().RequireHttps,
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        (string? name, string? password) = await CredentialsAsync(context, cancellation)
            .ConfigureAwait(false);

        // ADR-315 §5.7: the portal's door takes a certificate as /rest/generateToken does.
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrEmpty(password)
            && await Graticula.Host.Pki.PkiEndpoints.TokenAsync(context, login, cancellation).ConfigureAwait(false)
                is { Asked: true } byCertificate)
        {
            if (byCertificate.Token is null)
            {
                await PortalError(context, byCertificate.Status, $"Unable to generate token. {byCertificate.Refusal}").ConfigureAwait(false);
                return;
            }

            await Results.Json(new
            {
                token = byCertificate.Token,
                expires = byCertificate.Expires.ToUnixTimeMilliseconds(),
                ssl = context.RequestServices.GetRequiredService<HostSettings>().RequireHttps,
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(password))
        {
            await PortalError(context, 400, "'username' and 'password' are required.")
                .ConfigureAwait(false);

            return;
        }

        // <b>`CallerAddress`, as the other two doors use — D-12.</b> This read the socket address, so
        // behind a proxy every portal sign-in was throttled as the proxy's.
        (bool bindable, string? bound, string? unbindable) =
            await AuthEndpoints.RequestedBindingAsync(context, cancellation).ConfigureAwait(false);

        if (!bindable)
        {
            await PortalError(context, 400, unbindable!).ConfigureAwait(false);
            return;
        }

        LoginResult result = await login
            .AuthenticateAsync(
                name, password, CallerAddress.Of(context), cancellation,
                await AuthEndpoints.RequestedLifetimeAsync(context, cancellation).ConfigureAwait(false),
                bound, SessionScopes.ArcGis)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            // One message for wrong-name, wrong-password and disabled: telling them
            // apart is an account-enumeration oracle. A throttle is still
            // distinguished, because a locked-out administrator cannot learn that
            // any other way.
            (int status, string message) = result.Failure switch
            {
                LoginFailure.AddressThrottled or LoginFailure.AccountThrottled => (
                    StatusCodes.Status429TooManyRequests,
                    "Too many failed sign-in attempts. Wait and try again."),
                // ADR-201: the password was right and the account asks for a second step, which a token request
                // cannot carry. Said only after the password is proven.
                LoginFailure.SecondFactorRequired or LoginFailure.SecondFactorInvalid or LoginFailure.SecondFactorSetupRequired => (
                    StatusCodes.Status401Unauthorized,
                    "Unable to generate token. This account signs in with a second step, which a token request cannot carry. Sign in "
                    + "through the portal's sign-in page (OAuth), as ArcGIS Pro and the ArcGIS API for Python do; a "
                    + "script uses an API key (ADR-200)."),
                _ => (
                    StatusCodes.Status401Unauthorized,
                    "Unable to generate token. The name or password is incorrect."),
            };

            await PortalError(context, status, message).ConfigureAwait(false);
            return;
        }

        AuthenticatedSession session = result.Session!.Value;

        await Results.Json(new
        {
            token = result.Token!,
            expires = session.ExpiresAt.ToUnixTimeMilliseconds(),
            ssl = context.RequestServices.GetRequiredService<HostSettings>().RequireHttps,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The operator's map ground as a web map basemap, or OpenStreetMap when there is none.</summary>
    /// <remarks>
    /// <b>Only the services this caller may draw.</b> A ground shared with a group is that group's ground;
    /// naming it to everybody else would send their map to a 404 for every tile and draw nothing, which is
    /// worse than the OpenStreetMap they get instead. When none is left, the answer is OpenStreetMap —
    /// Q-110's default, spelled the way a web map spells it.
    /// </remarks>
    internal static async Task<object> DefaultBasemapAsync(
        HttpContext context, RequestPrincipal current, CancellationToken cancellation)
    {
        // ADR-184: the gallery's chosen default first, when this caller may draw it; then ADR-086's order.
        if (await ChosenBasemapAsync(context, await GalleryAsync(context, cancellation).ConfigureAwait(false), cancellation)
                .ConfigureAwait(false) is { } chosen)
        {
            return chosen;
        }

        ServerGround.Reading ground = await context.RequestServices
            .GetRequiredService<ServerGround>()
            .ReadAsync(cancellation)
            .ConfigureAwait(false);

        Graticula.Platform.Postgres.CatalogFallback catalog =
            context.RequestServices.GetRequiredService<Graticula.Platform.Postgres.CatalogFallback>();

        List<object> layers = [];

        foreach (string qualified in ground.Services)
        {
            int slash = qualified.IndexOf('/', StringComparison.Ordinal);

            Graticula.Platform.Postgres.CatalogAnswer answer = await catalog
                .FindServiceAsync(
                    slash < 0 ? null : qualified[..slash],
                    slash < 0 ? qualified : qualified[(slash + 1)..],
                    cancellation)
                .ConfigureAwait(false);

            if (answer.Service is not { } service
                || !service.IsRunning
                || !service.Limits.AllowsTiles(dataSupportsIt: true)
                || !ServiceFaces.Tileable(service)
                || (answer.Blind && service.Sharing != SharingScope.Public)
                || !LayerAccess.Evaluate(
                    service.Sharing, service.Owner, current.Principal, current.Authorization, service.SharedWith)
                    .IsAllowed())
            {
                continue;
            }

            string url = $"{Origin(context)}/rest/services/{service.QualifiedName}/VectorTileServer";

            layers.Add(new
            {
                id = service.QualifiedName,
                layerType = "VectorTileLayer",
                title = service.QualifiedName,
                url,
                styleUrl = $"{url}/resources/styles/root.json",
                visibility = true,
                opacity = 1,
            });
        }

        return layers.Count > 0
            ? new { id = "graticula-ground", title = "Ground", baseMapLayers = layers }
            : new
            {
                id = "graticula-osm",
                title = "OpenStreetMap",
                baseMapLayers = new object[]
                {
                    new { id = "osm", layerType = "OpenStreetMap", title = "OpenStreetMap", visibility = true, opacity = 1 },
                },
            };
    }

    /// <summary>The organisation, as this caller sees it.</summary>
    /// <remarks>
    /// <b>The identity is the server's, not a per-request accident.</b> A portal's
    /// id is a thing clients cache and compare, so it is derived from the origin
    /// rather than generated — two requests to the same deployment must describe
    /// the same portal or a client concludes it has moved.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="directory">Where groups live, for the nested user document.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The portal document.</returns>
    private static async Task<IResult> PortalSelfAsync(
        HttpContext context,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        bool signedIn = current.Principal != Principal.Anonymous;

        // <b>No read for an anonymous caller, which is the common case here.</b>
        // Pro fetches this document before it signs in, and MineAsync answers an
        // anonymous principal without touching the directory.
        IReadOnlyList<object> groups =
            await MineAsync(context, directory, cancellation).ConfigureAwait(false);
        long storageUsage = signedIn ? await StorageUsageAsync(context, cancellation).ConfigureAwait(false) : 0;

        // <b>The geometry service is offered only to a caller it would answer — 2026-09-15.</b> This
        // named it for everybody, and on a deployment where it is not shared with everyone an
        // anonymous client followed the link to a 404: the Maps SDK's measure and project tools
        // take their geometry service from here, and failed with nothing to say why. The same
        // sharing rule the service applies to itself decides, so the link and the service agree.
        SystemService? geometry = await context.RequestServices
            .GetRequiredService<Graticula.Platform.Postgres.PostgresSystemServices>()
            .FindAsync(GeometryServerEndpoints.ServiceName, cancellation)
            .ConfigureAwait(false);

        bool geometryOffered = geometry is { Status: not ServiceStatus.Stopped } found
            && LayerAccess.Evaluate(found.Sharing, null, current.Principal, current.Authorization).IsAllowed();

        // ADR-149: another server's geometry service an administrator chose is named to everybody — that server
        // answers under its own sharing, as ArcGIS's Utility Services setting has it.
        string? elsewhere = null;

        try
        {
            elsewhere = (await context.RequestServices.GetRequiredService<Graticula.Platform.Admin.IServerSettingStore>()
                .ReadAsync(AdminEndpoints.GeometryServiceSetting, cancellation).ConfigureAwait(false))?.Value;
        }
        catch (System.Data.Common.DbException)
        {
            // The store unreachable: this server's own, as before the setting existed.
        }

        // ADR-326 §5.7: the organisation's locators — Photon's and the point-address ones — in the order an administrator set.
        List<Dictionary<string, object?>> geocoders =
            await Geocoding.GeocodeServerEndpoints.PortalLocatorsAsync(context, current, Origin(context), cancellation).ConfigureAwait(false);

        // ADR-184: the basemap gallery, named where a portal client looks for it.
        BasemapGallery.Reading gallery = await GalleryAsync(context, cancellation).ConfigureAwait(false);
        object defaultBasemap = await DefaultBasemapAsync(context, current, cancellation).ConfigureAwait(false);

        return Results.Ok(new
        {
            // <b>Sixteen characters, because that is what a portal's id is.</b>
            // An item id is thirty-two and a portal id is not, and a client that
            // measures the difference concluded this was something else.
            id = PortalId(context),

            // <b>`name` is ours and `portalName` is the product's.</b> A working
            // Enterprise portal answers "ArcGIS Enterprise" here and gives its own
            // name in `name`; matching that is how a client decides which sign-in
            // flow to use. Saying "Graticula" in both sent Pro to arcgis.com.
            // ADR-204: a tenant's portal is called by its organisation's name.
            // ADR-221: the default organisation too, once its administrator has named it; its seed name, "Default", is
            // not a name anybody chose and keeps the product's.
            name = context.Features.Get<TenantFeature>() is { Tenant: { } named }
                && (!named.IsDefault || !string.Equals(named.Name, "Default", StringComparison.Ordinal))
                    ? named.Name
                    : "Graticula",
            portalName = "ArcGIS Enterprise",
            // <b>Single-tenant, always — ADR-204 §5e item 12.</b> Each organisation has its own host and is its own
            // portal to its clients, as an Enterprise portal is. The first build said `multitenant` once a second
            // organisation existed, which no portal says beside `isPortal: true`, and it changed the answer the main
            // organisation's clients get the moment a joint venture was made (the ArcGIS veteran's review).
            portalMode = "singletenant",
            // The Web Adaptor name and the host with it, as an Enterprise portal under a path says them.
            customBaseUrl = context.Request.PathBase.Value?.Trim('/') ?? string.Empty,
            portalHostname = context.Request.Host.Value + context.Request.PathBase.Value,
            isPortal = true,
            // <b>`RequireHttps`, the same fact every token response now reports as `ssl`.</b> True on
            // every deployment that did not turn HTTPS off, which is the value this always had.
            allSSL = context.RequestServices.GetRequiredService<HostSettings>().RequireHttps,

            // <b>False although the server has OAuth, until Pro has signed in with it on</b> — `Graticula:AdvertiseOAuth`,
            // off unless a deployment turns it on —
            // ADR-076 §6 and its condition 3. The flow is served and the Maps SDK completes it
            // without reading this flag; what the flag changes in Pro's sign-in is not known, and Pro
            // is the client this server lost three times to a capability it advertised. The cost is
            // named rather than hidden: Field Maps and Survey123 read it too (condition 4).
            supportsOAuth = context.RequestServices.GetRequiredService<HostSettings>().AdvertiseOAuth,
            supportsHostedServices = true,

            // An Enterprise portal says whether its members may share with everyone; Pro greys *Everyone* without
            // it. Said wherever publishing from Pro is served — Graticula:PublishFromPro, on by default — not only while
            // Pro's calls are recorded, as this read until 2026-10-22 (the veteran's E8).
            canSharePublic = Publishing(context),

            // <b>The ports the caller reached, not the defaults — V-58.</b> A client that rebuilds a
            // URL from these two and the host would otherwise drop the showcase's 8443.
            httpPort = PortOf(context, https: false),
            httpsPort = PortOf(context, https: true),
            currentVersion = PortalVersionOf(context),
            enterpriseVersion = EnterpriseVersionOf(context),
            enterpriseBuild = EnterpriseBuild,
            access = "public",

            // <b>What every ArcGIS Enterprise portal says about itself and this one did not — 2026-10-13.</b> Pro's
            // portal browser threw a NullReferenceException building its tree (ItemBaseVM.set_DisplayName, read
            // from Pro's own exception events) without sending a request, so whatever it lacked it had already
            // been given: this document. These are the fields two public Enterprise 11.3 and 12.1 portals carry
            // and this one lacked, each with the value that is true here — the gallery and Living Atlas queries
            // empty because this portal has none of those groups, as an Enterprise portal off the internet has.
            portalDeploymentType = "ArcGISEnterprise",
            culture = "en",
            units = "metric",
            description = context.Features.Get<TenantFeature>()?.Tenant.Description,
            thumbnail = (string?)null,
            portalThumbnail = (string?)null,
            // ADR-202: true once the organisation has defined a content category.
            hasCategorySchema = Annotations(context).Tree.Count > 0,
            hasClassificationSchema = false,
            isReadOnly = false,
            disableSignup = true,
            // ADR-267: comments are on unless the organisation turned them off; metadata is kept and editable, and the
            // style named is the documented default — this server stores a document in any of the three and renders none.
            commentsEnabled = await CommentsEnabledAsync(context, cancellation).ConfigureAwait(false),
            metadataEditable = true,
            metadataFormats = "iso19139",
            // ADR-214 §5c: the recycle bin (ADR-203) is always on, and a client that is not told so sends no
            // permanentDelete and deletes into it believing the item gone (the Python API warns and drops the flag).
            recycleBinSupported = true,
            recycleBinEnabled = true,
            // ADR-269: a scene layer package is served as a SceneServer.
            supportsSceneServices = true,
            supports3DTilesServices = false,
            supportsHostedNotebooks = false,
            featuredGroups = Array.Empty<object>(),
            homePageFeaturedContent = string.Empty,
            homePageFeaturedContentCount = 0,
            rotatorPanels = Array.Empty<object>(),
            livingAtlasGroupQuery = string.Empty,
            // Named to a signed-in caller only: the group is not found by a signed-out one (Q-174), so naming it would
            // send them to a query that answers nothing (the ArcGIS veteran's review of 2026-11-03).
            basemapGalleryGroupQuery = signedIn ? gallery.Query : string.Empty,
            vectorBasemapGalleryGroupQuery = signedIn ? gallery.Query : string.Empty,
            useVectorBasemaps = gallery.Group is not null,
            stylesGroupQuery = string.Empty,
            symbolSetsGroupQuery = string.Empty,
            colorSetsGroupQuery = string.Empty,
            templatesGroupQuery = string.Empty,
            galleryTemplatesGroupQuery = string.Empty,
            layerTemplatesGroupQuery = string.Empty,
            rasterFunctionTemplatesGroupQuery = string.Empty,
            contentCategorySetsGroupQuery = string.Empty,
            featuredItemsGroupQuery = string.Empty,
            analysisLayersGroupQuery = string.Empty,
            user = signedIn ? Self(context, current, groups, storageUsage) : null,

            // <b>Pro asks where the geometry service is rather than assuming.</b>
            // We have one (ADR-022) and it is at the address every ArcGIS client
            // looks for, so naming it here is free.
            // <b>The ground the operator chose, where ArcGIS keeps it — Q-110, ADR-086.</b> Map Viewer and
            // the Maps SDK read a portal's default basemap from here, and so do this server's own map
            // pages, so one Save changes the ground everywhere a map is drawn from this portal.
            defaultBasemap,

            // The Maps SDK and Map Viewer open on this one when `useVectorBasemaps` is true, which a gallery makes it;
            // the same basemap either way, so the two never disagree.
            defaultVectorBasemap = defaultBasemap,

            // ADR-222: the analysis tools, at the address every client that runs analysis reads from here.
            helperServices = HelperServices(context, current, elsewhere, geometryOffered, geocoders,
                await Network.NetworkServiceEndpoints.PortalEntriesAsync(context, current, Origin(context), cancellation).ConfigureAwait(false)),
        });
    }

    /// <summary>
    /// <c>helperServices</c>: the geometry service, the analysis tools and — ADR-258 §5.8 — the organisation's locator.
    /// </summary>
    /// <remarks>
    /// <b>The locator is an array, as every portal writes it</b>, and named only when one is configured and this caller
    /// may use it: Map Viewer, the Maps SDK's Search widget and Pro read their default locators from here, and the
    /// ArcGIS API for Python's <c>get_geocoders</c> builds a <c>Geocoder</c> for each entry.
    /// </remarks>
    private static Dictionary<string, object> HelperServices(
        HttpContext context, RequestPrincipal current, string? elsewhere, bool geometryOffered,
        List<Dictionary<string, object?>> geocoders,
        IReadOnlyList<(string Key, object Entry)>? routing = null)
    {
        Dictionary<string, object> helpers = new(StringComparer.Ordinal);

        if (elsewhere is { Length: > 0 })
        {
            helpers["geometry"] = new { url = elsewhere };
        }
        else if (geometryOffered)
        {
            helpers["geometry"] = new { url = $"{Origin(context)}/rest/services/Utilities/Geometry/GeometryServer" };
        }

        helpers["analysis"] = new { url = $"{Origin(context)}{AnalysisEndpoints.ServicePath}" };

        // ADR-325: the raster analysis service, where Map Viewer, Pro and the ArcGIS API for Python look for GenerateRaster.
        helpers["rasterAnalytics"] = new { url = RasterAnalysisEndpoints.Url(Origin(context)) };

        // ADR-265: the print service, which Map Viewer, Experience Builder's Print widget, the Maps SDK and the ArcGIS API
        // for Python find here.
        helpers["printTask"] = new { url = PrintEndpoints.TaskUrl(Origin(context)) };

        // ADR-288 section 11a, D-404: the offline packaging service, where a client looks for the tasks that make map areas.
        // INFERRED: the key. An Enterprise portal's own self document was not read for a packaging entry; `packaging` is the
        // name its sibling entries (`geometry`, `printTask`, `analysis`) suggest.
        helpers["packaging"] = new { url = OfflinePackagingEndpoints.Url(Origin(context)) };

        // ADR-326 §5.7: Photon's entry (ADR-258 §5.8) and the point-address locators', appended in the order set.
        if (geocoders.Count > 0)
        {
            helpers["geocode"] = geocoders.ToArray();
        }

        // ADR-322 §5.8: route, closestFacility and serviceArea, for the network service the organisation chose; added
        // beside the others, never in place of one.
        foreach ((string key, object entry) in routing ?? [])
        {
            helpers.TryAdd(key, entry);
        }

        return helpers;
    }

    /// <summary>The organisation named by id, which is the one this server is.</summary>
    /// <remarks>
    /// <b>The same document as <c>portals/self</c>, deliberately.</b> A second
    /// description of one organisation is a second thing to keep in step, and this
    /// server has exactly one — so the id is checked and the answer is the same
    /// document, rather than a copy assembled beside it.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="id">The organisation asked for.</param>
    /// <param name="directory">Where groups live, for the nested user document.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The portal document, or a refusal.</returns>
    private static async Task<IResult> OrganizationAsync(
        HttpContext context,
        string id,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        if (!string.Equals(id, PortalId(context), StringComparison.OrdinalIgnoreCase))
        {
            return Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message = "Organization does not exist or is inaccessible.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest);
        }

        return await PortalSelfAsync(context, directory, cancellation).ConfigureAwait(false);
    }

    /// <param name="context">The request.</param>
    /// <param name="directory">Where groups live.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The caller's own user document.</returns>
    private static async Task<IResult> CommunitySelfAsync(
        HttpContext context,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal == Principal.Anonymous)
        {
            // A portal answers this with an error rather than an empty user, and a
            // client uses it to decide whether its token is still good.
            return Results.Json(
                new { error = new { code = 499, message = "Token Required", details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status499ClientClosedRequest);
        }

        IReadOnlyList<object> groups =
            await MineAsync(context, directory, cancellation).ConfigureAwait(false);
        long storageUsage = await StorageUsageAsync(context, cancellation).ConfigureAwait(false);

        // <b>`userLicensedItems` only when asked for</b>, as a real portal answers (measured 2026-11-08): ArcGIS Field Maps
        // asks with `returnUserLicensedItems=true` after signing in, and offered no Collect while it was missing.
        if (string.Equals(context.Request.Query["returnUserLicensedItems"], "true", StringComparison.OrdinalIgnoreCase))
        {
            System.Text.Json.Nodes.JsonObject self = System.Text.Json.JsonSerializer.SerializeToNode(Self(context, current, groups, storageUsage))!.AsObject();
            self["userLicensedItems"] = System.Text.Json.JsonSerializer.SerializeToNode(LicensedItems());
            return Results.Text(self.ToJsonString(), "application/json; charset=utf-8");
        }

        return Results.Ok(Self(context, current, groups, storageUsage));
    }

    /// <summary>One user's profile.</summary>
    /// <remarks>
    /// <b>Only the caller's own, and that is a decision rather than a shortcut.</b>
    /// A portal lets members look each other up; this server has no such surface
    /// and inventing one here would publish the member list through a door nobody
    /// reviewed. Asking about somebody else gets the same answer as asking about a
    /// name that does not exist, which is the rule every other surface follows.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="username">Who is being asked about.</param>
    /// <param name="directory">Where groups live.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The profile.</returns>
    private static async Task<IResult> UserAsync(
        HttpContext context,
        string username,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal == Principal.Anonymous
            || !string.Equals(current.Principal.Name, username, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Json(
                new
                {
                    error = new
                    {
                        code = 400,
                        message = "User does not exist or is inaccessible.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status400BadRequest);
        }

        IReadOnlyList<object> groups =
            await MineAsync(context, directory, cancellation).ConfigureAwait(false);
        long storageUsage = await StorageUsageAsync(context, cancellation).ConfigureAwait(false);

        return Results.Ok(Self(context, current, groups, storageUsage));
    }

    /// <summary>
    /// The quota a member is told: 2 TB, the storage an ArcGIS Enterprise portal gives each member unless its administrator
    /// sets another.
    /// </summary>
    /// <remarks>
    /// <b>Told, not enforced, and that is the decision rather than an oversight.</b> This server has no storage quota: a
    /// document is bounded by its size limit and a scene package by <c>ScenePackageMaxMB</c>, not by what its owner already
    /// has. But ArcGIS Pro reads <c>storageQuota</c> less <c>storageUsage</c> from the member's own profile before it
    /// uploads a package, and with neither field present it refused a 4.6 kB scene layer package with
    /// <i>ERROR 001147: There is not enough space in your online account</i> before sending a byte (2026-11-09, Pro 3.7
    /// Share Package against dev). Enterprise's default was chosen by owner decision the same day over the free space of the
    /// server directories, which a site of several nodes cannot answer as one number.
    /// </remarks>
    internal const long StorageQuotaBytes = 2L * 1024 * 1024 * 1024 * 1024;

    /// <summary>What a member's own documents take, in bytes: the <c>storageUsage</c> of their profile.</summary>
    /// <remarks>
    /// Documents are the items this server keeps bytes for — files, packages, web scenes' and apps' JSON; a hosted layer's
    /// rows live in its table and are not counted, as no ArcGIS client is told a table's size here either.
    /// </remarks>
    /// <param name="context">The request, for the store and the caller.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The sum of the sizes of the documents the caller owns.</returns>
    private static async Task<long> StorageUsageAsync(HttpContext context, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        if (current.Principal == Principal.Anonymous
            || context.RequestServices.GetService<IDocumentStore>() is not { } documents)
        {
            return 0;
        }

        IReadOnlyList<Document> all = await documents.ListAsync(cancellation).ConfigureAwait(false);
        return all.Where(d => d.Owner == current.Principal.Id).Sum(d => Math.Max(0, d.Size));
    }

    /// <summary>The signed-in caller, as a portal describes one.</summary>
    /// <remarks>
    /// <b>The group list is here rather than on one document, and that is the point
    /// of putting it here.</b> A portal client reads the caller's groups from
    /// whichever of <c>portals/self</c>, <c>community/self</c> and
    /// <c>community/users/{{name}}</c> it happens to use, and a decision that shows
    /// up in one of the three is a decision that looks unimplemented from the other
    /// two. This carried no group list at all until 2026-09-09 — absence rather than
    /// a false claim, but absence is what a client reads as *none*.
    /// <para>
    /// <b>The same holds for every other field, and it took a crash to learn it.</b> Until
    /// 2026-10-13 only <c>community/users/{{name}}</c> carried <c>orgId</c>; the user inside
    /// <c>portals/self</c> did not. Pro's Add Elevation Source dialog builds
    /// <c>portals/{{orgId}}/categorySchema</c> from that user, asked for
    /// <c>portals//categorySchema</c> and got a 404 in the same second it showed *Object
    /// reference not set* — the link is read from the request log, not from Pro's code. So
    /// there is one profile and three doors to it, not three profiles.
    /// </para>
    /// </remarks>
    /// <param name="context">The request, for the organisation's id.</param>
    /// <param name="current">Who is asking.</param>
    /// <param name="groups">Their groups, from <see cref="MineAsync"/>.</param>
    /// <param name="storageUsage">What their documents take, from <see cref="StorageUsageAsync"/>.</param>
    /// <returns>The user document.</returns>
    private static object Self(HttpContext context, RequestPrincipal current, IReadOnlyList<object> groups, long storageUsage)
    {
        bool administrator = current.Authorization.Allows(Privilege.AdminManageServer);

        // The name an administrator or a provider gave the member, as `community/users` already lists them. ArcGIS Pro shows
        // it beside the user name in its Portals list, and showed the user name twice (2026-12-31).
        string full = current.Principal.DisplayName is { Length: > 0 } named ? named : current.Principal.Name;
        string[] names = full.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new
        {
            // <b>A portal user has an id beside the name, and the ArcGIS API for Python
            // stops without it.</b> Its <c>User</c> asks <c>hasattr(self, "id")</c>, which
            // hydrates the record and raises <c>KeyError: 'id'</c> rather than answering
            // false — so <c>GIS(url, token=…)</c> failed in its own constructor, before a
            // single call reached a service (2026-10-14, arcgis 2.4.3). The same Guid that
            // owns this account's services, in the same form as an item id.
            id = current.Principal.Id.ToString("N"),
            username = current.Principal.Name,
            // ADR-202 condition 3: where an ArcGIS client looks for this member's favourites, `group:<favGroupId>`.
            favGroupId = FavoritesGroupOf(current.Principal.Id).ToString("N"),
            fullName = full,
            firstName = names.Length > 0 ? names[0] : full,
            lastName = names.Length > 1 ? names[1] : string.Empty,
            description = (string?)null,
            email = (string?)null,
            // A member of another organisation is that organisation's, as ArcGIS Online answers a member of another
            // organisation: told this one's id, a client takes them for a member of it (ADR-220 §5.6).
            orgId = current.HomeOrganisation is { } home
                && context.RequestServices.GetService<TenantDirectory>()?.All.FirstOrDefault(t => t.Key == home) is { } theirs
                    ? theirs.PortalId
                    : PortalId(context),
            role = RoleOf(current, administrator),
            roleId = RoleOf(current, administrator),

            // <b>What this account may do, and nothing it may not.</b> A client
            // reads these to decide which buttons to offer, so a generous list is a
            // set of actions that fail when somebody presses them — the same
            // failure as advertising an operator the filter reader refuses.
            privileges = PrivilegesOf(current, administrator, Publishing(context)),
            access = "private",
            provider = "arcgis",
            // <b>`userType` is the account kind and the licence is `userLicenseTypeId`</b>, as `community/users/{name}`
            // already said. Self wrote `creatorUT` into `userType` and no licence at all, and ArcGIS Field Maps, reading
            // the licence from self, offered a member who may edit no Collect button (2026-11-08, on an emulator).
            userType = "arcgisonly",
            userLicenseTypeId = LicenseTypeIdOf(current.Authorization.UserType),
            level = "2",
            disabled = false,
            // ADR-269 condition 2: Pro's Share Package reads these before it uploads (see StorageQuotaBytes).
            storageUsage,
            storageQuota = StorageQuotaBytes,
            units = "metric",
            culture = "en",
            region = string.Empty,

            // <b>The same groups <see cref="GroupsAsync"/> lists, from the same
            // read.</b> This was an empty array until 2026-09-09 with a comment
            // admitting it was not a claim that the account has no groups — which is
            // precisely what a client reads an empty array as. A field that has to
            // be explained in a comment is a field that is lying to somebody who
            // cannot read the comment.
            groups,
        };
    }

    /// <summary>The ArcGIS role this account is reported under: <c>org_admin</c>, <c>org_publisher</c> or <c>org_user</c>.</summary>
    /// <remarks>
    /// <b>A publisher was reported as a user — the ArcGIS veteran's review of 2026-11-02, G.</b> ArcGIS names three
    /// built-in roles, and a client that reads <c>role</c> rather than the privilege list — the ArcGIS API for Python's
    /// <c>user.role</c>, and scripts that branch on it before calling <c>publish</c> — took a member who may publish for
    /// one who may not. <c>org_publisher</c> follows this server's own <see cref="Privilege.ContentPublishFeatures"/>,
    /// as <c>portal:publisher:publishFeatures</c> in the privilege list does; an administrator stays <c>org_admin</c>.
    /// </remarks>
    internal static string RoleOf(RequestPrincipal current, bool administrator) =>
        administrator ? "org_admin"
        : current.Authorization.Allows(Privilege.ContentPublishFeatures) ? "org_publisher"
        : "org_user";

    /// <summary>
    /// A portal's subscription, of which this server has none.
    /// </summary>
    /// <remarks>
    /// <b>An empty truth rather than a 404.</b> This product is given away
    /// (Q-73), so there is no subscription to describe — but a client that gets no
    /// answer at all concludes the portal is broken, and it asks four times before
    /// deciding. Saying *in house, active, no expiry* is what a portal nobody
    /// invoices looks like.
    /// </remarks>
    private static IResult SubscriptionAsync(HttpContext context, string id) =>
        IsThisPortal(context, id)
            ? Results.Ok(new
            {
                id = PortalId(context),
                type = "In House",
                state = "active",
                expDate = -1,
                maxUsersPerLevel = new { },

                // What an Enterprise portal answers (an organization's QA Enterprise 12.0, 2026-11-12): no organisation
                // capabilities. ADR-299.
                orgCapabilities = Array.Empty<string>(),
            })
            : Unknown("Organization");

    /// <summary>The organisation's roles, as the portal's <c>Roles</c> resource lists them — D-523.</summary>
    /// <remarks>
    /// <para>
    /// <b>The roles ArcGIS lists here, which are not all of them.</b> Esri's reference says the resource "lists the
    /// organization's custom roles", and its example names Viewer and Data Editor beside custom ones: an ArcGIS portal's
    /// pre-built custom roles. Administrator, Publisher and User are its three built-in roles, which a member reads as
    /// <c>org_admin</c>, <c>org_publisher</c> and <c>org_user</c> (<see cref="RoleOf"/>) and which the list leaves out. This
    /// server's five (ADR-018 §3c) are read the same way: <c>viewer</c> and <c>data_editor</c> are listed with every role an
    /// administrator made, and <c>user</c>, <c>publisher</c> and <c>administrator</c> are not. INFERRED, from the reference's
    /// sentence and its example.
    /// </para>
    /// <para>
    /// <b>The role's name is its id</b>, since this server keys a role by its name. <c>created</c> and <c>modified</c> are
    /// left out rather than invented, because no role here keeps either. <c>returnPrivileges=true</c> is refused by name:
    /// a role's privileges are this server's (ADR-018), and a list in ArcGIS's words is per member, not per role
    /// (<see cref="PrivilegesOf"/>). INFERRED, both.
    /// </para>
    /// <para>
    /// <b>To members only.</b> Who may read the list is not stated on Esri's page; a portal keeps its organisation to its
    /// members, and so does this one. A refusal is a JSON error with HTTP 200, as ArcGIS answers it.
    /// </para>
    /// </remarks>
    private static async Task<IResult> RolesAsync(HttpContext context, string id, IRoleDirectory roles, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!IsThisPortal(context, id))
        {
            return PortalError(400, "Organization does not exist or is inaccessible.");
        }

        if (current.Principal.IsAnonymous)
        {
            return PortalError(403, "You do not have permissions to access this resource or perform this operation.");
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        string Sent(string key) => form.TryGetValue(key, out Microsoft.Extensions.Primitives.StringValues posted) && posted.Count > 0
            ? posted.ToString()
            : context.Request.Query[key].ToString();

        if (string.Equals(Sent("returnPrivileges").Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            return PortalError(400, "'returnPrivileges' is not offered: a role's privileges are listed in Server › Roles, and "
                + "portals/self names the ones the caller holds.");
        }

        int start = int.TryParse(Sent("start"), out int s) && s >= 1 ? s : 1;
        int num = int.TryParse(Sent("num"), out int n) && n >= 0 ? Math.Min(n, 100) : 10;

        RoleGrant[] listed = [.. (await roles.ListAsync(cancellation).ConfigureAwait(false))
            .Where(r => r.Name is not (Roles.User or Roles.Publisher or Roles.Administrator))];

        RoleGrant[] page = [.. listed.Skip(start - 1).Take(num)];
        int next = start - 1 + page.Length;

        return Results.Ok(new
        {
            total = listed.Length,
            start,
            num = page.Length,
            nextStart = next < listed.Length ? next + 1 : -1,
            roles = page.Select(r => new { id = r.Name, name = r.Name, description = r.Description }),
        });
    }

    /// <summary>The regions this portal can be set to: the world, which is the only one it has.</summary>
    /// <remarks>An array rather than an object, as Portal answers it.</remarks>
    private static IResult RegionsAsync() =>
        Results.Ok(new[] { new { region = "WO", localizedName = "World" } });

    /// <summary>The servers federated with this portal: none that hosts, because nothing is published from Pro.</summary>
    /// <remarks>
    /// <b>An answer, and an empty one</b> (2026-10-17, Q-176). ADR-040 §4f left this route unanswered so that Pro
    /// would not offer a publishing path this server cannot serve; commit <c>f5adfb37</c> answered it with this
    /// server as the <c>HOSTING_SERVER</c>, to stop Pro's Add Data dialog spinning on a 404. Pro then opened
    /// <i>Share As Web Layer</i> against dev.graticula.com with "(Hosting Server)" chosen — the owner's screen — and
    /// asked <c>/admin/generateToken</c> as the first step of a publish that <c>addItem</c>, <c>createService</c>
    /// and <c>shareItems</c>, none of them served, would have failed. An empty list is what §4f called the quieter
    /// answer: the route still answers 200, so whatever spun on the 404 has its document, and no server is offered
    /// to publish to. When publishing from Pro is served, this lists the server again.
    /// </remarks>
    private static IResult ServersAsync(HttpContext context, string id) =>
        IsThisPortal(context, id)
            ? Results.Ok(new
            {
                // Listed only while Pro's publishing calls are being recorded (dev, PortalEndpoints.ProCapture).
                servers = Publishing(context)
                    ? new object[]
                    {
                        new
                        {
                            id = PortalId(context),
                            name = context.Request.Host.Value,
                            url = $"{context.Request.Scheme}://{context.Request.Host}/arcgis",
                            // The server's base, as a real portal lists it (an organization's QA Enterprise 12.0, 2026-11-12): Pro
                            // appends /admin itself. ADR-299.
                            adminUrl = $"{context.Request.Scheme}://{context.Request.Host}/arcgis",
                            isHosted = true,
                            serverType = "ArcGIS",
                            serverRole = "HOSTING_SERVER",
                            serverFunction = string.Empty,
                        },
                    }
                    : Array.Empty<object>(),
            })
            : Unknown("Organization");

    /// <summary>The resources an organisation has stored, which is none: ArcGIS's empty page of them.</summary>
    private static IResult ResourcesAsync(HttpContext context, string id) =>
        IsThisPortal(context, id)
            ? Results.Ok(new { total = 0, start = 1, num = 0, nextStart = -1, resources = Array.Empty<object>() })
            : Unknown("Organization");

    /// <summary>The item categories the organisation has defined — ADR-202; empty when it has none.</summary>
    private static IResult CategorySchemaAsync(HttpContext context, string id) =>
        IsThisPortal(context, id)
            ? Results.Ok(new { categorySchema = Annotations(context).Schema() })
            : Unknown("Organization");

    /// <summary>The items' terms of use and categories as held — ADR-202.</summary>
    private static ItemAnnotations Annotations(HttpContext context) =>
        context.RequestServices.GetRequiredService<ItemAnnotations>();

    /// <summary>
    /// The caller's groups, which are [ADR-036](../../docs/adr/ADR-036-groups.md)'s
    /// groups and not a second kind.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner decision, 2026-09-09: *gruplarımızı göster*.</b> This answered with
    /// an empty list until then, and the emptiness was the problem —
    /// [ADR-036](../../docs/adr/ADR-036-groups.md)'s groups are real, a service can
    /// be shared with one, and *this portal has no groups* was therefore false. A
    /// 404 was worse: it says *this is not a portal*. What was missing was never
    /// code but a decision about whether ours **are** portal groups or merely
    /// resemble them, and the decision is that they are, published read-only, with
    /// the fields this server actually holds and none invented to fill a shape.
    /// [ADR-040](../../docs/adr/ADR-040-the-portal-surface-is-how-arcgis-pro-connects.md)
    /// §4a carries the mapping and the four places it is imperfect.
    /// </para>
    /// <para>
    /// <b>Read-only, and that is the boundary rather than an omission.</b> A portal
    /// creates, joins and shares through this surface; here a group is made on the
    /// admin API, where the privilege model that governs it lives. Accepting a
    /// create here would be a second write path to the same table with a different
    /// authorization story, which is how two surfaces come to disagree.
    /// </para>
    /// <para>
    /// <b>Anonymous gets the public groups</b> — ADR-199, 2026-10-18. It got an empty list from 2026-08-25, when
    /// [Q-119](../../docs/open-questions.md) removed the *anybody* visibility; the owner brought it back for open-data
    /// portals, and this listing is where it happens.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="directory">Where groups live.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The listing.</returns>
    private static async Task<IResult> GroupsAsync(
        HttpContext context,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        IReadOnlyList<object> mine =
            await MineAsync(context, directory, cancellation).ConfigureAwait(false);

        string query = context.Request.Query["q"].ToString();

        if (query.Length == 0 && context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation)
                .ConfigureAwait(false);

            query = form["q"].ToString();
        }

        // <b>The same reader the item search uses, unchanged.</b> It works by
        // reflection over the object that will be serialised, so a group is filtered
        // by the fields a group publishes — and a clause it cannot evaluate returns
        // nothing rather than everything, which is the rule that keeps `type:Feature
        // Service` from matching every group on the server.
        // ADR-184 §5.4: the gallery group to every signed-in caller the portal names it to; never signed out (Q-174).
        if (await GalleryGroupAsync(context, directory, mine, cancellation).ConfigureAwait(false) is { } gallery)
        {
            mine = [.. mine, gallery];
        }

        if (PortalQuery.Refusal(query) is { } rangeWhy)
        {
            return PortalError(400, rangeWhy);
        }

        List<object> results = [.. mine.Where(group => PortalQuery.Matches(group, query))];

        // start, num and sortField as ArcGIS reads them — PortalPage (V-83); until 2026-10-17 every group, -1.
        PortalPage.Page page = PortalPage.Of(results, context, context.Request.HasFormContentType ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false) : null);

        return Results.Ok(new
        {
            query,
            total = page.Total,
            start = page.Start,
            num = page.Num,
            nextStart = page.NextStart,
            results = page.Results,
        });
    }

    /// <summary>One group this caller may see, by the rule the listing uses — the same objects, chosen by id.</summary>
    private static async Task<IResult> GroupAsync(
        HttpContext context, IGroupDirectory directory, string id, CancellationToken cancellation)
    {
        IReadOnlyList<object> mine = await MineAsync(context, directory, cancellation).ConfigureAwait(false);

        if (await GalleryGroupAsync(context, directory, mine, cancellation).ConfigureAwait(false) is { } gallery)
        {
            mine = [.. mine, gallery];
        }

        return mine.FirstOrDefault(group => PortalQuery.Matches(group, $"id:{id}")) is { } found
            ? Results.Ok(found)
            : Unknown("Group");
    }

    /// <summary>
    /// The groups this caller may see, as portal groups.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Never widened for an administrator, and the admin API is.</b>
    /// <c>ListAsync</c>'s second argument is *list every group on the server*, and
    /// <c>/admin/groups</c> passes it when the caller holds
    /// <c>admin:manageAllContent</c>. This face passes false whoever is asking,
    /// because Pro files the result under *My Groups* — an administrator who saw
    /// every group here would be shown other people's groups as their own.
    /// </para>
    /// <para>
    /// <b>Groups the caller is outside are included, and they carry it.</b> The
    /// directory already returns organisation-visible groups to a non-member with
    /// <see cref="GroupStanding.Outside"/>, which is portal discoverability exactly.
    /// ADR-036 §4g's line — seeing that a group exists is not reading what is in it
    /// — is kept by what <see cref="Group"/> publishes: no member list, no item
    /// list, and no counts of either.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="directory">Where groups live.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The groups, oldest listing order preserved.</returns>
    private static async Task<IReadOnlyList<object>> MineAsync(
        HttpContext context,
        IGroupDirectory directory,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        IReadOnlyList<GroupSummary> mine = await directory
            .ListAsync(current.Principal.Id, all: false, cancellation)
            .ConfigureAwait(false);

        // ADR-199: a signed-out caller finds the public groups and no others — outside each, so the member list is
        // withheld as it is from any outsider.
        // The gallery group is not among them even when public: Q-174 keeps the basemap choice from a signed-out
        // caller, and nothing since has said otherwise (ADR-199 §2, INFERRED).
        if (current.Principal.IsAnonymous)
        {
            Guid? gallery = (await GalleryAsync(context, cancellation).ConfigureAwait(false)).Group;
            mine = [.. mine.Where(group => group.Visibility == GroupVisibility.Public && group.Id != gallery)];
        }

        return [.. mine.Select(group => Group(context, group))];
    }

    /// <summary>
    /// One of our groups, in the shape a portal client reads.
    /// </summary>
    /// <remarks>
    /// <b>The mapping is <see cref="PortalGroup"/>, and it is a type of its own for
    /// <see cref="PortalQuery"/>'s reason.</b> It needs nothing from a request but
    /// the caller's name and the portal's id, so keeping it here would make a web
    /// host the only way to assert it — and it is the part with four documented
    /// imperfections to hold still.
    /// </remarks>
    /// <param name="context">The request, for the caller and the portal id.</param>
    /// <param name="group">The group.</param>
    /// <returns>The portal group.</returns>
    private static object Group(HttpContext context, GroupSummary group) => PortalGroup.Of(
        group,
        PortalId(context),
        context.Features.Get<RequestPrincipal>()!.Principal.Name);

    /// <summary>One user's content, which is the items they own.</summary>
    /// <remarks>
    /// <para>
    /// <b>*Items they own*, since 2026-09-09 — it was every item they could see, and
    /// that is what a portal calls something else.</b> A portal's content listing is
    /// per-owner; this answered with everything visible, so Pro's *My Content* showed
    /// a colleague's services beside the caller's own and the two sets coincided only
    /// on a single-operator deployment. [Q-127](../../docs/open-questions.md).
    /// </para>
    /// <para>
    /// <b>A service with no owner belongs to nobody rather than to everybody.</b>
    /// `PublishedService.Owner` is null for anything published before ownership
    /// existed, and those are excluded here — they appear in `search`, where the
    /// question being asked is *what is there* rather than *what is mine*.
    /// </para>
    /// </remarks>
    private static Task<IResult> UserContentAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        IContentFolderStore folders,
        string username,
        CancellationToken cancellation) =>
        ListUserContentAsync(context, catalog, maps, coverages, folders, username, null, cancellation);

    /// <summary>One of the caller's content folders — ADR-114.</summary>
    private static Task<IResult> UserFolderContentAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        IContentFolderStore folders,
        string username,
        string folderId,
        CancellationToken cancellation) =>
        Guid.TryParse(folderId, out Guid id)
            ? ListUserContentAsync(context, catalog, maps, coverages, folders, username, id, cancellation)
            : Task.FromResult(Unknown("Folder"));

    private static async Task<IResult> ListUserContentAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        IContentFolderStore folders,
        string username,
        Guid? folderId,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal == Principal.Anonymous
            || !string.Equals(current.Principal.Name, username, StringComparison.OrdinalIgnoreCase))
        {
            return Unknown("User");
        }

        // ADR-214 §5c: `inRecycleBin=true` lists the member's recycle bin instead (PortalEndpoints.RecycleBin).
        if (folderId is null && AsksForRecycleBin(context))
        {
            return await RecycleBinListingAsync(context, current, username, cancellation).ConfigureAwait(false);
        }

        IReadOnlyList<PublishedService>? visible =
            await VisibleAsync(context, catalog, cancellation).ConfigureAwait(false);

        IReadOnlyList<PublishedCoverage>? images =
            await VisibleCoveragesAsync(context, coverages, cancellation).ConfigureAwait(false);

        if (visible is null || images is null)
        {
            return Unavailable();
        }

        IReadOnlyList<ContentFolder> mine = await folders.ListAsync(current.Principal.Id, cancellation).ConfigureAwait(false);
        ContentFolder? here = folderId is { } asked ? mine.FirstOrDefault(f => f.Id == asked) : null;

        if (folderId is not null && here is null)
        {
            return Unknown("Folder");
        }

        // <b>Owned, not visible.</b> `VisibleAsync` has already applied sharing, so
        // this narrows a set the caller may see to the subset they published — which
        // is the whole difference between *My Content* and *the catalogue*.
        //
        // <b>And in the folder asked for — ADR-114</b>: the root lists what is in no folder, as Portal's does.
        //
        // <b>Each with the id its comments are kept under</b> (ADR-267 condition 2), so the page says what the item's own
        // page says about its comments and metadata, read in two statements for the whole listing before it is sorted.
        // ADR-286: which of the caller's maps have Field Maps tasks, asked once for the listing.
        WebMap[] ownMaps =
        [
            .. (await ReadableMapsAsync(context, maps, cancellation).ConfigureAwait(false))
                .Where(map => map.Owner == current.Principal.Id && map.ContentFolder == folderId),
        ];
        IReadOnlySet<Guid> tasked = await TaskedMapsAsync(context, ownMaps, cancellation).ConfigureAwait(false);
        (IReadOnlySet<Guid> editableMaps, IReadOnlySet<Guid> offlineMaps) = await MapFactsAsync(context, ownMaps, cancellation).ConfigureAwait(false);

        List<(object Item, Guid? Id)> owned =
        [
            .. visible
                .Where(service => service.Owner is { } owner && owner == current.Principal.Id
                    && service.ContentFolder == folderId)
                .SelectMany(service => ListedFacesOf(service).Select(face => (Item(context, service, face), (Guid?)service.Id))),

            // <b>And the maps they saved — ADR-079</b>, which have an owner of their own and no
            // service behind them.
            .. ownMaps.Select(map => (MapItem(context, map, tasks: tasked.Contains(Guid.Parse(map.Id)), offline: offlineMaps.Contains(Guid.Parse(map.Id)), editable: editableMaps.Contains(Guid.Parse(map.Id))), ItemGuidOf(map.Id))),

            // And the map areas of those maps, beside them — ADR-288 §11a.
            .. (await MapAreaItemsAsync(context, ownMaps, cancellation).ConfigureAwait(false)).Select(a => (a.Item, (Guid?)a.Id)),

            // And their documents — ADR-188.
            .. (await ReadableDocumentsAsync(context, cancellation).ConfigureAwait(false))
                .Where(document => document.Owner == current.Principal.Id && document.ContentFolder == folderId)
                .Select(document => (DocumentItem(context, document), ItemGuidOf(document.Id))),

            // And the image services they registered — V-80 — in the content folder they were moved to (ADR-114).
            .. images
                .Where(coverage => coverage.Owner is { } owner && owner == current.Principal.Id
                    && coverage.ContentFolder == folderId)
                .Select(coverage => (CoverageItem(context, coverage), (Guid?)coverage.ServiceId)),
        ];

        List<object> items = [.. await WithCommentsAndMetadataAsync(context, owned, cancellation).ConfigureAwait(false)];

        PortalPage.Page page = PortalPage.Of(items, context);

        return Results.Ok(new
        {
            username,
            total = page.Total,
            start = page.Start,
            num = page.Num,
            nextStart = page.NextStart,
            currentFolder = here is null ? null : Folder(here, current.Principal.Name),
            items = page.Results,
            folders = mine.Select(f => Folder(f, current.Principal.Name)),
        });
    }

    /// <summary>A content folder as Portal writes one.</summary>
    private static object Folder(ContentFolder folder, string username) => new
    {
        username,
        id = folder.Id.ToString("N"),
        title = folder.Title,
        created = folder.Created.ToUnixTimeMilliseconds(),
    };

    /// <summary>The signed-in caller, when they are the user named in the path; otherwise null.</summary>
    private static RequestPrincipal? Self(HttpContext context, string username)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return current.Principal == Principal.Anonymous
            || !string.Equals(current.Principal.Name, username, StringComparison.OrdinalIgnoreCase)
            ? null
            : current;
    }

    /// <summary>Who is acting on the content a <c>content/users/{username}</c> path names, and whose content it is.</summary>
    /// <param name="Caller">The signed-in caller, whose privileges every per-item check still reads.</param>
    /// <param name="Owner">The account the path names: the caller's own, or the member an administrator acts for.</param>
    /// <param name="OwnerName">That account's name, as it is held.</param>
    internal sealed record ActingFor(RequestPrincipal Caller, Guid Owner, string OwnerName);

    /// <summary>
    /// The caller acting on <paramref name="username"/>'s content: themselves, or an administrator who may manage all
    /// content acting for a member of the request's organisation; otherwise null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The ArcGIS veteran's review of 2026-11-02, A: an administrator could not act through the owner's path.</b>
    /// Every item write under <c>content/users/{username}</c> asked <see cref="Self(HttpContext, string)"/> first, which
    /// refuses a path that names anybody but the caller — so <see cref="Manages"/>, which honours
    /// <see cref="Privilege.AdminManageAllContent"/>, was never reached. ArcGIS builds these paths from the item's owner
    /// (the ArcGIS API for Python's <c>item.update</c>, <c>item.delete</c>, <c>item.move</c> and <c>item.share</c> all
    /// write <c>content/users/{owner}/items/{id}/…</c>), so an administrator's script was told the owner did not exist.
    /// </para>
    /// <para>
    /// <b>A bare name, found inside the request's organisation only</b> — through
    /// <c>graticula_principal_named</c>, ADR-204 §5e item 16, which <see cref="IIdentityStore.FindForLoginAsync"/>
    /// asks. A name with <c>\</c> is how an outsider is named there, and an administrator of this organisation does not
    /// act on another organisation's content through it, so it is refused before anything is looked up. Everybody
    /// else is refused exactly as before: the same <c>User does not exist</c>, whether or not the member exists.
    /// </para>
    /// </remarks>
    private static async Task<ActingFor?> ActingForAsync(HttpContext context, string username, CancellationToken cancellation)
    {
        if (Self(context, username) is { } self)
        {
            return new ActingFor(self, self.Principal.Id, self.Principal.Name);
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!MayActForAnother(current, username)
            || context.RequestServices.GetService<IIdentityStore>() is not { } identity)
        {
            return null;
        }

        return await identity.FindForLoginAsync(username.Trim(), cancellation).ConfigureAwait(false) is { } found
            && found.Principal.Kind != PrincipalKind.Anonymous
                ? new ActingFor(current, found.Principal.Id, found.Principal.Name)
                : null;
    }

    /// <summary>
    /// Whether the caller may act for another member at all — signed in, holding
    /// <see cref="Privilege.AdminManageAllContent"/>, and naming them by a bare name — before anybody is looked up.
    /// </summary>
    internal static bool MayActForAnother(RequestPrincipal current, string username) =>
        current.Principal != Principal.Anonymous
        && current.Principal.Kind != PrincipalKind.Anonymous
        && current.Authorization.Allows(Privilege.AdminManageAllContent)
        && !string.IsNullOrWhiteSpace(username)
        && !username.Contains('\\', StringComparison.Ordinal);

    private static IResult PortalError(int code, string message) => Results.Json(
        new { error = new { code, message, details = Array.Empty<string>() } });

    /// <summary>Portal's <c>createFolder</c> — ADR-114.</summary>
    private static async Task<IResult> CreateFolderAsync(
        HttpContext context, IContentFolderStore folders, string username, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your content from another site.");
        }

        if (Self(context, username) is not { } current)
        {
            return Unknown("User");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        string title = form["title"].ToString().Trim();

        if (title.Length is 0 or > 128)
        {
            return PortalError(400, "A folder's title is between 1 and 128 characters.");
        }

        if (await folders.CreateAsync(current.Principal.Id, title, cancellation).ConfigureAwait(false) is not { } made)
        {
            return PortalError(409, $"Folder '{title}' already exists.");
        }

        return Results.Ok(new { success = true, folder = Folder(made, current.Principal.Name) });
    }

    /// <summary>Portal's folder <c>delete</c> — only when it is empty (ADR-114 §5.2).</summary>
    private static async Task<IResult> DeleteFolderAsync(
        HttpContext context, IContentFolderStore folders, string username, string folderId, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your content from another site.");
        }

        if (Self(context, username) is not { } current
            || !Guid.TryParse(folderId, out Guid id)
            || await folders.FindAsync(id, cancellation).ConfigureAwait(false) is not { } folder
            || folder.Owner != current.Principal.Id)
        {
            return Unknown("Folder");
        }

        return await folders.DeleteAsync(folder.Id, cancellation).ConfigureAwait(false) == ContentFolderWrite.NotEmpty
            ? PortalError(409, $"Folder '{folder.Title}' is not empty. Move its items out first; deleting a folder never deletes an item here.")
            : Results.Ok(new { success = true, folder = Folder(folder, current.Principal.Name) });
    }

    /// <summary>Portal's item <c>move</c> — ADR-114.</summary>
    private static async Task<IResult> MoveItemAsync(
        HttpContext context, IContentFolderStore folders, CatalogFallback published, IWebMapStore maps,
        string username, string id, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your content from another site.");
        }

        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return Unknown("User");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        (Guid? to, IResult? refused) = await MoveTargetAsync(form["folder"].ToString(), acting.Owner, folders, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        string? error = await MoveOneAsync(id, to, acting.Owner, folders, published, maps, context.RequestServices.GetService(typeof(ICoverageCatalog)) as ICoverageCatalog, cancellation, context.RequestServices.GetService(typeof(IDocumentStore)) as IDocumentStore).ConfigureAwait(false);

        return error is null
            ? Results.Ok(new { success = true, itemId = id, owner = acting.OwnerName, folder = to?.ToString("N") })
            : PortalError(400, error);
    }

    /// <summary>Portal's <c>moveItems</c> — ADR-114, one result per item.</summary>
    private static async Task<IResult> MoveItemsAsync(
        HttpContext context, IContentFolderStore folders, CatalogFallback published, IWebMapStore maps,
        string username, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your content from another site.");
        }

        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return Unknown("User");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        (Guid? to, IResult? refused) = await MoveTargetAsync(form["folder"].ToString(), acting.Owner, folders, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        List<object> results = [];

        foreach (string id in form["items"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string? error = await MoveOneAsync(id, to, acting.Owner, folders, published, maps, context.RequestServices.GetService(typeof(ICoverageCatalog)) as ICoverageCatalog, cancellation, context.RequestServices.GetService(typeof(IDocumentStore)) as IDocumentStore).ConfigureAwait(false);
            results.Add(error is null
                ? new { itemId = id, success = true, error = (object?)null }
                : new { itemId = id, success = false, error = (object?)new { code = 400, message = error } });
        }

        return Results.Ok(new { results });
    }

    /// <summary>The folder a move names: <c>/</c> or empty for the root, or one of the owner's folders.</summary>
    private static async Task<(Guid? To, IResult? Refused)> MoveTargetAsync(
        string raw, Guid owner, IContentFolderStore folders, CancellationToken cancellation)
    {
        string folder = raw.Trim();

        if (folder.Length == 0 || folder == "/")
        {
            return (null, null);
        }

        return Guid.TryParse(folder, out Guid id)
            && await folders.FindAsync(id, cancellation).ConfigureAwait(false) is { } found
            && found.Owner == owner
            ? (id, null)
            : (null, Unknown("Folder"));
    }

    /// <summary>
    /// Moves one of <paramref name="owner"/>'s items by its portal id, or says why not — the caller's own, or, for an
    /// administrator acting through the owner's path (<see cref="ActingForAsync"/>), the member's, into the member's folder.
    /// </summary>
    private static async Task<string?> MoveOneAsync(
        string id, Guid? to, Guid owner, IContentFolderStore folders, CatalogFallback published,
        IWebMapStore maps, ICoverageCatalog? coverages, CancellationToken cancellation, IDocumentStore? documents = null)
    {
        if (Guid.TryParse(id, out Guid serviceId)
            && (await published.ListServicesAsync(cancellation).ConfigureAwait(false)).Services?.FirstOrDefault(s => s.Id == serviceId) is { } service)
        {
            return service.Owner != owner
                ? "Item does not exist or is inaccessible."
                : await folders.MoveServiceAsync(service.Id, to, cancellation).ConfigureAwait(false) ? null : "Item does not exist or is inaccessible.";
        }

        // An image service's item id is derived from its coverage (ADR-129: it moved nowhere, being looked for among
        // feature services only).
        if (coverages is not null
            && (await coverages.ListAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(c => string.Equals(CoverageItemId(c), id, StringComparison.OrdinalIgnoreCase)) is { } image)
        {
            return image.Owner != owner
                ? "Item does not exist or is inaccessible."
                : await folders.MoveServiceAsync(image.ServiceId, to, cancellation).ConfigureAwait(false) ? null : "Item does not exist or is inaccessible.";
        }

        // A document, as a map (ADR-188). Its id is a uuid as well, so it is looked for only once no service has it.
        if (documents is not null
            && await documents.FindAsync(id.ToLowerInvariant(), cancellation).ConfigureAwait(false) is { } document)
        {
            return document.Owner == owner
                && await folders.MoveDocumentAsync(document.Id, to, cancellation).ConfigureAwait(false)
                    ? null
                    : "Item does not exist or is inaccessible.";
        }

        return await maps.FindAsync(id, cancellation).ConfigureAwait(false) is { } map && map.Owner == owner
            ? (await folders.MoveMapAsync(map.Id, to, cancellation).ConfigureAwait(false) ? null : "Item does not exist or is inaccessible.")
            : "Item does not exist or is inaccessible.";
    }

    /// <summary>The catalogue cannot be read and nothing is remembered.</summary>
    /// <remarks>
    /// <b>Not <see cref="Unknown"/>, which is what this would otherwise have become.</b> Every
    /// answer on this face is a filtered listing, so an unreadable catalogue used to arrive as
    /// an empty one — a search with no results, an item that *does not exist or is
    /// inaccessible*. Both are claims, and during an outage both are false. 503 is the only
    /// answer that says *ask again*. [D-127](../../docs/architecture-debt.md).
    /// </remarks>
    /// <returns>The refusal.</returns>
    private static IResult Unavailable() => Results.Json(
        new
        {
            error = new
            {
                code = 503,
                message =
                    "The catalogue is not reachable and this server has no remembered listing "
                    + "to answer from, so it cannot say what it publishes. Retry shortly; see "
                    + "/healthz/ready.",
                details = Array.Empty<string>(),
            },
        },
        statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult Unknown(string what) => Results.Json(
        new
        {
            error = new
            {
                code = 400,
                message = what + " does not exist or is inaccessible.",
                details = Array.Empty<string>(),
            },
        },
        statusCode: StatusCodes.Status400BadRequest);

    /// <summary>One portal item, with what it was made from.</summary>
    /// <remarks>
    /// <b>The source rides with the item because a second reader needs it</b> — OGC API Records (ADR-177)
    /// links a record to its service's other faces, and which faces a service answers is a property of the
    /// service, not of the item a portal client reads. Exactly one of <paramref name="Service"/>,
    /// <paramref name="Map"/> and <paramref name="Coverage"/> is set.
    /// </remarks>
    /// <param name="Id">The item's id.</param>
    /// <param name="Item">The item, as a portal search writes it.</param>
    /// <param name="Service">The service it is a face of, or null.</param>
    /// <param name="Face">Which face of <paramref name="Service"/> it is: FeatureServer, MapServer or VectorTileServer.</param>
    /// <param name="Map">The saved web map it is, or null.</param>
    /// <param name="Coverage">The image service it is, or null.</param>
    /// <param name="Document">The document it is, or null — ADR-188.</param>
    internal sealed record PortalListed(
        string Id,
        object Item,
        PublishedService? Service = null,
        string? Face = null,
        WebMap? Map = null,
        PublishedCoverage? Coverage = null,
        Document? Document = null);

    /// <summary>
    /// Every portal item this caller may see that satisfies a query, or null when a catalogue cannot be read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The one listing, read by the portal's search and by OGC API Records — ADR-177, 2026-10-06.</b> It was
    /// the body of <see cref="SearchAsync"/>; it moved here so that a record exists exactly when this search
    /// would show its item to the same caller, which a second listing could only promise.
    /// </para>
    /// <para>
    /// <b>Services, then saved web maps, then image services</b>, each under its own face's sharing rule, as the
    /// search has always listed them. <c>group:</c> reaches a service's groups only, as it did before the move.
    /// </para>
    /// </remarks>
    /// <param name="context">The request, whose caller decides what is visible.</param>
    /// <param name="catalog">The service catalogue.</param>
    /// <param name="maps">The saved web maps.</param>
    /// <param name="coverages">The image services.</param>
    /// <param name="query">A portal search query, or empty for everything.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The items, or null — the caller answers 503 in its own words (D-127).</returns>
    internal static async Task<IReadOnlyList<PortalListed>?> ListAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        string? query,
        CancellationToken cancellation)
    {
        IReadOnlyList<PublishedService>? visible =
            await VisibleAsync(context, catalog, cancellation).ConfigureAwait(false);

        IReadOnlyList<PublishedCoverage>? images =
            await VisibleCoveragesAsync(context, coverages, cancellation).ConfigureAwait(false);

        if (visible is null || images is null)
        {
            return null;
        }

        // ADR-202 condition 3: the caller's favourites answer `group:<favGroupId>`. Only among what this search already
        // lists, and only for this caller, so the favourites "group" lets nobody read anything — the reason a real group
        // was not used for them.
        (Guid favorites, HashSet<Guid> favored) = await FavoritesAsync(context, cancellation).ConfigureAwait(false);

        IReadOnlyCollection<Guid>? With(IReadOnlyCollection<Guid>? shared, Guid item) =>
            favored.Contains(item) ? [.. shared ?? [], favorites] : shared;

        // <b>Every candidate first, then the query</b> (ADR-267 condition 2): an item's comment count and its `Metadata`
        // keyword are read for all of them in two statements before matching, so `typekeywords:Metadata` finds what the
        // item's own page says and `sortField=numComments` orders by the truth. Each candidate carries the id its
        // comments are kept under — a service's own, whatever the face; an image service's, which holds none, so it says 0.
        List<(object Item, Guid? Comments, IReadOnlyCollection<Guid>? Shared, Func<object, PortalListed> Listed)> candidates = [];

        foreach (PublishedService service in visible)
        {
            foreach (string face in ListedFacesOf(service))
            {
                candidates.Add((Item(context, service, face), service.Id, With(service.SharedWith, service.Id),
                    item => new PortalListed(ItemIdOf(service, face), item, Service: service, Face: face)));
            }
        }

        int services = candidates.Count;

        // Saved web maps, under the same query and the same sharing rule (ADR-079 §5.3).
        //
        // <b>With the groups they are shared into, since 2026-10-13</b> (D-292). A map and an image service
        // carry `SharedWith` as a service does, and passing none here made `group:` match services alone, so a
        // group member looking for a map shared with the group found nothing.
        IReadOnlyList<WebMap> readableMaps = await ReadableMapsAsync(context, maps, cancellation).ConfigureAwait(false);

        // ADR-286: Field Maps' Tasks filter reads the search result's keywords, so which maps have tasks is asked here,
        // once for every map the search could list.
        IReadOnlySet<Guid> withTasks = await TaskedMapsAsync(context, readableMaps, cancellation).ConfigureAwait(false);
        (IReadOnlySet<Guid> editableMaps, IReadOnlySet<Guid> offlineMaps) = await MapFactsAsync(context, readableMaps, cancellation).ConfigureAwait(false);

        foreach (WebMap map in readableMaps)
        {
            candidates.Add((MapItem(context, map, tasks: withTasks.Contains(Guid.Parse(map.Id)), offline: offlineMaps.Contains(Guid.Parse(map.Id)), editable: editableMaps.Contains(Guid.Parse(map.Id))), Guid.Parse(map.Id), With(map.SharedWith, Guid.Parse(map.Id)),
                item => new PortalListed(map.Id, item, Map: map)));
        }

        // ADR-288 §11a: the map areas of the maps this caller may open, and their packages, under the same query.
        foreach ((object areaItem, Guid areaId) in await MapAreaItemsAsync(context, [.. readableMaps], cancellation).ConfigureAwait(false))
        {
            candidates.Add((areaItem, areaId, null, item => new PortalListed(areaId.ToString("N"), item)));
        }

        // Documents, under the same query and the same rule as maps (ADR-188).
        foreach (Document document in await ReadableDocumentsAsync(context, cancellation).ConfigureAwait(false))
        {
            candidates.Add((DocumentItem(context, document), Guid.Parse(document.Id), With(document.SharedWith, Guid.Parse(document.Id)),
                item => new PortalListed(document.Id, item, Document: document)));
        }

        // Image services, under the same query and the rule their own face reads by — V-80.
        foreach (PublishedCoverage coverage in images)
        {
            candidates.Add((CoverageItem(context, coverage), coverage.ServiceId, With(coverage.SharedWith, coverage.ServiceId),
                item => new PortalListed(CoverageItemId(coverage), item, Coverage: coverage)));
        }

        IReadOnlyList<object> described = await WithCommentsAndMetadataAsync(
            context, [.. candidates.Select(c => (c.Item, c.Comments))], cancellation).ConfigureAwait(false);

        List<PortalListed> results = [];
        int at = 0;

        // Services first, then the gallery's basemaps, then maps, documents and image services, as the search has always
        // listed them.

        for (; at < services; at++)
        {
            if (PortalQuery.Matches(described[at], query, candidates[at].Shared))
            {
                results.Add(candidates[at].Listed(described[at]));
            }
        }

        // ADR-184: the gallery's vector tile services as its Web Maps, to a search that looks in the gallery.
        results.AddRange(await BasemapsListedAsync(context, visible, query, cancellation).ConfigureAwait(false));

        for (; at < candidates.Count; at++)
        {
            if (PortalQuery.Matches(described[at], query, candidates[at].Shared))
            {
                results.Add(candidates[at].Listed(described[at]));
            }
        }

        return results;
    }

    /// <summary>
    /// The id a member's favourites answer to as a group, ArcGIS's <c>favGroupId</c> — derived from the member's own id, so
    /// it is stable, is nobody else's, and names no row (ADR-202 condition 3).
    /// </summary>
    internal static Guid FavoritesGroupOf(Guid principal)
    {
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"graticula-favorites:{principal:N}"), hash);
        return new Guid(hash[..16]);
    }

    /// <summary>The caller's favourites group and the items in it; nothing for a signed-out caller.</summary>
    private static async Task<(Guid Group, HashSet<Guid> Items)> FavoritesAsync(HttpContext context, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return (Guid.Empty, []);
        }

        IReadOnlyList<(Guid Item, string Kind, DateTimeOffset Added)> favorites = await context.RequestServices
            .GetRequiredService<IItemAnnotationStore>().FavoritesAsync(current.Principal.Id, cancellation).ConfigureAwait(false);

        return (FavoritesGroupOf(current.Principal.Id), [.. favorites.Select(f => f.Item)]);
    }

    /// <summary>Published services, as portal items.</summary>
    private static async Task<IResult> SearchAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        CancellationToken cancellation)
    {
        string query = context.Request.Query["q"].ToString();
        IFormCollection? form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : null;

        if (query.Length == 0 && form is not null)
        {
            query = form["q"].ToString();
        }

        // The ArcGIS veteran's review of 2026-11-02, E: categories and (ADR-271) bbox narrow; filter is refused by name.
        PortalSearchParameters.Narrowing narrowing = PortalSearchParameters.Of(context, form);

        if (narrowing.Refused is { } refusedWhy)
        {
            return PortalError(400, refusedWhy);
        }

        // ADR-214 §5b: a range this cannot evaluate is refused by name, not answered with nothing.
        if (PortalQuery.Refusal(query) is { } rangeWhy)
        {
            return PortalError(400, rangeWhy);
        }

        if (await ListAsync(context, catalog, maps, coverages, query, cancellation).ConfigureAwait(false)
            is not { } listed)
        {
            return Unavailable();
        }

        // ADR-271: the box is the last narrowing, so its extents are read for what q and categories already matched.
        IReadOnlyList<PortalListed> narrowed = [.. listed.Where(entry => PortalSearchParameters.InCategories(entry.Item, narrowing.Categories))];

        if (narrowing.Box is { } box)
        {
            narrowed = await PortalSpatialSearch.WithinAsync(context, narrowed, box, cancellation).ConfigureAwait(false);
        }

        List<object> results = [.. narrowed.Select(entry => entry.Item)];
        PortalPage.Page page = PortalPage.Of(results, context, form);

        return Results.Ok(new
        {
            query,
            total = page.Total,
            start = page.Start,
            num = page.Num,
            nextStart = page.NextStart,
            results = page.Results,
        });
    }

    /// <summary>
    /// One group's items: the portal's search, narrowed to what is shared with the group — ADR-184.
    /// </summary>
    /// <remarks>
    /// <b>The same listing and the same sharing rule as <see cref="SearchAsync"/></b>, with the group as one more
    /// clause, so an item is in a group's search exactly when <c>search?q=group:</c> would find it.
    /// </remarks>
    private static async Task<IResult> GroupSearchAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        IGroupDirectory directory,
        string groupId,
        CancellationToken cancellation)
    {
        string asked = context.Request.Query["q"].ToString();
        IFormCollection? form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : null;

        if (asked.Length == 0 && form is not null)
        {
            asked = form["q"].ToString();
        }

        if (!Guid.TryParse(groupId, out Guid group))
        {
            return Unknown("Group");
        }

        // <b>A signed-out caller searches only a group it may find</b> — the ArcGIS veteran's review of 2026-11-03. This
        // answered the basemap gallery's items to a signed-out caller while community/groups said the group does not
        // exist, which Q-174 decided it does not for them (ADR-184 §5.4). A signed-in caller is unchanged: every item is
        // still under its own sharing, and their favourites answer as a group no directory lists.
        if (context.Features.Get<RequestPrincipal>()?.Principal.IsAnonymous != false
            && !(await MineAsync(context, directory, cancellation).ConfigureAwait(false))
                .Any(found => PortalQuery.Matches(found, $"id:{group:N}")))
        {
            return Unknown("Group");
        }

        // The same narrowing as the portal's search (PortalSearchParameters): a group's search takes the same parameters.
        PortalSearchParameters.Narrowing narrowing = PortalSearchParameters.Of(context, form);

        if (narrowing.Refused is { } refusedWhy)
        {
            return PortalError(400, refusedWhy);
        }

        // ADR-214 §5b: a range this cannot evaluate is refused by name, not answered with nothing.
        if (PortalQuery.Refusal(asked) is { } rangeWhy)
        {
            return PortalError(400, rangeWhy);
        }

        string query = string.IsNullOrWhiteSpace(asked) ? $"group:{group:N}" : $"group:{group:N} AND ({asked})";

        if (await ListAsync(context, catalog, maps, coverages, query, cancellation).ConfigureAwait(false)
            is not { } listed)
        {
            return Unavailable();
        }

        // ADR-271: the box is the last narrowing, so its extents are read for what q and categories already matched.
        IReadOnlyList<PortalListed> narrowed = [.. listed.Where(entry => PortalSearchParameters.InCategories(entry.Item, narrowing.Categories))];

        if (narrowing.Box is { } box)
        {
            narrowed = await PortalSpatialSearch.WithinAsync(context, narrowed, box, cancellation).ConfigureAwait(false);
        }

        List<object> results = [.. narrowed.Select(entry => entry.Item)];
        PortalPage.Page page = PortalPage.Of(results, context, form);

        return Results.Ok(new
        {
            query = asked,
            total = page.Total,
            start = page.Start,
            num = page.Num,
            nextStart = page.NextStart,
            results = page.Results,
        });
    }

    private static async Task<IResult> ItemAsync(
        HttpContext context,
        CatalogFallback catalog,
        ServiceContexts contexts,
        Graticula.Geometries.IProjector projector,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        Graticula.Platform.Admin.IAdminCatalog admin,
        string id,
        CancellationToken cancellation)
    {
        // <b>A saved web map first, because it does not need the catalogue</b> — ADR-079. One the
        // caller may not read falls through to the services and ends at the same refusal as an id
        // that names nothing.
        if (await ReadableMapAsync(context, maps, id, cancellation).ConfigureAwait(false) is { } map)
        {
            // ADR-267: with its comments counted and its metadata said, as Portal's item is.
            return Results.Ok(await WithCommentsAndMetadataAsync(
                context,
                MapItem(context, map, MapExtent(map.Document),
                    tasks: (await TaskedMapsAsync(context, [map], cancellation).ConfigureAwait(false)).Count > 0,
                    offline: (await MapFactsAsync(context, [map], cancellation).ConfigureAwait(false)).Offline.Count > 0),
                Guid.Parse(map.Id), cancellation).ConfigureAwait(false));
        }

        // ADR-288 §11a: a preplanned map area, or a package taken from one, seen exactly when its map is.
        if (await ReadableMapAreaAsync(context, id, cancellation).ConfigureAwait(false) is { } areaItem)
        {
            return Results.Ok(await WithCommentsAndMetadataAsync(context, areaItem.Item, areaItem.Id, cancellation).ConfigureAwait(false));
        }

        // A document, as a map: it needs no catalogue either (ADR-188).
        if (await ReadableDocumentAsync(context, id, cancellation).ConfigureAwait(false) is { } document)
        {
            return Results.Ok(await WithCommentsAndMetadataAsync(
                context, DocumentItem(context, document), Guid.Parse(document.Id), cancellation).ConfigureAwait(false));
        }

        // A service definition added and not yet published, to its owner: needs no catalogue either (StagedItem).
        if (StagedItem(context, id) is { } staged)
        {
            return Results.Ok(staged);
        }

        IReadOnlyList<PublishedService>? visible =
            await VisibleAsync(context, catalog, cancellation).ConfigureAwait(false);

        if (visible is null)
        {
            return Unavailable();
        }

        foreach (PublishedService service in visible)
        {
            foreach ((string itemId, object _) in ItemsOf(context, service))
            {
                if (string.Equals(itemId, id, StringComparison.OrdinalIgnoreCase))
                {
                    double[][] extent = await ExtentAsync(service, contexts, projector, cancellation)
                        .ConfigureAwait(false);

                    return Results.Ok(await WithCommentsAndMetadataAsync(context, await WithProtectionAsync(
                        ItemsOf(context, service, extent)
                            .First(face => string.Equals(face.Id, id, StringComparison.OrdinalIgnoreCase)).Item,
                        service, admin, cancellation).ConfigureAwait(false), service.Id, cancellation).ConfigureAwait(false));
                }
            }
        }

        // ADR-184: a gallery entry, which is a Web Map of one of these services.
        if (await BasemapServiceAsync(context, visible, id, cancellation).ConfigureAwait(false) is { } basemap)
        {
            return Results.Ok(BasemapItem(context, basemap));
        }

        IReadOnlyList<PublishedCoverage>? images =
            await VisibleCoveragesAsync(context, coverages, cancellation).ConfigureAwait(false);

        if (images is null)
        {
            return Unavailable();
        }

        if (images.FirstOrDefault(coverage => string.Equals(CoverageItemId(coverage), id, StringComparison.OrdinalIgnoreCase))
            is { } image)
        {
            return Results.Ok(CoverageItem(
                context, image, await CoverageExtentAsync(image, projector, cancellation).ConfigureAwait(false)));
        }

        // ADR-325 §5.12: an image service the portal promised this caller for GenerateRaster.
        if (await PromisedItemAsync(context, id, images, projector, cancellation).ConfigureAwait(false) is { } promised)
        {
            return Results.Ok(promised);
        }

        // <b>The same answer whether it does not exist or is not visible.</b> A
        // caller who may not see an item must not be able to tell the two apart,
        // which is the rule every other surface here applies.
        return ItemRefused(context);
    }

    /// <summary>
    /// What a caller is told about an item it may not read, or one that is not there: the same answer for both.
    /// </summary>
    /// <remarks>
    /// <b>An anonymous caller is told that signing in would help — ADR-321 §5.5.</b> A Maps SDK page offers its viewer
    /// sign-in only for an answer that says permission is missing; given 400 *does not exist* for a private web map, an
    /// Experience Builder experience drew "Creating map failed" and never asked (measured 2026-11-24). ArcGIS portals
    /// answer an anonymous read of a private item 403 <c>GWM_0003</c>. Here a missing id gets it too, so an anonymous
    /// caller still cannot tell a private item from no item; a signed-in caller keeps the 400, since signing in again
    /// would not help them.
    /// </remarks>
    internal static IResult ItemRefused(HttpContext context)
    {
        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();

        if (current is null || current.Principal == Principal.Anonymous)
        {
            return Results.Json(
                new
                {
                    error = new
                    {
                        code = 403,
                        messageCode = "GWM_0003",
                        message = "You do not have permissions to access this resource or perform this operation.",
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: StatusCodes.Status403Forbidden);
        }

        return Unknown("Item");
    }

    /// <summary>The file name an item's <c>thumbnail</c> field names, under <c>info/</c>.</summary>
    internal const string ThumbnailFile = "thumbnail.png";

    /// <summary>
    /// The picture of a service item: its first drawable layer's kept thumbnail.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Visible exactly when the item is.</b> The service is found in the same list
    /// <see cref="ItemAsync"/> searches, so an item the caller may not see has no picture either, and the
    /// answer is the same 404 whether it does not exist or is not visible.
    /// </para>
    /// <para>
    /// <b>The first layer that has geometry and answers <c>Query</c></b>, in the order of its id. ArcGIS draws
    /// an item thumbnail of the whole service; this server draws per layer, and a service's first layer is
    /// what its item page already shows. A service with none — a table only, or every layer refusing
    /// queries — names no thumbnail on its item, so a client does not ask.
    /// </para>
    /// </remarks>
    private static async Task ItemThumbnailAsync(
        HttpContext context,
        CatalogFallback catalog,
        ServiceContexts contexts,
        Graticula.Cartography.IMapCanvasFactory canvases,
        ServiceThumbnails held,
        HostSettings settings,
        IWebMapStore maps,
        string id,
        string file,
        CancellationToken cancellation)
    {
        // ADR-119: a web map's own picture, to whoever may open the map.
        if (string.Equals(file, ThumbnailFile, StringComparison.OrdinalIgnoreCase)
            && (await ReadableMapsAsync(context, maps, cancellation).ConfigureAwait(false))
                .FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) is { HasThumbnail: true } map
            && await maps.ThumbnailAsync(map.Id, cancellation).ConfigureAwait(false) is { } png)
        {
            await Results.Bytes(png, "image/png").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // D-321: a document's picture its owner gave it, to whoever may open the document.
        if (string.Equals(file, ThumbnailFile, StringComparison.OrdinalIgnoreCase)
            && WebMaps.IsId(id)
            && context.RequestServices.GetService(typeof(IDocumentStore)) is IDocumentStore documents
            && await documents.FindAsync(id, cancellation).ConfigureAwait(false) is { HasThumbnail: true })
        {
            await AdminEndpoints.DocumentThumbnailAsync(context, id, documents, cancellation).ConfigureAwait(false);
            return;
        }

        // ADR-126: an image service's picture is the image itself, drawn whole as it is styled.
        if (string.Equals(file, ThumbnailFile, StringComparison.OrdinalIgnoreCase)
            && context.RequestServices.GetService(typeof(ICoverageCatalog)) is ICoverageCatalog coverages
            && (await VisibleCoveragesAsync(context, coverages, cancellation).ConfigureAwait(false) ?? [])
                .FirstOrDefault(c => string.Equals(CoverageItemId(c), id, StringComparison.OrdinalIgnoreCase)) is { } image)
        {
            IServiceProvider services = context.RequestServices;
            await ImageServerEndpoints.PreviewAsync(
                    context, image, image.Style ?? "stretch:auto", 400, 266,
                    (Graticula.Coverages.ICoverageReaderFactory)services.GetService(typeof(Graticula.Coverages.ICoverageReaderFactory))!,
                    canvases,
                    (Graticula.Geometries.IProjector)services.GetService(typeof(Graticula.Geometries.IProjector))!,
                    (ConnectionBudget)services.GetService(typeof(ConnectionBudget))!,
                    settings,
                    cancellation)
                .ConfigureAwait(false);
            return;
        }

        IReadOnlyList<PublishedService>? visible = string.Equals(file, ThumbnailFile, StringComparison.OrdinalIgnoreCase)
            ? await VisibleAsync(context, catalog, cancellation).ConfigureAwait(false)
            : [];

        if (visible is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        PublishedService? basemap = await BasemapServiceAsync(context, visible, id, cancellation).ConfigureAwait(false);

        foreach (PublishedService service in visible)
        {
            if ((service != basemap
                    && !ItemsOf(context, service).Any(face => string.Equals(face.Id, id, StringComparison.OrdinalIgnoreCase)))
                || Pictured(service) is not { } layer)
            {
                continue;
            }

            ServiceThumbnails.Held? picture = await ThumbnailEndpoints.DrawAndKeepAsync(
                layer, contexts, canvases, held, settings, cancellation).ConfigureAwait(false);

            if (picture is not null)
            {
                await ThumbnailEndpoints.AnswerAsync(context, picture, cancellation).ConfigureAwait(false);
                return;
            }

            break;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    /// <summary>The layer a service item's picture is drawn from, or null when it has none to draw.</summary>
    /// <param name="service">The service.</param>
    /// <returns>Its first layer with geometry that answers <c>Query</c>.</returns>
    internal static PublishedLayer? Pictured(PublishedService service) =>
        service.Layers
            .Where(layer => layer.Definition.GeometryColumn is { Length: > 0 }
                && !CapabilityCeilings.Refuses(layer, "Query"))
            .OrderBy(layer => layer.LayerIndex)
            .FirstOrDefault();

    /// <summary>
    /// An item's data document, which for a service pointer is empty.
    /// </summary>
    /// <remarks>
    /// <b>The visibility check is the same one as for the item itself.</b> An
    /// empty answer is still an answer, and an empty answer about an item this
    /// caller may not see would tell them it exists.
    /// </remarks>
    private static async Task<IResult> ItemDataAsync(
        HttpContext context,
        CatalogFallback catalog,
        IWebMapStore maps,
        ICoverageCatalog coverages,
        string id,
        CancellationToken cancellation)
    {
        // <b>A web map's data is its document, as it was saved</b> — which is what an ArcGIS client
        // reads to open it (ADR-079 §5.3). Written as the stored text rather than re-serialised, so
        // the fields this server does not read reach the client as they were saved.
        if (await ReadableMapAsync(context, maps, id, cancellation).ConfigureAwait(false) is { } map)
        {
            return Results.Content(map.Document ?? "{}", "application/json; charset=utf-8");
        }

        // ADR-288 §11a: a package's data is its file, streamed with ranges. A Map Area's data is the `mapAreas` object read on an
        // Enterprise 12.1 portal (research note section 5a.1, D-408): its tile scale, refresh parameters and whether its
        // scheduled updates are on.
        if (await ReadableMapAreaAsync(context, id, cancellation).ConfigureAwait(false) is { } areaData)
        {
            return areaData.Package is { } package
                ? MapAreaPackageFile(context, package)
                : Results.Content(MapAreaDataText(areaData.Area), "application/json; charset=utf-8");
        }

        // <b>A document's data is its file</b> (ADR-188), and it leaves as every document does: a download, never a
        // page (DocumentDownload).
        Document? document = await ReadableDocumentAsync(context, id, cancellation).ConfigureAwait(false);

        // A package above the document limit is a file in the server directories, not bytes in the store (ADR-274).
        if (document is { ContentFile: not null } && !Documents.IsThreeDPackage(document.Kind))
        {
            return DocumentDownload.FileResult(document, PortalError(404, $"The file of '{document.Title}' is missing from the server directories."));
        }

        if (document is not null
            && context.RequestServices.GetService(typeof(IDocumentStore)) is IDocumentStore documents
            && await documents.ContentAsync(document.Id, cancellation).ConfigureAwait(false) is { } content)
        {
            // ADR-270 §5.4: a scene layer package is listed as the Scene Service it serves, and a Scene Service item's data is
            // its layer's settings, not a file — the Maps SDK reads it as JSON when a scene layer is added by its item, and
            // refused the package's bytes ("PK…" is not valid JSON). The package downloads from the document's own address.
            if (Documents.IsThreeDPackage(document.Kind))
            {
                return Results.Content("{}", "application/json; charset=utf-8");
            }

            // ADR-264: an app's data is its JSON, read by its client as a web map's is; a link with none is an empty object.
            return Documents.IsApp(document.Kind)
                ? Results.Content(content.Length == 0 ? "{}" : System.Text.Encoding.UTF8.GetString(content), "application/json; charset=utf-8")
                : DocumentDownload.Result(document, content);
        }

        IReadOnlyList<PublishedService>? visible =
            await VisibleAsync(context, catalog, cancellation).ConfigureAwait(false);

        if (visible is null)
        {
            return Unavailable();
        }

        foreach (PublishedService service in visible)
        {
            if (ItemsOf(context, service).Any(face => string.Equals(face.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.Ok(new { });
            }
        }

        if (await BasemapServiceAsync(context, visible, id, cancellation).ConfigureAwait(false) is { } basemap)
        {
            return Results.Ok(BasemapData(context, basemap));
        }

        IReadOnlyList<PublishedCoverage>? images =
            await VisibleCoveragesAsync(context, coverages, cancellation).ConfigureAwait(false);

        if (images is null)
        {
            return Unavailable();
        }

        if (images.Any(coverage => string.Equals(CoverageItemId(coverage), id, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.Ok(new { });
        }

        // ADR-325 §5.12, D-523: an image service promised to this caller for GenerateRaster has an image service item's data,
        // nothing, before it is written and after. The Python API reads it before and after the run, and was answered
        // "does not exist" for the item it had just been given.
        if (context.Features.Get<RequestPrincipal>() is { Principal.IsAnonymous: false } caller
            && context.RequestServices.GetService<RasterOutputReservations>()?.Find(id, caller.Principal.Id) is not null)
        {
            return Results.Ok(new { });
        }

        return ItemRefused(context);
    }

    /// <summary>Every service this caller may see, running.</summary>
    /// <summary>Every service this caller may see, or null when the catalogue is unreadable.</summary>
    /// <remarks>
    /// <b>Null rather than empty, because on this face they read the same and mean the
    /// opposite.</b> [D-127](../../docs/architecture-debt.md): the caller answers
    /// <see cref="Unavailable"/> rather than an empty search.
    /// </remarks>
    private static async Task<IReadOnlyList<PublishedService>?> VisibleAsync(
        HttpContext context, CatalogFallback catalog, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        bool seesStopped = current.Authorization.Allows(Privilege.AdminManageServer);

        CatalogListing listing =
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false);

        if (listing.Services is not { } services)
        {
            return null;
        }

        if (listing.Blind)
        {
            ServiceLookup.SayAge(context, listing.Age);
        }

        return
        [
            .. services.Where(service =>
                (service.IsRunning || seesStopped)
                && LayerAccess
                    .Evaluate(
                        service.Sharing, service.Owner, current.Principal, current.Authorization,
                        service.SharedWith)
                    .IsAllowed()),
        ];
    }

    /// <summary>
    /// Every image service this caller may see, running unless the caller manages the server, or null when
    /// the coverage catalogue cannot be read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>V-80, the owner's decision of 2026-09-23: an image service is a portal item.</b> Coverages live in
    /// their own catalogue (ADR-043), and this face listed only <see cref="PublishedService"/>, so Pro's
    /// portal pane and the Python API's <c>search</c> could not find an ImageServer the directory listed.
    /// </para>
    /// <para>
    /// <b>The rule <c>ImageServerEndpoints.FindAsync</c> reads by</b> — <see cref="LayerAccess.Evaluate"/>
    /// over the coverage's sharing, owner and groups — so an item is listed exactly when its service answers. Its
    /// groups are its service's, shared as a feature service's are (ADR-124).
    /// </para>
    /// <para>
    /// <b>Null rather than empty, for the reason <see cref="VisibleAsync"/> gives</b> (D-127): a listing
    /// that silently lost every image service during an outage would say they do not exist.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<PublishedCoverage>?> VisibleCoveragesAsync(
        HttpContext context, ICoverageCatalog coverages, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        bool seesStopped = current.Authorization.Allows(Privilege.AdminManageServer);

        IReadOnlyList<PublishedCoverage> all;

        try
        {
            all = await coverages.ListAsync(cancellation).ConfigureAwait(false);
        }
        catch (System.Data.Common.DbException)
        {
            return null;
        }

        return
        [
            .. all.Where(coverage =>
                (coverage.Status == ServiceStatus.Started || seesStopped)
                && LayerAccess
                    .Evaluate(coverage.Sharing, coverage.Owner, current.Principal, current.Authorization, coverage.SharedWith)
                    .IsAllowed()),
        ];
    }

    /// <summary>An image service's item id: 32 hex characters derived from the coverage id.</summary>
    /// <remarks>
    /// <b>Derived rather than the coverage id itself</b>, as a further face's is (<see cref="FaceItemId"/>),
    /// so it can never equal a feature service's item id whichever table minted the two GUIDs.
    /// </remarks>
    /// <param name="coverage">The coverage.</param>
    /// <returns>The id.</returns>
    internal static string CoverageItemId(PublishedCoverage coverage) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{coverage.Id:N}/ImageServer")))[..32];

    /// <summary>The type keywords an image service item carries.</summary>
    internal static readonly string[] ImageServiceKeywords =
        ["ArcGIS Server", "Data", "Image Service", "Service"];

    /// <summary>One image service as a portal item.</summary>
    /// <remarks>
    /// <b>Owned by the same rule as a service's</b> (<see cref="Item"/>, Q-127). <b>Its description, tags and
    /// picture are its own</b> — ADR-126: they were written as null, empty and none, so an imagery item in Pro's
    /// portal pane had nothing to say about itself; the picture is the image drawn whole, as Display draws it.
    /// </remarks>
    private static object CoverageItem(HttpContext context, PublishedCoverage coverage, double[][]? extent = null)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return new
        {
            id = CoverageItemId(coverage),
            owner = !current.Principal.IsAnonymous && coverage.Owner == current.Principal.Id
                ? current.Principal.Name
                : "graticula",
            orgId = PortalId(context),
            title = coverage.ServiceName,
            name = coverage.ServiceName,
            type = "Image Service",
            // ADR-182: an elevation surface says so, as Esri's Terrain3D item does — "Elevation 3D Layer" is the keyword
            // ArcGIS Pro's elevation-source browser and the JavaScript SDK's portal-item loader recognise one by.
            typeKeywords = (string[])[
                .. ImageServiceKeywords,
                .. (coverage.Elevation ? ["Elevation 3D Layer"] : Array.Empty<string>()),
                .. (context.RequestServices.GetService(typeof(HostSettings)) is HostSettings settings
                    && CoverageAdminEndpoints.Uploaded(settings, coverage.Path) ? ["Hosted Service"] : Array.Empty<string>())],
            description = coverage.Description,
            snippet = Annotations(context).SummaryOf(coverage.ServiceId) ?? coverage.Description,
            accessInformation = coverage.CopyrightText,
            tags = coverage.Tags.Concat(coverage.Folder is null ? [] : new[] { coverage.Folder })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            categories = Annotations(context).CategoriesOf(coverage.ServiceId),
            licenseInfo = Annotations(context).LicenseOf(coverage.ServiceId),
            url = $"{Origin(context)}/rest/services/{coverage.QualifiedName}/ImageServer",
            thumbnail = $"thumbnail/{ThumbnailFile}",
            access = Access(coverage.Sharing),
            // An image service has no delete protection here, so false is the truth rather than a default.
            @protected = false,
            spatialReference = (string?)null,
            extent = extent ?? [],
            numViews = Views(context, coverage.ServiceId),
            size = -1,
            created = coverage.Created?.ToUnixTimeMilliseconds(),
            modified = coverage.Modified?.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>The requests a service has answered — ADR-135 — or zero before any were counted.</summary>
    private static long Views(HttpContext context, Guid serviceId) =>
        (context.RequestServices.GetService(typeof(ServiceUsageCounter)) as ServiceUsageCounter)?.Of(serviceId)?.Total ?? 0;

    /// <summary>An image service's extent in WGS 84, as an item document carries it, or empty.</summary>
    internal static async Task<double[][]> CoverageExtentAsync(
        PublishedCoverage coverage, Graticula.Geometries.IProjector projector, CancellationToken cancellation)
    {
        IReadOnlyList<Graticula.Geometries.Envelope?> geographic = await Graticula.Geometries.GeographicExtents
            .InWgs84Async(projector, [(coverage.Info.Srid, coverage.Info.Extent)], cancellation)
            .ConfigureAwait(false);

        return geographic is [{ } box]
            ? [[box.MinX, box.MinY], [box.MaxX, box.MaxY]]
            : [];
    }

    /// <summary>The type keywords ArcGIS gives a web map made in its own map viewer.</summary>
    /// <remarks>
    /// <b>Not <c>Offline</c>, <c>Collector</c> or <c>Data Editing</c></b>, which say the map was prepared
    /// for a field app; nothing here prepares one, and a client reading them would offer what it cannot do.
    /// </remarks>
    /// <summary>The type keywords for a web map whose document is at hand: <c>Collector</c> and <c>Data Editing</c> beside
    /// <see cref="WebMapKeywords"/> when it holds a feature layer or table.</summary>
    /// <summary>A map's keywords from its document, or from what the database said of it when a listing carries none (D-392).</summary>
    private static string[] KeywordsOf(WebMap map, bool? editable) =>
        map.Document is not null || editable is null ? WebMapKeywordsOf(map.Document) : editable.Value ? EditableWebMapKeywords : WebMapKeywords;

    internal static string[] WebMapKeywordsOf(string? document) =>
        HoldsFeatureLayer(document) ? EditableWebMapKeywords : WebMapKeywords;

    internal static readonly string[] EditableWebMapKeywords =
        ["ArcGIS Online", "Collector", "Data Editing", "Explorer Web Map", "Map", "Online Map", "Web Map"];

    /// <summary>Whether a Web Map JSON names an <c>ArcGISFeatureLayer</c> among its operational layers or tables.</summary>
    internal static bool HoldsFeatureLayer(string? document)
    {
        if (string.IsNullOrEmpty(document))
        {
            return false;
        }

        try
        {
            using JsonDocument parsed = JsonDocument.Parse(document);
            return Any(parsed.RootElement, "operationalLayers") || Any(parsed.RootElement, "tables");
        }
        catch (JsonException)
        {
            return false;
        }

        static bool Any(JsonElement root, string name) =>
            root.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            && list.EnumerateArray().Any(l => l.ValueKind == JsonValueKind.Object
                && (Feature(l) || (l.TryGetProperty("layers", out JsonElement inner) && inner.ValueKind == JsonValueKind.Array
                    && inner.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object && Feature(x)))));

        static bool Feature(JsonElement l) =>
            l.TryGetProperty("layerType", out JsonElement t) && t.ValueKind == JsonValueKind.String
                ? t.GetString() is "ArcGISFeatureLayer" or "OrientedImageryLayer"
                : l.TryGetProperty("url", out JsonElement u) && u.ValueKind == JsonValueKind.String
                    && u.GetString()!.Contains("/FeatureServer", StringComparison.OrdinalIgnoreCase);
    }

    internal static readonly string[] WebMapKeywords =
        ["ArcGIS Online", "Explorer Web Map", "Map", "Online Map", "Web Map"];

    /// <summary>Every saved web map this caller may read — ADR-079, under the rule services are read by.</summary>
    private static async Task<IReadOnlyList<WebMap>> ReadableMapsAsync(
        HttpContext context, IWebMapStore maps, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return
        [
            .. (await maps.ListAsync(cancellation).ConfigureAwait(false)).Where(map =>
                LayerAccess.Evaluate(map.Sharing, map.Owner, current.Principal, current.Authorization, map.SharedWith).IsAllowed()),
        ];
    }

    /// <summary>One saved web map with its document, if it exists and this caller may read it.</summary>
    private static async Task<WebMap?> ReadableMapAsync(
        HttpContext context, IWebMapStore maps, string id, CancellationToken cancellation)
    {
        string lower = (id ?? string.Empty).ToLowerInvariant();

        if (!WebMaps.IsId(lower))
        {
            return null;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return await maps.FindAsync(lower, cancellation).ConfigureAwait(false) is { } map
            && LayerAccess.Evaluate(map.Sharing, map.Owner, current.Principal, current.Authorization, map.SharedWith).IsAllowed()
                ? map
                : null;
    }

    /// <summary>Which of these maps carry Field Maps tasks — ADR-286 — in one question for all of them.</summary>
    private static async Task<IReadOnlySet<Guid>> TaskedMapsAsync(
        HttpContext context, IEnumerable<WebMap> maps, CancellationToken cancellation)
    {
        Guid[] ids = [.. maps.Select(m => Guid.TryParse(m.Id, out Guid id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];

        return ids.Length == 0 || context.RequestServices.GetService<IItemResourceStore>() is not { } resources
            ? new HashSet<Guid>()
            : await resources.ItemsHoldingAsync(ids, FieldMapsTasks.ResourcePath, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// For these maps: which hold a feature layer (so carry <c>Collector</c> and <c>Data Editing</c>, D-392) and which
    /// Field Maps may take offline — ADR-288: every feature layer they hold is a service on this server with sync on.
    /// </summary>
    /// <remarks>
    /// <b>Read from the database, not from the documents</b>, which a listing does not carry (D-392): the store answers
    /// each map's FeatureServer addresses. <b><c>Offline</c> is INFERRED</b> (Q-233): ArcGIS keeps it as a switch its
    /// owner turns in Map Viewer; here it follows the services, so there is nothing to store and nothing to fall out of
    /// step.
    /// </remarks>
    private static async Task<(IReadOnlySet<Guid> Editable, IReadOnlySet<Guid> Offline)> MapFactsAsync(
        HttpContext context, IEnumerable<WebMap> maps, CancellationToken cancellation)
    {
        HashSet<Guid> editable = [];
        HashSet<Guid> offline = [];
        WebMap[] all = [.. maps];
        if (all.Length == 0 || context.RequestServices.GetService<IWebMapStore>() is not { } store)
        {
            return (editable, offline);
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> urls =
            await store.FeatureServiceUrlsAsync([.. all.Select(m => m.Id)], cancellation).ConfigureAwait(false);

        HashSet<string>? synced = null;
        foreach (WebMap map in all)
        {
            if (!Guid.TryParse(map.Id, out Guid id) || !urls.TryGetValue(map.Id, out IReadOnlyList<string>? addresses)
                || addresses.Count == 0)
            {
                continue;
            }

            editable.Add(id);
            if (synced is null)
            {
                IReadOnlyList<PublishedService> services =
                    context.RequestServices.GetService<Graticula.Platform.Postgres.CatalogFallback>() is { } published
                        ? (await published.ListServicesAsync(cancellation).ConfigureAwait(false)).Services ?? []
                        : [];
                synced = new(services.Where(s => s.SyncEnabled).Select(s => s.QualifiedName), StringComparer.OrdinalIgnoreCase);
            }

            if (addresses.Select(ServiceOf).All(name => name is not null && synced.Contains(name)))
            {
                offline.Add(id);
            }
        }

        return (editable, offline);

        static string? ServiceOf(string url)
        {
            url = ArcGisAddresses.Hosted(url);
            int at = url.IndexOf("/rest/services/", StringComparison.OrdinalIgnoreCase);
            int end = url.IndexOf("/FeatureServer", StringComparison.OrdinalIgnoreCase);
            return at >= 0 && end > at ? url[(at + "/rest/services/".Length)..end] : null;
        }
    }

    /// <summary>A saved web map as a portal item of type <c>Web Map</c> — ADR-079 §5.3.</summary>
    /// <remarks>
    /// <b>The owner is named by the same rule as a service's</b> (<see cref="Item"/>, Q-127): the
    /// caller's own name on their own map, and the product's on anybody else's, so a public map does not
    /// publish its author's account name to whoever opens it anonymously. <b>No <c>url</c></b>: a web map
    /// is not a service, and its content is at <c>items/{id}/data</c>.
    /// </remarks>
    private static object MapItem(HttpContext context, WebMap map, double[][]? extent = null, bool tasks = false, bool offline = false, bool? editable = null)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return new
        {
            id = map.Id,

            // V-66: the organisation an item belongs to, which `orgid:` and `accountid:` search by.
            orgId = PortalId(context),
            owner = !current.Principal.IsAnonymous && map.Owner == current.Principal.Id
                ? current.Principal.Name
                : "graticula",

            // ADR-114: the owner's folder it is in, said only to its owner.
            // ADR-288: what the caller may do with the item, as Portal says it. On 2026-11-10 the same map offered *Add
            // offline area* in Field Maps on an Enterprise portal, which answers `admin` here to its owner, and not on
            // this server, where the field was absent — the first difference between the two items that was tried.
            itemControl = !current.Principal.IsAnonymous && map.Owner == current.Principal.Id ? "admin" : null,
            isOrgItem = true,
            ownerFolder = !current.Principal.IsAnonymous && map.Owner == current.Principal.Id && map.ContentFolder is { } inFolder
                ? inFolder.ToString("N")
                : null,
            title = map.Title,
            name = (string?)null,
            type = "Web Map",
            // ADR-286: `Tasks` beside the rest when the map carries Field Maps tasks.
            // ADR-288: and `Offline` when every feature layer it holds is sync-enabled.
            typeKeywords = offline
                ? [.. FieldMapsTasks.WithTasks(KeywordsOf(map, editable), tasks), "Offline"]
                : FieldMapsTasks.WithTasks(KeywordsOf(map, editable), tasks),
            // ADR-119: the description when there is one, the summary as before when not; and the picture.
            description = map.Description ?? map.Snippet,
            thumbnail = map.HasThumbnail ? $"thumbnail/{ThumbnailFile}" : null,
            snippet = map.Snippet,
            tags = map.Tags ?? [],
            categories = Annotations(context).CategoriesOf(Guid.Parse(map.Id)),
            licenseInfo = Annotations(context).LicenseOf(Guid.Parse(map.Id)),
            url = (string?)null,
            access = Access(map.Sharing),
            @protected = map.DeleteProtected,
            spatialReference = (string?)null,
            extent = extent ?? [],
            numViews = 0,
            size = -1,
            created = map.Created.ToUnixTimeMilliseconds(),
            modified = map.Modified.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>Every document this caller may read — ADR-188, under the rule maps are read by.</summary>
    /// <remarks>Empty when the store is not registered, which only a test host leaves out.</remarks>
    private static async Task<IReadOnlyList<Document>> ReadableDocumentsAsync(HttpContext context, CancellationToken cancellation)
    {
        if (context.RequestServices.GetService(typeof(IDocumentStore)) is not IDocumentStore documents)
        {
            return [];
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return
        [
            .. (await documents.ListAsync(cancellation).ConfigureAwait(false)).Where(document =>
                LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed()),
        ];
    }

    /// <summary>One document, if it exists and this caller may read it.</summary>
    private static async Task<Document?> ReadableDocumentAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        string lower = (id ?? string.Empty).ToLowerInvariant();

        if (!WebMaps.IsId(lower) || context.RequestServices.GetService(typeof(IDocumentStore)) is not IDocumentStore documents)
        {
            return null;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return await documents.FindAsync(lower, cancellation).ConfigureAwait(false) is { } document
            && LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed()
                ? document
                : null;
    }

    /// <summary>A document as a portal item of its ArcGIS type — <c>PDF</c>, <c>Microsoft Excel</c> and the rest (ADR-188).</summary>
    /// <remarks>
    /// <b>A map's item in every field it shares with one</b>, owner by the same rule (Q-127). <c>name</c> is the file's
    /// name, as Portal gives a file item, and <c>size</c> is real; the file is at <c>items/{id}/data</c>.
    /// </remarks>
    private static object DocumentItem(HttpContext context, Document document)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        bool mine = !current.Principal.IsAnonymous && document.Owner == current.Principal.Id;

        return new
        {
            id = document.Id,
            orgId = PortalId(context),
            owner = mine ? current.Principal.Name : "graticula",
            ownerFolder = mine && document.ContentFolder is { } inFolder ? inFolder.ToString("N") : null,
            title = document.Title,
            name = document.FileName,
            type = document.Kind.ArcGisType,
            // ADR-264: an app's or a link's own, which its client reads; a file's are what they always were.
            typeKeywords = document.TypeKeywords ?? (Documents.IsScenePackage(document.Kind)
                ? new[] { "Hosted Service", "Scene", "Scene Service", "Scene Layer Package" }
                : Documents.IsTilesArchive(document.Kind) ? new[] { "Hosted Service", "3D Tiles", "3DTiles Service", "IntegratedMesh" }
                // ADR-280: a 3D object layer, the associated layer of its scene layer.
                : Documents.IsMeshLayer(document.Kind) ? new[] { "Hosted Service", "Feature Service", "Data", "Service", "3DObject" }
                // ADR-322: a network analysis service, with the type keywords Esri's item-type list gives one.
                : Documents.IsNetworkService(document.Kind) ? [.. Documents.NetworkServiceKeywords]
                // ADR-326: a point-address locator, the geocode service it serves.
                : Documents.IsLocator(document.Kind) ? new[] { "Tool", "Service", "Geocoding Service", "Locator Service", "Hosted Service" }
                // ADR-324: a stream service, with the type keywords Esri's item-type list gives one.
                : Documents.IsStreamService(document.Kind) ? new[] { "Data", "Service", "Stream Service", "ArcGIS Server" }
                : Documents.IsApp(document.Kind) ? [] : new[] { "Data", "Document" }),
            description = document.Description ?? document.Snippet,
            thumbnail = document.HasThumbnail ? $"thumbnail/{ThumbnailFile}" : null,
            snippet = document.Snippet,
            tags = document.Tags ?? [],
            categories = Annotations(context).CategoriesOf(Guid.Parse(document.Id)),
            licenseInfo = Annotations(context).LicenseOf(Guid.Parse(document.Id)),
            // ADR-269: a scene layer package is the scene service it serves, at its own address.
            url = Documents.IsScenePackage(document.Kind) ? SceneServerEndpoints.AddressOf(context.Request, document.Id)
                : Documents.IsTilesArchive(document.Kind) ? SceneServerEndpoints.TilesetAddressOf(context.Request, document.Id)
                : Documents.IsMeshLayer(document.Kind) ? AdminEndpoints.MeshAddressOf(context.Request, document.Id)
                // ADR-322: the NAServer, kept as its path.
                : Documents.IsNetworkService(document.Kind) && document.Url is { } path ? Origin(context) + path
                : Documents.IsLocator(document.Kind) ? Geocoding.GeocodeServerEndpoints.LocatorAddress(Origin(context), document.Id)
                : Documents.IsStreamService(document.Kind) ? Graticula.Host.Streams.StreamServerEndpoints.AddressOf(context.Request, document.Id)
                : document.Url,
            access = Access(document.Sharing),
            @protected = document.DeleteProtected,
            spatialReference = (string?)null,
            extent = Array.Empty<double[]>(),
            numViews = 0,
            size = document.Size,
            created = document.Created.ToUnixTimeMilliseconds(),
            modified = document.Modified.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>
    /// A web map's initial view in WGS 84, as an item carries its extent, or empty when the document
    /// does not say one in a reference this can read without a projector.
    /// </summary>
    /// <remarks>
    /// <b>Only geographic and Web Mercator.</b> Those are what this viewer writes and what ArcGIS's own map
    /// viewer writes; a map saved in another reference keeps its view in its document, where a client
    /// reads it, and its item says <c>[]</c> as ArcGIS does for an extent it does not have.
    /// </remarks>
    /// <param name="document">The Web Map JSON.</param>
    /// <returns><c>[[xmin, ymin], [xmax, ymax]]</c>, or empty.</returns>
    internal static double[][] MapExtent(string? document)
    {
        if (string.IsNullOrEmpty(document))
        {
            return [];
        }

        try
        {
            using JsonDocument parsed = JsonDocument.Parse(document);

            if (!parsed.RootElement.TryGetProperty("initialState", out JsonElement state)
                || !state.TryGetProperty("viewpoint", out JsonElement viewpoint)
                || !viewpoint.TryGetProperty("targetGeometry", out JsonElement box)
                || !box.TryGetProperty("xmin", out JsonElement xmin)
                || !box.TryGetProperty("ymin", out JsonElement ymin)
                || !box.TryGetProperty("xmax", out JsonElement xmax)
                || !box.TryGetProperty("ymax", out JsonElement ymax)
                || xmin.ValueKind != JsonValueKind.Number)
            {
                return [];
            }

            int wkid = box.TryGetProperty("spatialReference", out JsonElement reference)
                && (reference.TryGetProperty("latestWkid", out JsonElement w)
                    || reference.TryGetProperty("wkid", out w))
                && w.ValueKind == JsonValueKind.Number
                    ? w.GetInt32()
                    : 4326;

            double[] corners = [xmin.GetDouble(), ymin.GetDouble(), xmax.GetDouble(), ymax.GetDouble()];

            if (wkid is 3857 or 102100 or 102113 or 900913)
            {
                const double Radius = 6378137.0;

                static double Longitude(double x) => x / Radius * 180.0 / Math.PI;
                static double Latitude(double y) => ((2 * Math.Atan(Math.Exp(y / Radius))) - (Math.PI / 2)) * 180.0 / Math.PI;

                corners = [Longitude(corners[0]), Latitude(corners[1]), Longitude(corners[2]), Latitude(corners[3])];
            }
            else if (wkid != 4326)
            {
                return [];
            }

            return
            [
                [Math.Max(-180, corners[0]), Math.Max(-90, corners[1])],
                [Math.Min(180, corners[2]), Math.Min(90, corners[3])],
            ];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    /// <summary>
    /// Every item a service is in the portal: its own, and one per further face it answers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One item per face since 2026-09-15, as ArcGIS lists a hosted feature layer, its map image
    /// layer and its vector tile layer as three items.</b> A service here answers as a FeatureServer,
    /// a MapServer where it has a drawable layer and a VectorTileServer where every layer tiles — the
    /// directory has listed all three — and the portal offered only the first, so Pro's portal pane had
    /// no vector tile layer or map image layer to add.
    /// </para>
    /// <para>
    /// <b>The service's own id is its primary item's, unchanged</b>, so every item a client already
    /// holds still resolves. A further face's id is derived from the service id and the face name, so it
    /// is the same on every request and on every node, and nothing new is stored.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="extent">The service's WGS 84 extent for the item document, or null on a listing.</param>
    /// <returns>Each item's id with the item.</returns>
    internal static IEnumerable<(string Id, object Item)> ItemsOf(
        HttpContext context, PublishedService service, double[][]? extent = null)
    {
        foreach (string face in FacesOf(service))
        {
            yield return (ItemIdOf(service, face), Item(context, service, face, extent));
        }
    }

    /// <summary>The faces a service is a portal item for, its primary face first.</summary>
    /// <remarks>
    /// <b>Named apart from <see cref="ItemsOf"/> on 2026-10-06</b> so that <see cref="ListAsync"/> can say which
    /// face each item is without parsing it back out of the item's <c>url</c> — ADR-177.
    /// </remarks>
    /// <param name="service">The service.</param>
    /// <returns>FeatureServer or VectorTileServer, then MapServer and VectorTileServer where it answers them.</returns>
    /// <remarks>
    /// <b>Only faces that answer, since 2026-10-13</b> (D-291). The primary face was listed unconditionally and the
    /// other two from the data alone, so a service whose owner turned its features off was an item whose address
    /// answered 404, and OGC API Records' <c>describes</c> link followed it there. The primary face's item keeps the
    /// service's own id when it is listed, and is simply absent when its face is off: the id resolves to what the
    /// face's own door would say.
    /// </remarks>
    internal static IEnumerable<string> FacesOf(PublishedService service)
    {
        string primary = PrimaryFace(service);

        if (primary == "VectorTileServer" ? ServiceFaces.AnswersTiles(service) : ServiceFaces.AnswersFeatures(service))
        {
            yield return primary;
        }

        if (primary != "MapServer" && ServiceFaces.AnswersMap(service))
        {
            yield return "MapServer";
        }

        if (primary != "VectorTileServer" && ServiceFaces.AnswersTiles(service))
        {
            yield return "VectorTileServer";
        }
    }

    /// <summary>
    /// The faces a search or a member's content lists: <see cref="FacesOf"/> without the map image face of a service
    /// that has a feature face — owner decision 2026-10-17, on the ArcGIS gap review's *triplicate items*.
    /// </summary>
    /// <remarks>
    /// <b>ArcGIS lists a hosted feature layer as one item</b>, and its vector tile layer as another when one is
    /// published; this listed a third, the map image face, beside every feature service, so Pro's catalogue showed each
    /// service three times. The map item still resolves by its id and its MapServer still answers — only a listing
    /// leaves it out. The vector tile item stays: the basemap gallery is made of them (ADR-184).
    /// </remarks>
    internal static IEnumerable<string> ListedFacesOf(PublishedService service)
    {
        List<string> faces = [.. FacesOf(service)];
        return faces.Contains("FeatureServer") ? faces.Where(face => face != "MapServer") : faces;
    }

    /// <summary>The item id of one face of a service: the service's own id for its primary face.</summary>
    /// <param name="service">The service.</param>
    /// <param name="face">The face.</param>
    /// <returns>The id.</returns>
    internal static string ItemIdOf(PublishedService service, string face) =>
        face == PrimaryFace(service) ? ItemId(service) : FaceItemId(service, face);

    /// <summary>
    /// A service's extent in WGS 84, as a portal item carries it: <c>[[xmin, ymin], [xmax, ymax]]</c>, or
    /// empty when no layer's extent is known.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>On the item document and not on a search, deliberately.</b> Each layer's extent comes from its
    /// described shape, which a cold cache reads from the source; a search listing every item would pay
    /// that for every layer on the server to fill a field the listing does not draw. The item document
    /// is what a client reads before adding the layer and zooming to it, so that is where it is paid.
    /// Search results carry <c>[]</c>, which is what ArcGIS sends for an extent it does not have.
    /// </para>
    /// <para>
    /// <b>The four corners projected, the same approximation WMS and WFS publish</b>
    /// (<see cref="Graticula.Geometries.GeographicExtents"/>), and a layer whose source cannot be read
    /// costs its own box and not the item.
    /// </para>
    /// </remarks>
    internal static async Task<double[][]> ExtentAsync(
        PublishedService service,
        ServiceContexts contexts,
        Graticula.Geometries.IProjector projector,
        CancellationToken cancellation)
    {
        List<(int Srid, Graticula.Geometries.Envelope? Extent)> extents = [];

        foreach (PublishedLayer layer in service.Layers)
        {
            try
            {
                (_, Graticula.Features.LayerDescription described) =
                    await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

                extents.Add((layer.Definition.Srid, described.Extent));
            }
            catch (Exception unreadable) when (unreadable is not OperationCanceledException)
            {
                extents.Add((layer.Definition.Srid, null));
            }
        }

        IReadOnlyList<Graticula.Geometries.Envelope?> geographic = await Graticula.Geometries.GeographicExtents
            .InWgs84Async(projector, extents, cancellation)
            .ConfigureAwait(false);

        Graticula.Geometries.Envelope?[] known = [.. geographic.Where(e => e is not null)];

        if (known.Length == 0)
        {
            return [];
        }

        return
        [
            [known.Min(e => e!.Value.MinX), known.Min(e => e!.Value.MinY)],
            [known.Max(e => e!.Value.MaxX), known.Max(e => e!.Value.MaxY)],
        ];
    }

    /// <summary>
    /// A service's folder and name in an item's address: its own, or for ArcGIS Pro and a hosted service with versions the
    /// one Pro looks for versions on (ADR-369 §5.11).
    /// </summary>
    private static string NamedFor(HttpContext context, PublishedService service, string face) =>
        service.BranchVersionedAt is not null && (face is "FeatureServer" or "MapServer")
        && string.Equals(service.Folder, Graticula.Api.ArcGis.FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase)
        && IsArcGisPro(context.Request.Headers.UserAgent.ToString())
            ? $"{ArcGisAddresses.VersionedFolder}/{service.Name}" : service.QualifiedName;

    private static string PrimaryFace(PublishedService service) =>
        string.Equals(service.Kind, "VectorTileServer", StringComparison.OrdinalIgnoreCase) ? "VectorTileServer" : "FeatureServer";

    /// <summary>The port a portal document names for one scheme: the caller's own for the scheme it used.</summary>
    /// <param name="context">The request.</param>
    /// <param name="https">Which of the two ports.</param>
    /// <returns>The request's port for its own scheme, and the scheme's default for the other.</returns>
    internal static int PortOf(HttpContext context, bool https)
    {
        bool secure = context.Request.IsHttps;
        int fallback = https ? 443 : 80;

        return secure == https ? context.Request.Host.Port ?? fallback : fallback;
    }

    /// <summary>A further face's item id: 32 hex characters derived from the service id and the face.</summary>
    /// <param name="service">The service.</param>
    /// <param name="face">The face.</param>
    /// <returns>The id.</returns>
    internal static string FaceItemId(PublishedService service, string face) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{service.Id:N}/{face}")))[..32];

    private static object Item(HttpContext context, PublishedService service, string face, double[][]? extent = null)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        // <b>The caller's name when the caller owns it, and the product's when they
        // do not.</b> Pro's *My Content* asks for `owner:<username>`, so an item
        // whose owner is a constant is an item that never appears there.
        //
        // <b>A service owned by somebody else is still not attributed to them, and
        // that is a decision rather than a gap — [Q-127](../../docs/open-questions.md),
        // closed 2026-09-09.</b> This surface has no member directory and is reachable
        // anonymously for public items, so naming an owner here would publish
        // usernames to whoever can see the service. What it costs is named instead of
        // hidden: a portal `owner:` search for another member finds nothing, and the
        // product's name in that field means *not yours* rather than *nobody's*. The
        // listing that has to be right is `/content/users/{name}`, and that one now is:
        // it returns what the caller owns, so the field is the caller's own name on
        // every item in it.
        string owner = service.Owner is { } id && id == current.Principal.Id
            ? current.Principal.Name
            : "graticula";

        return new
        {
            id = ItemIdOf(service, face),
            owner,

            // ADR-114: the owner's folder it is in — said only to its owner, as the owner is.
            ownerFolder = owner == current.Principal.Name && service.ContentFolder is { } inFolder ? inFolder.ToString("N") : null,

            // <b>The organisation it belongs to — V-66, the fourth ArcGIS review.</b> A portal item carries its
            // `orgId`, and `orgid:<id>` — which Pro's *My Organization* and the Python API's default search
            // add — matched nothing here, because the field was not on the item, so an organisation-scoped
            // search answered an empty portal. This portal is one organisation, and its id is portals/self's.
            orgId = PortalId(context),
            // ADR-260: the item's title, which its owner may change; the name stays the service's.
            title = service.Title,
            name = service.Name,
            type = face switch
            {
                "VectorTileServer" => "Vector Tile Service",
                "MapServer" => "Map Service",
                _ => "Feature Service",
            },

            // <b>Pro reads these to decide what an item is before it opens it.</b>
            // An item with no type keywords is one it will not offer to add.
            //
            // <b>"Hosted Service" only for a service whose every layer this server made — 2026-09-15.</b>
            // It was on every item, so a service over a registered PostGIS table or a GeoParquet
            // file was offered to Pro as hosted, and Pro's hosted-only actions (overwrite, append,
            // delete data with the item) pointed at somebody else's database or at a file.
            typeKeywords = Keywords(
                face, service.LayersAndTables.Count > 0 && service.LayersAndTables.All(l => l.Definition.IsHosted), service.ViewOf is not null),
            description = service.Description,
            snippet = Annotations(context).SummaryOf(service.Id) ?? service.Description,
            // Portal's Credits, which a map's attribution shows: the service's own.
            accessInformation = service.CopyrightText,
            // ADR-111: the service's own tags; the folder stays as one, as it always was.
            tags = service.Tags.Concat(service.Folder is null ? [] : new[] { service.Folder })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            // ADR-202: the item's categories, as paths under categorySchema's root, and its terms of use. An ArcGIS item
            // always carries the array, which a client walks without asking whether it is there.
            categories = Annotations(context).CategoriesOf(service.Id),
            licenseInfo = Annotations(context).LicenseOf(service.Id),
            url = $"{Origin(context)}/rest/services/{NamedFor(context, service, face)}/{face}",

            // Relative to the item's `info/`, as a portal's is — V-50; null when there is nothing to draw.
            thumbnail = Pictured(service) is null ? null : $"thumbnail/{ThumbnailFile}",
            access = Access(service.Sharing),
            spatialReference = (string?)null,

            // [[xmin, ymin], [xmax, ymax]] in WGS 84 on the item document, [] on a listing (ExtentAsync).
            extent = extent ?? [],
            numViews = Views(context, service.Id),  // ADR-135: the requests its service has answered.
            size = -1,

            // <b>Epoch milliseconds, as every portal date is.</b> Absent until 2026-09-15 although the
            // catalogue has always stamped both, so Pro's *My Content* could not sort by date.
            created = service.Created?.ToUnixTimeMilliseconds(),
            modified = service.Modified?.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>
    /// An item's document with <c>protected</c> — the service's delete protection (ADR-108), which Pro reads from the
    /// item to grey its Delete; the ArcGIS gap review found the item silent about it.
    /// </summary>
    internal static async Task<System.Text.Json.Nodes.JsonObject> WithProtectionAsync(
        object item, PublishedService service, Graticula.Platform.Admin.IAdminCatalog admin, CancellationToken cancellation)
    {
        System.Text.Json.Nodes.JsonObject node = System.Text.Json.JsonSerializer.SerializeToNode(item, ItemJson)!.AsObject();
        Graticula.Platform.Admin.ServiceStewardship? stewardship = await admin.FindStewardshipAsync(service.Name, service.Folder, cancellation)
            .ConfigureAwait(false);
        node["protected"] = stewardship?.DeleteProtected ?? false;
        return node;
    }

    private static readonly System.Text.Json.JsonSerializerOptions ItemJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>The type keywords for an item, with <c>Hosted Service</c> only where it is true.</summary>
    /// <param name="face">The face the item is: FeatureServer, MapServer or VectorTileServer.</param>
    /// <param name="hosted">Whether every layer in it is hosted.</param>
    /// <param name="view">Whether it is a view of another service (ADR-113).</param>
    /// <returns>The keywords.</returns>
    internal static string[] Keywords(string face, bool hosted, bool view = false)
    {
        string[] keywords = face switch
        {
            "VectorTileServer" => ["ArcGIS Server", "Data", "Service", "Vector Tile Service"],
            "MapServer" => ["ArcGIS Server", "Data", "Map Service", "Service"],
            _ => ["ArcGIS Server", "Data", "Feature Access", "Feature Service", "Service"],
        };

        keywords = hosted ? [.. keywords, "Hosted Service"] : keywords;

        // ADR-113: ArcGIS Pro reads this to keep Overwrite off a view.
        return view && face == "FeatureServer" ? [.. keywords, "View Service"] : keywords;
    }

    /// <summary>
    /// The service's own id, spelled the way portal items are.
    /// </summary>
    /// <remarks>
    /// <b>No new identifier is minted.</b> An Esri item id is 32 hexadecimal
    /// characters and a GUID in "N" format is exactly that, so the service's own id
    /// is the item's id — which means an item cannot come to refer to a service
    /// that has been republished, because there is nothing to keep in step.
    /// </remarks>
    private static string ItemId(PublishedService service) => service.Id.ToString("N");

    /// <summary>
    /// A sharing scope, in the word a portal client uses for it.
    /// </summary>
    /// <remarks>
    /// <b>Every scope is named and there is no catch-all</b>, which the
    /// architecture suite insisted on and was right to: a `_ => "private"` default
    /// turns a fifth scope into a silent downgrade, and D-74 is what happens when a
    /// value is added to an enumeration and its readers are not. A scope this does
    /// not know is a build-time surprise here rather than a run-time lie to a
    /// client.
    ///
    /// The mapping itself: <c>private</c> stays private, <c>organization</c> is
    /// <c>org</c>, <c>public</c> is <c>public</c>, and a <c>group</c> share is
    /// <c>shared</c> — which is the nearest word portal has for *visible to some
    /// people and not everyone*.
    /// </remarks>
    private static string Access(SharingScope sharing) => sharing switch
    {
        SharingScope.Private => "private",
        SharingScope.Organization => "org",
        // ADR-220 §5.3: ArcGIS has no level between the organisation and everyone; its clients see the organisation.
        SharingScope.AllOrganizations => "org",
        SharingScope.Public => "public",
        SharingScope.Group => "shared",
        _ => throw new ArgumentOutOfRangeException(
            nameof(sharing),
            sharing,
            "This sharing scope has no portal access level. Adding a scope means deciding what a "
            + "portal client should be told about it, not defaulting it to private."),
    };

    private static async Task<(string? Name, string? Password)> CredentialsAsync(
        HttpContext context, CancellationToken cancellation)
    {
        string? name = null;
        string? password = null;

        if (context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation)
                .ConfigureAwait(false);

            name = form["username"].ToString();
            password = form["password"].ToString();
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = context.Request.Query["username"].ToString();
        }

        if (string.IsNullOrEmpty(password))
        {
            password = context.Request.Query["password"].ToString();
        }

        return (name, password);
    }

    private static Task PortalError(HttpContext context, int status, string message) =>
        Results.Json(
            new
            {
                error = new
                {
                    code = status,
                    message,
                    details = Array.Empty<string>(),
                },
            },
            statusCode: status).ExecuteAsync(context);

    private static string Origin(HttpContext context) =>
        $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";

    /// <summary>
    /// Whether <paramref name="id"/> names this portal: its id, or <c>self</c>, which every ArcGIS portal answers for its
    /// own organisation. <c>portals/self/categorySchema</c> answered 400 while the same route under the id answered
    /// (veteran review V-86, 2026-10-17).
    /// </summary>
    /// <remarks>
    /// <b>The id this portal had before it was kept</b> is still this portal (ADR-299, measured 2026-11-12). Before
    /// ADR-216 the id was the origin's hash; ArcGIS Pro remembers the id of a portal it has signed in to, and a Pro that
    /// signed in then still asks <c>portals/{old id}/subscriptionInfo</c> — and was told the organisation does not
    /// exist. Only the default organisation had that id, so only it answers to it.
    /// </remarks>
    private static bool IsThisPortal(HttpContext context, string id) =>
        string.Equals(id, "self", StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PortalId(context), StringComparison.OrdinalIgnoreCase)
        || (context.Features.Get<TenantFeature>() is not { Tenant.IsDefault: false }
            && string.Equals(id, OriginPortalId(context), StringComparison.OrdinalIgnoreCase));

    /// <summary>The id derived from the origin: what <see cref="PortalId"/> was before ADR-216, and its fallback.</summary>
    private static string OriginPortalId(HttpContext context) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Origin(context))))[..16].ToUpperInvariant();

    /// <summary>
    /// A portal id that is the same for every request to one deployment, at every address it answers.
    /// </summary>
    /// <remarks>
    /// It was derived from the origin, path base included, on the reasoning that a client caches it and a portal whose
    /// id changes is a portal that has been replaced — and so one deployment had an id per address (N4). It is now made
    /// once and kept (<see cref="PortalIdentity"/>); the origin's hash is only the fallback for a server with no store.
    /// </remarks>
    private static string PortalId(HttpContext context)
    {
        // ADR-204: each organisation's own id, at its own hosts.
        if (context.Features.Get<TenantFeature>() is { Tenant.IsDefault: false } tenant)
        {
            return tenant.Tenant.PortalId;
        }

        // N4, ADR-216: the stored id, the same at every address; the address's hash only where there is no store.
        if (PortalIdentity.Current is { } kept)
        {
            return kept;
        }

        return OriginPortalId(context);
    }
}
