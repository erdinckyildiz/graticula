using System;
using System.Threading.Tasks;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host;

/// <summary>What a machine of a site does — ADR-396 §5.1, <c>Graticula:Role</c>.</summary>
internal enum MachineRole
{
    /// <summary>Everything, which is the one server most deployments are.</summary>
    Everything,

    /// <summary>Everything but notebooks, which another machine of the site runs.</summary>
    Server,

    /// <summary>Notebooks and nothing else: no request of a client is answered here.</summary>
    Notebooks,
}

/// <summary>Reads a machine's role, and what follows from it.</summary>
internal static class MachineRoles
{
    /// <summary>The role as configured.</summary>
    /// <exception cref="InvalidOperationException">The setting names no role.</exception>
    public static MachineRole Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return configuration["Graticula:Role"]?.Trim().ToLowerInvariant() switch
        {
            null or "" => MachineRole.Everything,
            "server" => MachineRole.Server,
            "notebooks" => MachineRole.Notebooks,
            var other => throw new InvalidOperationException(
                $"Graticula:Role is '{other}'. Leave it unset for a server that does everything, or set 'server' (everything but notebooks) "
                + "or 'notebooks' (notebooks and nothing else) — docs/deployment.md §1.7."),
        };
    }

    /// <summary>The role as a machine's row says it, or null for one that does everything.</summary>
    public static string? Word(MachineRole role) => role switch
    {
        MachineRole.Server => "server",
        MachineRole.Notebooks => "notebooks",
        _ => null,
    };

    /// <summary>Whether a machine of this role takes jobs of a kind.</summary>
    public static bool Takes(MachineRole role, JobKind kind) => role switch
    {
        MachineRole.Server => kind != JobKind.Notebook,
        MachineRole.Notebooks => kind == JobKind.Notebook,
        _ => true,
    };

    /// <summary>
    /// What a machine for notebooks answers a client: its health, and one sentence for the rest. Put before the pipeline a notebook's own
    /// questions go through (<see cref="Mcp.McpPipeline"/>), so those are answered here as on every machine.
    /// </summary>
    public static async Task NotebooksOnlyAsync(HttpContext context, Func<Task> next)
    {
        PathString path = context.Request.Path;

        // /rest/info is the one request a machine sends itself before it says that it is ready.
        if (path.StartsWithSegments("/healthz") || path.Equals("/rest/info") || path.Equals("/rest/info/healthcheck"))
        {
            await next().ConfigureAwait(false);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new { code = 503, message = "This machine runs notebooks and answers nothing else. Ask the site's own address.", details = Array.Empty<string>() },
        }, context.RequestAborted).ConfigureAwait(false);
    }
}
