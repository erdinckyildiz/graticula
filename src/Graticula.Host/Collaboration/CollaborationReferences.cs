using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Collaboration;

/// <summary>
/// The address a referenced service is read at by a participant's members without signing in here — ADR-372 §5.8:
/// <c>/rest/shared/{key}/FeatureServer/…</c>.
/// </summary>
/// <remarks>
/// <b>The key names one service for one participant, and only reading is answered.</b> The request is run as the viewer the
/// workspace's administrator chose, so a service that viewer may not see is not seen here either, and any operation not on
/// the list below is refused whatever the viewer may do. The key is 256 bits, kept only as its hash, and the path is written
/// over before the request is logged. Removing the participant, the workspace or the setting ends it.
/// </remarks>
internal static class CollaborationReferences
{
    public const string Prefix = "/rest/shared";

    private static readonly FrozenSet<string> Reading = new[]
    {
        "layers", "query", "querytopfeatures", "querybins", "querydomains", "queryattachments", "queryrelatedrecords", "relationships",
        "attachments", "images", "legend", "identify", "find", "export", "exportimage", "getsamples", "computehistograms", "keyproperties",
        "statistics", "rasterattributetable", "histograms", "tile", "tilemap", "resources", "styles", "sprites", "fonts", "root.json",
        "info", "iteminfo", "metadata", "thumbnail", "nodes", "nodepages", "geometries", "textures", "attributes", "shared", "features",
        "sublayers", "generaterenderer", "estimates", "htmlpopup", "wmts", "tileset.json", "templates", "contingentvalues", "fieldgroups",
        "queryanalytic", "querydatebins", "queryh3bins",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Writing = new[]
    {
        "applyedits", "addfeatures", "updatefeatures", "deletefeatures", "addattachment", "updateattachment", "deleteattachments", "append",
        "calculate", "truncate", "createreplica", "synchronizereplica", "unregisterreplica", "extractchanges", "uploads", "jobs", "replicas",
        "versionmanagementserver", "parcelfabricserver", "utilitynetworkserver", "gpserver",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a service's sub-path only reads.</summary>
    internal static bool Reads(string rest)
    {
        string[] parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0 || !parts[0].EndsWith("Server", StringComparison.OrdinalIgnoreCase) || Writing.Contains(parts[0]))
        {
            return false;
        }

        foreach (string part in parts[1..])
        {
            if (Writing.Contains(part))
            {
                return false;
            }
        }

        // The first word that is not a number says which operation it is; what follows is the resource's own path.
        foreach (string part in parts[1..])
        {
            if (!long.TryParse(part, out _))
            {
                return Reading.Contains(part);
            }
        }

        return true;
    }

    private static Task RefuseAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { error = new { code = status, message, details = Array.Empty<string>() } });
    }

    public static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (!context.Request.Path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase, out PathString after)
            || after.Value is not { Length: > 65 } value)
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Written over first: the key is a secret, and what follows is logged.
        context.Request.Path = Prefix;
        string key = value[1..65];
        string rest = value[65..];
        CollaborationStore store = context.RequestServices.GetRequiredService<CollaborationStore>();

        if (rest.Length == 0 || rest[0] != '/' || await store.ReferenceAsync(CollaborationShelf.HashOf(key), context.RequestAborted).ConfigureAwait(false)
            is not { } found)
        {
            await RefuseAsync(context, 404, "This address is no longer shared. The organization that shared it can share it again.").ConfigureAwait(false);
            return;
        }

        if (!Reads(rest) || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
            || HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method)))
        {
            await RefuseAsync(context, 403, "This address is shared for reading only.").ConfigureAwait(false);
            return;
        }

        string? viewer = null;

        foreach (CollabLink link in await store.LinksAsync(found.Workspace, context.RequestAborted).ConfigureAwait(false))
        {
            viewer ??= link.Group is null ? null : link.ServesReferencesAs;
        }

        (Principal Principal, PasswordHash? Credential)? member = viewer is null ? null
            : await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(viewer, context.RequestAborted).ConfigureAwait(false);

        if (member is not { } reader || reader.Principal.IsDisabled)
        {
            await RefuseAsync(context, 403, "The organization that shared this address no longer serves it without signing in.").ConfigureAwait(false);
            return;
        }

        context.Items[Authentication.ActingKey] =
            await context.RequestServices.GetRequiredService<Authentication>().ForAsync(reader.Principal, context.RequestAborted).ConfigureAwait(false);
        context.Request.Path = found.Service + rest;
        context.SetEndpoint(null);
        await next().ConfigureAwait(false);
    }
}
