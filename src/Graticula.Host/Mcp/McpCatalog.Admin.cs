using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Host.Mcp;

/// <summary>The administration tier — ADR-341 §5.5. Each runs the REST call Studio's own screen runs.</summary>
internal static partial class McpCatalog
{
    /// <summary>What a model is told instead of the password <c>/admin/members</c> issues — ADR-341 §5.6 (INFERRED h).</summary>
    public const string IssuedPasswordWithheld =
        "The server issued this member a one-time password. It is not shown through MCP; an administrator passes one on "
        + "from Studio's Members screen (Reset password), and the member replaces it at first sign-in.";

    private static List<McpTool> BuildAdmin() =>
    [
        new("list_data_sources", "List data sources",
            "The registered data sources (databases and folders) publishing can draw from; with id, the tables in one of them that could be published.",
            McpTiers.Admin, McpAnnotations.Reading,
            new Schema().Text("id", "A data source's id, to list its tables.").Build(),
            c => c.HoldsAny(Privilege.ContentPublishFeatures, Privilege.ContentRegisterDataStore), ListDataSourcesAsync),

        new("publish_table", "Publish a table",
            "Publishes a table of a registered data source as a new feature service with one layer. For several layers or groups, pass 'definition': the whole body of POST /admin/publish.",
            McpTiers.Admin, new McpAnnotations(false, false, false),
            new Schema()
                .Text("service", "The new service as folder/name, e.g. hosted/roads. The folder is made if it does not exist.")
                .Text("layerName", "The layer's name. Default the service's name.")
                .Text("dataSourceId", "The data source's id (list_data_sources).")
                .Text("schema", "The table's schema.")
                .Text("table", "The table's name.")
                .Text("geometryColumn", "Its geometry column, or nothing for a table without geometry.")
                .Text("geometryType", "Point, LineString, Polygon, MultiPoint, MultiLineString or MultiPolygon.")
                .Text("identityColumn", "Its unique integer key column.")
                .Integer("srid", "Its spatial reference (EPSG).")
                .Text("sharing", "Who may see it. Default private. 'group' needs the groups named afterwards with share_item; 'allorganizations' is every organisation on a multi-organisation server.", false, "private", "group", "organization", "allorganizations", "public")
                .Text("description", "What somebody finding it needs to know.")
                .Json("definition", "The whole composition, as POST /admin/publish takes it; overrides every other argument.", "object")
                .Build(),
            c => c.HoldsAny(Privilege.ContentPublishFeatures), PublishAsync),

        new("start_service", "Start a service",
            "Starts a stopped service, so its clients are answered again.",
            McpTiers.Admin, new McpAnnotations(false, false, true),
            new Schema().Text("service", "The service as folder/name.", required: true).Build(),
            c => c.HoldsAny(Privilege.AdminManageServer), (c, t) => StartOrStopAsync(c, "start", t)),

        new("stop_service", "Stop a service",
            "Stops a service: every client is answered 503 until it is started again. Who may see it does not change.",
            McpTiers.Admin, new McpAnnotations(false, true, true),
            new Schema().Text("service", "The service as folder/name.", required: true).Build(),
            c => c.HoldsAny(Privilege.AdminManageServer), (c, t) => StartOrStopAsync(c, "stop", t)),

        new("share_item", "Share an item",
            "Shares an item (a service, web map or document) with everyone, the organisation and/or groups — ArcGIS's share. Leaving everyone and org out keeps them as they are.",
            McpTiers.Admin, new McpAnnotations(false, false, true),
            new Schema()
                .Text("id", "The item's id.", required: true)
                .Flag("everyone", "Share publicly (true) or not (false).")
                .Flag("org", "Share with the organisation (true) or not (false).")
                .Texts("groups", "Group ids to share with (list_groups).")
                .Build(),
            c => c.HoldsAny(Privilege.SharingShareToOrganization, Privilege.SharingShareToPublic, Privilege.GroupsShareTo,
                Privilege.AdminManageAllContent),
            ShareAsync),

        new("delete_item", "Delete an item",
            "Deletes an item — a service's item deletes the service — through the portal's delete, which keeps it in the recycle bin unless permanent is true.",
            McpTiers.Admin, new McpAnnotations(false, true, false),
            new Schema()
                .Text("id", "The item's id.", required: true)
                .Flag("permanent", "Skip the recycle bin. Default false.")
                .Build(),
            c => c.HoldsAny(Privilege.ContentCreate, Privilege.AdminManageAllContent), DeleteItemAsync),

        new("create_member", "Create a member",
            "Creates a member with a role. The server issues a one-time password, which is not shown here.",
            McpTiers.Admin, new McpAnnotations(false, false, false),
            new Schema()
                .Text("name", "Their sign-in name.", required: true)
                .Text("role", "The role: administrator, publisher, user, viewer or a custom role's name.", required: true)
                .Text("userType", "Their user type (ceiling), e.g. creator or viewer. Default the server's.")
                .Text("displayName", "What to show for them.")
                .Build(),
            c => c.HoldsAny(Privilege.AdminManageMembers), CreateMemberAsync),

        new("update_member", "Update a member",
            "Disables or enables a member, or changes their user type.",
            McpTiers.Admin, new McpAnnotations(false, false, true),
            new Schema()
                .Text("name", "Their sign-in name.", required: true)
                .Flag("disabled", "True to disable them (they can no longer sign in), false to enable them.")
                .Text("userType", "Their new user type.")
                .Build(),
            c => c.HoldsAny(Privilege.AdminManageMembers), UpdateMemberAsync),

        new("set_member_role", "Set a member's role",
            "Gives a member a role, replacing the one they hold.",
            McpTiers.Admin, new McpAnnotations(false, false, true),
            new Schema()
                .Text("name", "Their sign-in name.", required: true)
                .Text("role", "The role's name.", required: true)
                .Build(),
            c => c.HoldsAny(Privilege.AdminManageMembers, Privilege.AdminManageRoles), SetRoleAsync),

        new("delete_member", "Delete a member",
            "Removes a member. Refused while they own content, unless deleteOwned is true (their content goes to the recycle bin).",
            McpTiers.Admin, new McpAnnotations(false, true, false),
            new Schema()
                .Text("name", "Their sign-in name.", required: true)
                .Flag("deleteOwned", "Also delete what they own. Default false.")
                .Build(),
            c => c.HoldsAny(Privilege.AdminManageMembers), DeleteMemberAsync),

        new("create_group", "Create a group",
            "Creates a group the caller owns.",
            McpTiers.Admin, new McpAnnotations(false, false, false),
            new Schema()
                .Text("name", "Its name, unique.", required: true)
                .Text("title", "A display title.")
                .Text("description", "What it is for.")
                .Text("itemUpdate", "What it confers on items shared with it, fixed for ever. Default none.", false, "none", "ownItems", "allItems")
                .Build(),
            c => c.HoldsAny(Privilege.GroupsCreate), CreateGroupAsync),

        new("update_group", "Update a group",
            "Changes a group's title, summary, description or policies; what is not sent stays as it is.",
            McpTiers.Admin, new McpAnnotations(false, false, true),
            new Schema()
                .Text("name", "The group's name.", required: true)
                .Text("title", "Its display title.")
                .Text("summary", "One line.")
                .Text("description", "What it is for.")
                .Text("visibility", "Who may discover it.", false, "members", "organization", "public")
                .Text("joinPolicy", "How somebody joins.", false, "invitation", "request", "open")
                .Text("contribute", "Who may share with it.", false, "managers", "members")
                .Flag("deleteLocked", "Protect it from deletion.")
                .Build(),
            c => c.HoldsAny(Privilege.GroupsCreate, Privilege.AdminManageAllContent), UpdateGroupAsync),

        new("delete_group", "Delete a group",
            "Deletes a group. What was shared with it still exists and is read under its own sharing.",
            McpTiers.Admin, new McpAnnotations(false, true, false),
            new Schema().Text("name", "The group's name.", required: true).Build(),
            c => c.HoldsAny(Privilege.GroupsDeleteOwn, Privilege.AdminManageAllContent), DeleteGroupAsync),
    ];

