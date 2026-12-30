using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The doors onto <see cref="ServiceSources"/> — ADR-394: ArcGIS's <c>GetServiceDatastoreInfo</c> task, the portal's
/// <c>datastores/find</c>, and this console's own two readings.
/// </summary>
internal static class ServiceSourcesEndpoints
{
    /// <summary>The service, as ArcGIS Server names it; its SOAP twin at <c>/services/System/PublishingTools</c> is Pro's.</summary>
    public const string ServicePath = "/rest/services/System/PublishingTools/GPServer";

    private const string Task = "GetServiceDatastoreInfo";
    private const string Result = "datastoreInfo";
    private static readonly string[] TaskNames = [Task];

    /// <summary>Maps the routes.</summary>
    public static void Map(WebApplication app)
    {
        app.MapMethods(ServicePath, ["GET", "POST"], ServiceAsync).Governed(SharingGovernedExtensions.Public);
        app.MapMethods(ServicePath + "/{task}", ["GET", "POST"], DescribeAsync).Governed(SharingGovernedExtensions.Public);
        app.MapMethods(ServicePath + "/{task}/submitJob", ["GET", "POST"], SubmitAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}", ["GET", "POST"], JobAsync).Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}/results/{param}", ["GET", "POST"], ResultAsync)
            .Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(ServicePath + "/{task}/jobs/{jobId}/inputs/{param}", ["GET", "POST"], InputAsync)
            .Governed(SharingGovernedExtensions.ByService);

        app.MapMethods(PortalEndpoints.Path + "/portals/{id}/datastores/find", ["GET", "POST"], PortalFindAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();

        app.MapGet("/admin/datasources/relationships.csv", FileAsync);
        app.MapGet("/admin/datasources/{id:guid}/services", UsersAsync);
    }

    private static Task ServiceAsync(HttpContext context) => AnalysisEndpoints.WriteAsync(context, new
    {
        currentVersion = Graticula.Api.ArcGis.FeatureServerMetadataWriter.CurrentVersion,
        serviceDescription = "What a publisher asks about a service: the data stores, tables and files it reads (ADR-394).",
        tasks = TaskNames,
        taskNames = TaskNames,
        executionType = "esriExecutionTypeAsynchronous",
        resultMapServerName = string.Empty,
        maximumRecords = 1000,
        capabilities = string.Empty,
    });

