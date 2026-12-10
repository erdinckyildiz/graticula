using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// A member's app resources — Portal's <c>community/users/{name}/resources</c>, <c>addResource</c> and
/// <c>removeResource</c> — ADR-321 §5.7, D-504.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> Experience Builder Developer Edition lists the signed-in member's resources on every load and was answered
/// 404; a builder feature that keeps per-user settings there kept nothing. Esri's REST reference documents the three
/// operations: the listing's <c>userResources</c> with <c>key</c>, <c>clientId</c>, <c>created</c>, <c>size</c> and
/// <c>access</c> (<i>User App Resources</i>), and <c>addResource</c> with <c>key</c>, <c>file</c> or <c>text</c>,
/// answering <c>{"success": true}</c>.
/// </para>
/// <para>
/// <b>Only the member's own, and an administrator's (INFERRED).</b> The reference names four kinds of <c>access</c>;
/// <c>userappprivate</c> (the default here) and <c>userprivateallapps</c> are kept, both read by their owner alone, because
/// this server does not know which app a token was issued to and so cannot hold a resource to one app. <c>public</c> and
/// <c>allorgusersprivateapp</c> are refused by name: a member's files that anybody may read are an item's resources.
/// Reading one file back is at <c>resources/{key}</c>, as an item's resource is.
/// </para>
/// </remarks>
internal static partial class PortalEndpoints
{
    /// <summary>The most one member's app resources may hold together: 10 MB (INFERRED; the reference names a quota, not a size).</summary>
    internal const long MaximumUserResourceBytes = 10L * 1024 * 1024;

    private static void MapUserResources(WebApplication app)
    {
        string user = $"{Path}/community/users/{{username}}";

        Discoverable(app, $"{user}/resources", ListUserResourcesAsync).Governed(SharingGovernedExtensions.ByOwnership);
        Discoverable(app, $"{user}/resources/{{**key}}", GetUserResourceAsync).Governed(SharingGovernedExtensions.ByOwnership);
        app.MapPost($"{user}/addResource", AddUserResourceAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{user}/removeResource", RemoveUserResourceAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
    }

    private static async Task<IResult> ListUserResourcesAsync(HttpContext context, string username, CancellationToken cancellation)
    {
        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return UserResourcesRefused();
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        string Field(string name) => form.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues posted) && posted.Count > 0
            ? posted.ToString()
            : context.Request.Query[name].ToString();

        int start = int.TryParse(Field("start"), out int s) && s >= 1 ? s : 1;
        int num = int.TryParse(Field("num"), out int n) && n >= 1 ? Math.Min(n, 100) : 10;

        (var page, int total) = await context.RequestServices.GetRequiredService<IUserResourceStore>()
            .ListAsync(acting.Owner, start - 1, num, cancellation).ConfigureAwait(false);

        int next = start - 1 + page.Count;

        return Results.Ok(new
        {
            total,
            start,
            num = page.Count,
            nextStart = next < total ? next + 1 : -1,
            userResources = page.Select(r => new
            {
                key = r.Key,
                clientId = r.ClientId,
                created = r.Created.ToUnixTimeMilliseconds(),
                size = r.Size,
                access = r.Access,
            }),
        });
    }

    private static async Task<IResult> GetUserResourceAsync(HttpContext context, string username, string key, CancellationToken cancellation)
    {
        // `resources/` with its slash, as Experience Builder sends it, is the listing.
        if (string.IsNullOrEmpty(key))
        {
            return await ListUserResourcesAsync(context, username, cancellation).ConfigureAwait(false);
        }

        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting
            || await context.RequestServices.GetRequiredService<IUserResourceStore>()
                .FindAsync(acting.Owner, key, cancellation).ConfigureAwait(false) is not { } found)
        {
            // As an item's resource that is not there: HTTP 200 with the 404 in the body (PortalEndpoints.AppItems).
            return Results.Json(new
            {
                error = new { code = 404, message = "Resource does not exist or is inaccessible.", details = Array.Empty<string>() },
            });
        }

        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        return Results.File(found.Content, Inert(found.Resource.MediaType));
    }

    private static async Task<IResult> AddUserResourceAsync(HttpContext context, string username, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your resources from another site.");
        }

        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return UserResourcesRefused();
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        IFormFile? file = form.Files.GetFile("file");
        string? text = form["text"].FirstOrDefault();
        string key = form["key"].ToString().Trim() is { Length: > 0 } named ? named : file?.FileName ?? string.Empty;

        if (ResourcePath(string.Empty, key) is not { } path)
        {
            return PortalError(400, "A resource is named by its 'key': folders and a file, no '..', no leading '/'.");
        }

        string access = form["access"].ToString().Trim().ToLowerInvariant() switch
        {
            "" or "userappprivate" => "userappprivate",
            "userprivateallapps" => "userprivateallapps",
            _ => string.Empty,
        };

        if (access.Length == 0)
        {
            return PortalError(400, $"'access' {form["access"]} is not offered: a member's app resources are read by that member alone "
                + "(userappprivate or userprivateallapps). A file others read is an item's resource.");
        }

        byte[] content;
        if (file is not null)
        {
            if (file.Length > MaximumUserResourceBytes)
            {
                return PortalError(413, $"A member's app resources hold at most {MaximumUserResourceBytes / 1048576} MB together.");
            }

            content = new byte[file.Length];
            await using Stream stream = file.OpenReadStream();
            await stream.ReadExactlyAsync(content, cancellation).ConfigureAwait(false);
        }
        else if (text is not null)
        {
            content = Encoding.UTF8.GetBytes(text);
        }
        else
        {
            return PortalError(400, "A resource is sent as its 'file' or its 'text'.");
        }

        string? clientId = form["clientId"].ToString().Trim() is { Length: > 0 and <= 256 } client ? client : null;

        UserResourceWrite done = await context.RequestServices.GetRequiredService<IUserResourceStore>()
            .WriteAsync(acting.Owner, path, clientId, access, MediaTypeOf(path, file?.ContentType), content, MaximumUserResourceBytes, cancellation)
            .ConfigureAwait(false);

        return done == UserResourceWrite.Written
            ? Results.Ok(new { success = true })
            : PortalError(413, $"A member's app resources hold at most {MaximumUserResourceBytes / 1048576} MB together.");
    }

    private static async Task<IResult> RemoveUserResourceAsync(HttpContext context, string username, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your resources from another site.");
        }

        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return UserResourcesRefused();
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        string key = form["key"].ToString().Trim();

        if (key.Length == 0)
        {
            return PortalError(400, "removeResource names the resource by its 'key'.");
        }

        return await context.RequestServices.GetRequiredService<IUserResourceStore>()
                .RemoveAsync(acting.Owner, key, cancellation).ConfigureAwait(false)
            ? Results.Ok(new { success = true })
            : PortalError(404, $"There is no resource '{key}'.");
    }

    /// <summary>
    /// Somebody else's resources, or none signed in: the refusal ArcGIS Online answers (measured 2026-12-10 — HTTP 200, 403
    /// <c>GWM_0003</c>), the same whether the member exists or not.
    /// </summary>
    private static IResult UserResourcesRefused() => Results.Json(new
    {
        error = new
        {
            code = 403,
            messageCode = "GWM_0003",
            message = "You do not have permissions to access this resource or perform this operation.",
            details = Array.Empty<string>(),
        },
    });
}