    private static async Task<McpToolResult> ListDataSourcesAsync(McpToolContext c, CancellationToken t)
    {
        if (c.Arguments.Optional("id") is { } id)
        {
            if (!Guid.TryParse(id, out Guid source))
            {
                throw new McpArgumentException($"'{id}' is not a data source id.");
            }

            return Pass(await c.Rest.SendAsync(new RestRequest("GET", $"/admin/datasources/{source}/capability"), t).ConfigureAwait(false),
                source.ToString());
        }

        return Pass(await c.Rest.SendAsync(new RestRequest("GET", "/admin/datasources"), t).ConfigureAwait(false));
    }

    private static async Task<McpToolResult> PublishAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string body;
        string? resource;

        if (a["definition"] is JsonObject definition)
        {
            body = definition.ToJsonString();
            resource = definition["name"]?.ToString();
        }
        else
        {
            string service = a.Required("service").Trim().Trim('/');
            string[] parts = service.Split('/');

            if (parts.Length is < 1 or > 2)
            {
                throw new McpArgumentException($"'{service}' is not a service name: folder/name or name.");
            }

            string name = parts[^1];
            string? folder = parts.Length == 2 ? parts[0] : null;
            Segment(name);

            if (folder is not null)
            {
                Segment(folder);
            }

            if (!Guid.TryParse(a.Required("dataSourceId"), out Guid source))
            {
                throw new McpArgumentException("'dataSourceId' is not a data source id (list_data_sources).");
            }

            body = JsonSerializer.Serialize(new
            {
                name,
                folder,
                sharing = a.Optional("sharing") ?? "private",
                description = a.Optional("description"),
                nodes = new[]
                {
                    new
                    {
                        layer = new
                        {
                            name = a.Optional("layerName") ?? name,
                            dataSourceId = source,
                            schemaName = a.Required("schema"),
                            tableName = a.Required("table"),
                            geometryColumn = a.Optional("geometryColumn"),
                            geometryType = a.Optional("geometryType"),
                            identityColumn = a.Optional("identityColumn"),
                            srid = a.Integer("srid"),
                        },
                    },
                },
            });
            resource = service;
        }