    private static async Task DescribeAsync(HttpContext context, string task)
    {
        if (!await KnownAsync(context, task).ConfigureAwait(false))
        {
            return;
        }

        static object Parameter(string name, string type, string label, bool required, bool output = false) => new
        {
            name,
            dataType = type,
            displayName = label,
            description = string.Empty,
            direction = output ? "esriGPParameterDirectionOutput" : "esriGPParameterDirectionInput",
            defaultValue = (string?)null,
            parameterType = output ? "esriGPParameterTypeDerived" : required ? "esriGPParameterTypeRequired" : "esriGPParameterTypeOptional",
            category = string.Empty,
        };

        await AnalysisEndpoints.WriteAsync(context, new
        {
            name = Task,
            displayName = "Get Service Datastore Info",
            description = "The data stores a service reads, the tables and files in them, and which layer reads which.",
            category = string.Empty,
            helpUrl = string.Empty,
            executionType = "esriExecutionTypeAsynchronous",
            parameters = new[]
            {
                Parameter("serviceName", "GPString", "Service Name", true),
                Parameter("serviceType", "GPString", "Service Type", true),
                Parameter("serviceFolder", "GPString", "Service Folder", false),
                Parameter("options", "GPString", "Options", false),
                Parameter(Result, "GPString", "Datastore Info", false, output: true),
            },
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Submits: finds the service and answers a job that is already done.
    /// </summary>
    /// <remarks>
    /// <b>The job is the service's own id</b>, because there is no work to keep: the answer is a reading of the catalogue, made
    /// when the result is asked for and checked against the reader then. So a job read tomorrow says what is true tomorrow, and
    /// one read by somebody who may not see the service says there is none.
    /// </remarks>
    private static async Task SubmitAsync(HttpContext context, string task, CancellationToken cancellation)
    {
        if (!await KnownAsync(context, task).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await AnalysisEndpoints.RefuseAsync(context, 499, "Sign in to ask what a service reads: its owner and an administrator may.").ConfigureAwait(false);
            return;
        }

        Func<string, string?> asked = await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false);
        string name = (asked("serviceName") ?? string.Empty).Trim();
        string type = (asked("serviceType") ?? string.Empty).Trim();
        string? folder = asked("serviceFolder")?.Trim().Trim('/') is { Length: > 0 } given ? given : null;

        if (name.Length == 0 || type.Length == 0)
        {
            await RefusedAsync(context, 400, "serviceName and serviceType are both required.").ConfigureAwait(false);
            return;
        }

        // The documentation takes MapServer only; the same service's FeatureServer and an image service have the same answer.
        if (!type.Equals("MapServer", StringComparison.OrdinalIgnoreCase) && !type.Equals("FeatureServer", StringComparison.OrdinalIgnoreCase)
            && !type.Equals("ImageServer", StringComparison.OrdinalIgnoreCase))
        {
            await RefusedAsync(context, 400, $"serviceType '{type}' has no data stores to say here: it is MapServer, FeatureServer or ImageServer.").ConfigureAwait(false);
            return;
        }

        if (asked("options") is { Length: > 0 } options && !IsObject(options))
        {
            await RefusedAsync(context, 400, "options is a JSON object, such as {\"keepDeprecatedProperties\": true}.").ConfigureAwait(false);
            return;
        }

        Guid? found = type.Equals("ImageServer", StringComparison.OrdinalIgnoreCase)
            ? (await context.RequestServices.GetRequiredService<ICoverageCatalog>().FindAsync(folder, name, cancellation).ConfigureAwait(false))?.ServiceId
            : (await ServicesAsync(context, cancellation).ConfigureAwait(false)).FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.Folder ?? string.Empty, folder ?? string.Empty, StringComparison.OrdinalIgnoreCase))?.Id;

        if (found is not { } id || await AnswerAsync(context, id, cancellation).ConfigureAwait(false) is null)
        {
            await RefusedAsync(context, 404, $"There is no service '{(folder is null ? string.Empty : folder + "/")}{name}' of type {type} that you manage.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new { jobId = AnalysisEndpoints.JobIdOf(id), jobStatus = "esriJobSubmitted" }).ConfigureAwait(false);
    }

    private static async Task JobAsync(HttpContext context, string task, string jobId, CancellationToken cancellation)
    {
        if (await OfJobAsync(context, task, jobId, cancellation).ConfigureAwait(false) is null)
        {
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new
        {
            jobId,
            jobStatus = "esriJobSucceeded",
            results = new Dictionary<string, object> { [Result] = new { paramUrl = $"results/{Result}" } },
            inputs = new Dictionary<string, object>
            {
                ["serviceName"] = new { paramUrl = "inputs/serviceName" },
                ["serviceType"] = new { paramUrl = "inputs/serviceType" },
                ["serviceFolder"] = new { paramUrl = "inputs/serviceFolder" },
            },
            messages = Array.Empty<object>(),
        }).ConfigureAwait(false);
    }

    private static async Task ResultAsync(HttpContext context, string task, string jobId, string param, CancellationToken cancellation)
    {
        if (await OfJobAsync(context, task, jobId, cancellation).ConfigureAwait(false) is not { } answer)
        {
            return;
        }

        if (!param.Equals(Result, StringComparison.OrdinalIgnoreCase))
        {
            await RefusedAsync(context, 400, $"The job has no result '{param}'. It has '{Result}'.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new
        {
            paramName = Result,
            dataType = "GPString",
            value = new
            {
                serviceName = answer.Name,
                serviceType = answer.Type,
                serviceFolder = answer.Folder ?? string.Empty,
                datastores = ServiceSources.Stores(answer.Reading),
                datasets = ServiceSources.Datasets(answer.Reading),
                layers = ServiceSources.Layers(answer.Reading),
            },
        }).ConfigureAwait(false);
    }

    private static async Task InputAsync(HttpContext context, string task, string jobId, string param, CancellationToken cancellation)
    {
        if (await OfJobAsync(context, task, jobId, cancellation).ConfigureAwait(false) is not { } answer)
        {
            return;
        }

        string? value = param switch
        {
            "serviceName" => answer.Name,
            "serviceType" => answer.Type,
            "serviceFolder" => answer.Folder ?? string.Empty,
            _ => null,
        };

        if (value is null)
        {
            await RefusedAsync(context, 400, $"The job has no input '{param}'.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, new { paramName = param, dataType = "GPString", value }).ConfigureAwait(false);
    }

    /// <summary>What a service the caller manages reads.</summary>
    internal sealed record Answer(string? Folder, string Name, string Type, ServiceSources.Reading Reading);

    /// <summary>
    /// What a service reads, for whoever manages it; null for one that is not there or not theirs — the same answer.
    /// </summary>
    internal static async Task<Answer?> AnswerAsync(HttpContext context, Guid id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<PublishedService> services = await ServicesAsync(context, cancellation).ConfigureAwait(false);

        if (services.FirstOrDefault(s => s.Id == id) is { } service)
        {
            return LayerAccess.MayManage(service.Owner, current.Principal, current.Authorization)
                ? new Answer(service.Folder, service.Name, "MapServer", ServiceSources.Of(service,
                    await ServiceSources.StoresAsync(context.RequestServices.GetRequiredService<IAdminCatalog>(), cancellation).ConfigureAwait(false),
                    other => services.FirstOrDefault(s => s.Id == other)))
                : null;
        }

        return (await context.RequestServices.GetRequiredService<ICoverageCatalog>().ListAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(c => c.ServiceId == id) is { } coverage
            && LayerAccess.MayManage(coverage.Owner, current.Principal, current.Authorization)
            ? new Answer(coverage.Folder, coverage.ServiceName, "ImageServer", ServiceSources.Of(coverage))
            : null;
    }

    private static async Task<IReadOnlyList<PublishedService>> ServicesAsync(HttpContext context, CancellationToken cancellation) =>
        (await context.RequestServices.GetRequiredService<CatalogFallback>().ListServicesAsync(cancellation).ConfigureAwait(false)).Services ?? [];

    private static async Task<Answer?> OfJobAsync(HttpContext context, string task, string jobId, CancellationToken cancellation)
    {
        if (!await KnownAsync(context, task).ConfigureAwait(false))
        {
            return null;
        }

        if (jobId.Length == 33 && jobId[0] == 'j' && Guid.TryParseExact(jobId[1..], "N", out Guid id)
            && await AnswerAsync(context, id, cancellation).ConfigureAwait(false) is { } answer)
        {
            return answer;
        }

        await AnalysisEndpoints.RefuseAsync(context, 404, $"There is no job '{jobId}' of yours here.").ConfigureAwait(false);
        return null;
    }

    private static async Task<bool> KnownAsync(HttpContext context, string task)
    {
        if (string.Equals(task, Task, StringComparison.Ordinal))
        {
            return true;
        }

        await AnalysisEndpoints.RefuseAsync(context, 404, $"There is no task '{task}' here. The task is {Task}.").ConfigureAwait(false);
        return false;
    }

    /// <summary>A refusal of a signed-in caller, in the body with HTTP 200 for the reason <see cref="RasterAnalysisEndpoints"/> gives.</summary>
    private static Task RefusedAsync(HttpContext context, int code, string message) => RasterAnalysisEndpoints.RefuseSignedInAsync(context, code, message);

    private static bool IsObject(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>portals/{id}/datastores/find</c>. Somebody who may not register a data store is answered no matches, as documented,
    /// rather than told what is there.
    /// </summary>
    private static async Task PortalFindAsync(HttpContext context, string id, IAdminCatalog catalog, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!current.Authorization.Allows(Privilege.ContentRegisterDataStore))
        {
            await AnalysisEndpoints.WriteAsync(context, ServiceSources.Answer([])).ConfigureAwait(false);
            return;
        }

        Func<string, string?> asked = await AnalysisEndpoints.ParametersOfAsync(context, cancellation).ConfigureAwait(false);
        (IReadOnlyList<(Guid, bool)>? matches, string? why) =
            await ServiceSources.FindAsync(catalog, asked("datastoreToSearch"), cancellation).ConfigureAwait(false);

        if (matches is null)
        {
            await RefusedAsync(context, 400, why!).ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, ServiceSources.Answer(matches)).ConfigureAwait(false);
    }

    private static async Task FileAsync(HttpContext context, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        string file = await ServiceSources.FileAsync(context, cancellation).ConfigureAwait(false);
        await Results.File(Encoding.UTF8.GetBytes(file), "text/csv; charset=utf-8", "service-data-sources.csv").ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The services that read a source, for the Data sources screen: the ones the reader manages by name, and how many others.
    /// </summary>
    private static async Task UsersAsync(HttpContext context, Guid id, IAdminCatalog catalog, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyDictionary<string, ServiceSources.Store> stores = await ServiceSources.StoresAsync(catalog, cancellation).ConfigureAwait(false);
        string wanted = id.ToString("N");

        if (stores.FirstOrDefault(s => s.Value.Id == wanted) is not { Key: not null } source)
        {
            await Results.Json(new { error = $"No data source '{id}'." }, statusCode: 404).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<PublishedService> services = await ServicesAsync(context, cancellation).ConfigureAwait(false);
        List<object> named = [];
        int others = 0;

        foreach (PublishedService service in services.OrderBy(s => s.Qualified(), StringComparer.OrdinalIgnoreCase))
        {
            ServiceSources.Reading reading = ServiceSources.Of(service, stores, other => services.FirstOrDefault(s => s.Id == other));
            string[] tables = [.. reading.Datasets.Where(d => d.Store == wanted).Select(d => d.Name).Distinct(StringComparer.Ordinal)];

            if (tables.Length == 0)
            {
                continue;
            }

            if (LayerAccess.MayManage(service.Owner, current.Principal, current.Authorization))
            {
                named.Add(new { name = service.Name, folder = service.Folder, title = service.Title, tables });
            }
            else
            {
                others++;
            }
        }

        await Results.Json(new { source = source.Key, services = named, others }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static string Qualified(this PublishedService service) => service.Folder is null ? service.Name : $"{service.Folder}/{service.Name}";
}
