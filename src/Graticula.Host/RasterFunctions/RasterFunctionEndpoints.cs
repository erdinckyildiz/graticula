using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.RasterFunctions;

/// <summary>
/// Registering raster functions — ADR-395 §5.2: the doors Studio uses, and what the ones ArcGIS clients know
/// (<c>services/types/customrasterfunctions</c>, <see cref="PortalEndpoints"/>) are built on.
/// </summary>
/// <remarks>
/// <b>Who may publish a tool may register a function</b> (<see cref="Privilege.ContentPublishTools"/>): both are Python this server
/// then runs, behind the same fence. Its files are changed and taken away by who registered it, or by who manages everybody's content.
/// </remarks>
internal static partial class RasterFunctionEndpoints
{
    private const string Root = "/content/rasterfunctions";

    /// <summary>Maps the routes.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        app.MapGet(Root, ListAsync);
        app.MapPost(Root, AddAsync).DisableAntiforgery();
        app.MapPut(Root + "/{id:guid}", ReplaceAsync).DisableAntiforgery();
        app.MapDelete(Root + "/{id:guid}", DeleteAsync);
        app.MapGet(Root + "/{id:guid}/package", PackageAsync);
    }

    /// <summary>What came of a registration.</summary>
    /// <param name="Made">The function, or null.</param>
    /// <param name="Code">The status to refuse with.</param>
    /// <param name="Why">Why it was refused.</param>
    /// <param name="Notice">What the one who registered it ought to know.</param>
    internal sealed record Outcome(RegisteredRasterFunction? Made, int Code, string? Why, string? Notice);

    private static Outcome No(int code, string why) => new(null, code, why, null);

    /// <summary>Reads the zip that was sent, runs what it holds, and keeps it.</summary>
    /// <param name="context">The request, a form with the zip.</param>
    /// <param name="instead">The function whose files it replaces, or null for a new one.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What came of it.</returns>
    internal static async Task<Outcome> KeepAsync(HttpContext context, RegisteredRasterFunction? instead, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        if (services.GetRequiredService<ToolSettings>().Refusal is { } cannot)
        {
            return No(409, cannot);
        }

        if (!context.Request.HasFormContentType)
        {
            return No(400, "Send a form with the file 'customRasterFunctionZipFile': a zip of the function's Python file and its template.");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);

        if ((form.Files.GetFile("customRasterFunctionZipFile") ?? form.Files.GetFile("file")) is not { Length: > 0 } file)
        {
            return No(400, "Send the function as the file 'customRasterFunctionZipFile': a zip of its Python file and its template.");
        }

        if (file.Length > RasterFunctionPackage.LargestZip)
        {
            return No(400, $"The zip is larger than {RasterFunctionPackage.LargestZip / 1024 / 1024} MB.");
        }

        using MemoryStream held = new();
        await file.CopyToAsync(held, cancellation).ConfigureAwait(false);
        byte[] zip = held.ToArray();

        if (!RasterFunctionPackage.TryRead(zip, out RasterFunctionPackage? package, out string? why))
        {
            return No(400, why!);
        }

        // The template's name is the function's. A name typed stands before it, so that one zip can be registered beside another.
        string name = instead?.Name ?? (form["name"].ToString().Trim() is { Length: > 0 } typed ? typed : package!.Name ?? package.Module);

        if (!FunctionName().IsMatch(name))
        {
            return No(400, $"'{name}' cannot name a raster function: it is letters, digits, spaces, '_', '-' and '.', up to 100, and starts with a letter.");
        }

        if (RasterFunction.IsTaken(name) || name.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return No(409, $"This server has a raster function '{name}' of its own. Give the template another name.");
        }

        IRasterFunctionStore store = services.GetRequiredService<IRasterFunctionStore>();
        CustomRasterRegistry registry = services.GetRequiredService<CustomRasterRegistry>();

        if (instead is null && store.List().Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return No(409, $"A raster function named '{name}' is registered already.");
        }

        JsonObject described;

        try
        {
            described = await Task.Run(() => registry.Describe(name, package!), cancellation).ConfigureAwait(false);
        }
        catch (RasterFunctionException e)
        {
            return No(400, e.Message);
        }

        string description = form["description"].ToString().Trim() is { Length: > 0 } said ? said
            : package!.Description.Length > 0 ? package.Description : described["description"]?.GetValue<string>() ?? string.Empty;

        if (description.Length > 2000)
        {
            return No(400, "The description is longer than 2000 characters.");
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        string parameters = described["parameters"]!.ToJsonString();
        string packageName = Path.GetFileName(file.FileName) is { Length: > 0 and <= 200 } sent ? sent : package!.Module + ".zip";
        RegisteredRasterFunction wanted = instead is null
            ? new(Guid.Empty, name, description, package!.Module, packageName, package.Template, parameters, current.Principal.Id, null, 1, default, default)
            : instead with
            {
                Description = description, Module = package!.Module, PackageName = packageName, TemplateName = package.Template, Parameters = parameters,
            };

        Guid? id = instead is null
            ? await store.CreateAsync(wanted, zip, cancellation).ConfigureAwait(false)
            : await store.ReplaceAsync(wanted, zip, cancellation).ConfigureAwait(false) ? instead.Id : null;
        registry.Forget();

        if (id is null)
        {
            return No(409, instead is null ? $"A raster function named '{name}' is registered already."
                : $"'{name}' was changed by somebody else meanwhile. Read the list again.");
        }

        await AdminEndpoints.AuditAsync(
            context, services.GetRequiredService<IAuditLog>(), instead is null ? "rasterfunction.register" : "rasterfunction.replace", name,
            AdminEndpoints.Detail(new { id, module = package.Module }), succeeded: true, cancellation).ConfigureAwait(false);

        // Said rather than passed over: an author who set the azimuth in the template would look for it in the picture.
        string? notice = package.TemplateValuesUnread
            ? "Of an XML template only the name and the description are read. The arguments' values are the function's own; to give others, "
                + "save the template as .rft.json in ArcGIS Pro."
            : null;

        return new Outcome(store.List().FirstOrDefault(f => f.Id == id) ?? wanted with { Id = id.Value }, 200, null, notice);
    }

    private static async Task ListAsync(HttpContext context, IRasterFunctionStore store, ToolSettings settings, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await AnalysisEndpoints.RefuseAsync(context, 401, "Sign in to see the raster functions.").ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            rasterFunctions = store.List().Select(f => Describe(f, current)),
            mayRegister = current.Authorization.Allows(Privilege.ContentPublishTools),
            refusal = settings.Refusal,
            fenced = settings.Refusal is null && !settings.Unfenced,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task AddAsync(HttpContext context, CancellationToken cancellation)
    {
        if (await Authorize.RequireAsync(context, Privilege.ContentPublishTools).ConfigureAwait(false))
        {
            await AnswerAsync(context, await KeepAsync(context, null, cancellation).ConfigureAwait(false), StatusCodes.Status201Created).ConfigureAwait(false);
        }
    }

    private static async Task ReplaceAsync(HttpContext context, Guid id, IRasterFunctionStore store, CancellationToken cancellation)
    {
        if (await Authorize.RequireAsync(context, Privilege.ContentPublishTools).ConfigureAwait(false)
            && await ManagedAsync(context, id, store).ConfigureAwait(false) is { } held)
        {
            await AnswerAsync(context, await KeepAsync(context, held, cancellation).ConfigureAwait(false), StatusCodes.Status200OK).ConfigureAwait(false);
        }
    }

    private static async Task AnswerAsync(HttpContext context, Outcome outcome, int status)
    {
        if (outcome.Made is null)
        {
            await AnalysisEndpoints.RefuseAsync(context, outcome.Code, outcome.Why!).ConfigureAwait(false);
            return;
        }

        await Results.Json(new { rasterFunction = Describe(outcome.Made, context.Features.Get<RequestPrincipal>()!), notice = outcome.Notice }, statusCode: status)
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task DeleteAsync(
        HttpContext context, Guid id, IRasterFunctionStore store, CustomRasterRegistry registry, IAuditLog audit, CancellationToken cancellation)
    {
        if (await ManagedAsync(context, id, store).ConfigureAwait(false) is not { } held)
        {
            return;
        }

        bool gone = await store.DeleteAsync(id, cancellation).ConfigureAwait(false);
        registry.Forget();
        await AdminEndpoints.AuditAsync(
            context, audit, "rasterfunction.delete", held.Name, AdminEndpoints.Detail(new { id }), succeeded: gone, cancellation).ConfigureAwait(false);
        await Results.Json(new { name = held.Name, deleted = gone }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The zip, for who may change it: it is their source.</summary>
    private static async Task PackageAsync(HttpContext context, Guid id, IRasterFunctionStore store)
    {
        if (await ManagedAsync(context, id, store).ConfigureAwait(false) is { } held && store.Package(id, null) is { } zip)
        {
            await Results.File(zip, "application/zip", held.PackageName).ExecuteAsync(context).ConfigureAwait(false);
        }
    }

    private static bool Manages(RegisteredRasterFunction held, RequestPrincipal current) =>
        !current.Principal.IsAnonymous
        && ((held.Owner == current.Principal.Id && current.Authorization.Allows(Privilege.ContentPublishTools))
            || current.Authorization.Allows(Privilege.AdminManageAllContent));

    private static async Task<RegisteredRasterFunction?> ManagedAsync(HttpContext context, Guid id, IRasterFunctionStore store)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await AnalysisEndpoints.RefuseAsync(context, 401, "Sign in to change raster functions.").ConfigureAwait(false);
            return null;
        }

        if (store.List().FirstOrDefault(f => f.Id == id) is not { } held)
        {
            await AnalysisEndpoints.RefuseAsync(context, 404, "There is no such raster function.").ConfigureAwait(false);
            return null;
        }

        if (!Manages(held, current))
        {
            await AnalysisEndpoints.RefuseAsync(context, 403, $"'{held.Name}' is not yours to change.").ConfigureAwait(false);
            return null;
        }

        return held;
    }

    private static object Describe(RegisteredRasterFunction f, RequestPrincipal current)
    {
        IReadOnlyList<RasterFunctionParameter> parameters = RasterFunctionParameter.Read(f.Parameters);

        return new
        {
            id = f.Id,
            name = f.Name,
            description = f.Description,
            file = f.PackageName,
            owner = f.OwnerName,
            revision = f.Revision,
            created = f.CreatedAt,
            updated = f.UpdatedAt,
            parameters = parameters.Select(p => new
            {
                name = p.Name, displayName = p.DisplayName, description = p.Description, dataType = p.Kind, value = p.Value, required = p.Required,
                domain = p.Domain,
            }),

            // Whether an image service lists it: it needs an image and nothing else.
            listed = RasterFunctionParameter.RunOnAnImage(parameters),
            mayChange = Manages(f, current),
        };
    }

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}\p{Nd} _.\-]{0,99}\z")]
    private static partial Regex FunctionName();
}