        return Pass(await c.Rest.SendAsync(new RestRequest("POST", "/admin/publish", Json: body), t).ConfigureAwait(false), resource);
    }

    private static async Task<McpToolResult> StartOrStopAsync(McpToolContext c, string verb, CancellationToken t)
    {
        string asked = c.Arguments.Required("service").Trim().Trim('/');
        Service(asked);

        // Studio's own path (console.js serviceBulkGo): a feature service by its first layer, a coverage by its name, a
        // system service by its own route.
        RestAnswer listed = await c.Rest.SendAsync(new RestRequest("GET", "/admin/featureservices"), t).ConfigureAwait(false);

        if (listed.Refused)
        {
            return McpToolResult.Refused(listed, asked);
        }

        JsonObject? row = (listed.Json?["services"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(s => string.Equals(s["qualified"]?.ToString(), asked, StringComparison.OrdinalIgnoreCase));

        RestRequest request;

        if (row is not null)
        {
            string name = row["name"]!.ToString();
            string folder = row["folder"]?.ToString() ?? string.Empty;
            Dictionary<string, string> query = new() { ["folder"] = folder };

            if (row["kind"]?.ToString() == "ImageServer")
            {
                request = new RestRequest("POST", $"/admin/coverages/{Uri.EscapeDataString(name)}/{verb}", query);
            }
            else if (row["cover"] is JsonObject cover && cover["name"]?.ToString() is { } layer)
            {
                request = new RestRequest("POST", $"/admin/layers/{Uri.EscapeDataString(layer)}/{verb}",
                    new Dictionary<string, string> { ["service"] = row["qualified"]!.ToString() });
            }
            else
            {
                return McpToolResult.Bad($"'{asked}' holds no layers, so it has nothing to {verb}.");
            }
        }
        else
        {
            RestAnswer system = await c.Rest.SendAsync(new RestRequest("GET", "/admin/services"), t).ConfigureAwait(false);
            JsonObject? one = system.Refused ? null : (system.Json?["services"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(s => string.Equals(
                    (s["folder"]?.ToString() is { Length: > 0 } f ? f + "/" : string.Empty) + s["name"], asked, StringComparison.OrdinalIgnoreCase));

            if (one is null)
            {
                return new McpToolResult(new JsonObject
                {
                    ["error"] = new JsonObject { ["code"] = 404, ["message"] = $"No service '{asked}' that you may administer." },
                }, true, asked, 404);
            }

            request = new RestRequest("POST", $"/admin/services/{Uri.EscapeDataString(one["name"]!.ToString())}/{verb}",
                new Dictionary<string, string> { ["folder"] = one["folder"]?.ToString() ?? string.Empty });
        }

        return Pass(await c.Rest.SendAsync(request, t).ConfigureAwait(false), asked);
    }

    /// <summary>An item's owner, read as the caller — the portal's item writes are addressed by owner.</summary>
    private static async Task<(string? Owner, RestAnswer Answer)> OwnerAsync(McpToolContext c, string id, CancellationToken t)
    {
        RestAnswer item = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}", F()), t).ConfigureAwait(false);

        return (item.Refused ? null : item.Json?["owner"]?.ToString(), item);
    }

    private static async Task<McpToolResult> ShareAsync(McpToolContext c, CancellationToken t)
    {
        string id = ItemId(c.Arguments.Required("id"));
        (string? owner, RestAnswer item) = await OwnerAsync(c, id, t).ConfigureAwait(false);

        if (owner is null)
        {
            return McpToolResult.Refused(item, id);
        }

        Dictionary<string, string> form = F();

        if (c.Arguments.Flag("everyone") is { } everyone)
        {
            form["everyone"] = everyone ? "true" : "false";
        }

        if (c.Arguments.Flag("org") is { } org)
        {
            form["org"] = org ? "true" : "false";
        }

        if (c.Arguments.Texts("groups") is { Count: > 0 } groups)
        {
            form["groups"] = string.Join(',', groups.Select(ItemId));
        }

        if (form.Count == 1)
        {
            throw new McpArgumentException("Say whom to share with: everyone, org or groups.");
        }

        return Pass(await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(WritesAs(c, owner))}/items/{id}/share", Form: form), t)
            .ConfigureAwait(false), id);
    }

    private static async Task<McpToolResult> DeleteItemAsync(McpToolContext c, CancellationToken t)
    {
        string id = ItemId(c.Arguments.Required("id"));
        (string? owner, RestAnswer item) = await OwnerAsync(c, id, t).ConfigureAwait(false);

        if (owner is null)
        {
            return McpToolResult.Refused(item, id);
        }

        Dictionary<string, string> form = F();

        if (c.Arguments.Flag("permanent") == true)
        {
            form["permanentDelete"] = "true";
        }

        return Pass(await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(WritesAs(c, owner))}/items/{id}/delete", Form: form), t)
            .ConfigureAwait(false), id);
    }

    private static async Task<McpToolResult> CreateMemberAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");
        string body = JsonSerializer.Serialize(new
        {
            name,
            role = c.Arguments.Required("role"),
            userType = c.Arguments.Optional("userType"),
            displayName = c.Arguments.Optional("displayName"),
        });

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("POST", "/admin/members", Json: body), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject created)
        {
            return McpToolResult.Refused(answer, name);
        }

        if (created.Remove("password"))
        {
            created["note"] = IssuedPasswordWithheld;
        }

        return McpToolResult.Ok(created, name, answer.Status);
    }

    private static async Task<McpToolResult> UpdateMemberAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");
        string member = Uri.EscapeDataString(name);
        bool? disabled = c.Arguments.Flag("disabled");
        string? userType = c.Arguments.Optional("userType");

        if (disabled is null && userType is null)
        {
            throw new McpArgumentException("Send 'disabled', 'userType' or both.");
        }

        JsonObject done = new() { ["name"] = name };

        if (userType is not null)
        {
            RestAnswer typed = await c.Rest.SendAsync(
                new RestRequest("PUT", $"/admin/members/{member}/usertype", Json: JsonSerializer.Serialize(new { userType })), t).ConfigureAwait(false);

            if (typed.Refused)
            {
                return McpToolResult.Refused(typed, name);
            }

            done["userType"] = userType;
        }

        if (disabled is { } off)
        {
            RestAnswer switched = await c.Rest.SendAsync(
                new RestRequest("POST", $"/admin/members/{member}/{(off ? "disable" : "enable")}"), t).ConfigureAwait(false);

            if (switched.Refused)
            {
                return McpToolResult.Refused(switched, name);
            }

            done["disabled"] = off;
        }

        return McpToolResult.Ok(done, name);
    }

    private static async Task<McpToolResult> SetRoleAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");

        return Pass(await c.Rest.SendAsync(new RestRequest("PUT", $"/admin/members/{Uri.EscapeDataString(name)}/role",
            Json: JsonSerializer.Serialize(new { role = c.Arguments.Required("role") })), t).ConfigureAwait(false), name);
    }

    private static async Task<McpToolResult> DeleteMemberAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");
        Dictionary<string, string>? query = c.Arguments.Flag("deleteOwned") == true ? new() { ["deleteOwned"] = "true" } : null;

        return Pass(await c.Rest.SendAsync(new RestRequest("DELETE", $"/admin/members/{Uri.EscapeDataString(name)}", query), t)
            .ConfigureAwait(false), name);
    }

    private static async Task<McpToolResult> CreateGroupAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");

        return Pass(await c.Rest.SendAsync(new RestRequest("POST", "/admin/groups", Json: JsonSerializer.Serialize(new
        {
            name,
            title = c.Arguments.Optional("title"),
            description = c.Arguments.Optional("description"),
            itemUpdate = c.Arguments.Optional("itemUpdate"),
        })), t).ConfigureAwait(false), name);
    }

    private static async Task<McpToolResult> UpdateGroupAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");
        string path = $"/admin/groups/{Uri.EscapeDataString(name)}";

        // The settings route takes the whole set (D-79), so what was not sent is read first and sent back as it was.
        RestAnswer current = await c.Rest.SendAsync(new RestRequest("GET", path), t).ConfigureAwait(false);

        if (current.Refused || current.Json is not JsonObject group)
        {
            return McpToolResult.Refused(current, name);
        }

        JsonObject a = c.Arguments;
        string? Text(string key) => a.ContainsKey(key) ? a.Optional(key) : group[key]?.ToString();

        string body = JsonSerializer.Serialize(new
        {
            title = Text("title"),
            summary = Text("summary"),
            description = Text("description"),
            visibility = Text("visibility"),
            joinPolicy = Text("joinPolicy"),
            contribute = Text("contribute"),
            deleteLocked = a.Flag("deleteLocked") ?? (group["deleteLocked"] is JsonValue v && v.TryGetValue(out bool locked) && locked),
            memberList = group["memberList"]?.ToString(),
            membersMayLeave = group["membersMayLeave"] is not JsonValue m || !m.TryGetValue(out bool leave) || leave,
        });

        return Pass(await c.Rest.SendAsync(new RestRequest("PUT", path + "/settings", Json: body), t).ConfigureAwait(false), name);
    }

    private static async Task<McpToolResult> DeleteGroupAsync(McpToolContext c, CancellationToken t)
    {
        string name = c.Arguments.Required("name");

        return Pass(await c.Rest.SendAsync(new RestRequest("DELETE", $"/admin/groups/{Uri.EscapeDataString(name)}"), t)
            .ConfigureAwait(false), name);
    }
}
