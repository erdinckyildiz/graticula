using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Notebooks;

/// <summary>
/// What a notebook may ask of this server — ADR-385 §5.4: its services and its content, as the member who runs it, through the
/// doors that member's browser uses.
/// </summary>
/// <remarks>
/// <b>Not every door.</b> A notebook may be somebody else's, opened because it was shared; its cells still run with the rights of
/// whoever runs them. The administration of the server, its members, their sign-in and their tokens are therefore not reached from
/// one, whatever those rights are.
/// </remarks>
internal sealed partial class NotebookDoor
{
    private const int MostAnswer = 256 * 1024 * 1024;

    private readonly InProcessRest _rest;

    private NotebookDoor(InProcessRest rest) => _rest = rest;

    /// <summary>The door as a member sees it now, or null when they are gone or disabled.</summary>
    public static async Task<(NotebookDoor Door, RequestPrincipal Principal)?> AsAsync(
        IServiceProvider services, string member, string origin, CancellationToken cancellation)
    {
        (Principal Principal, PasswordHash? Credential)? found =
            await services.GetRequiredService<IIdentityStore>().FindForLoginAsync(member, cancellation).ConfigureAwait(false);

        if (found is not { } known || known.Principal.IsDisabled)
        {
            return null;
        }

        RequestPrincipal principal = await services.GetRequiredService<Authentication>().ForAsync(known.Principal, cancellation).ConfigureAwait(false);
        PackagingCaller carrier = PackagingCaller.Background(services, principal, origin);

        return (new NotebookDoor(new InProcessRest(
            carrier.Carrier, services.GetRequiredService<McpPipeline>().Pipeline ?? throw new InvalidOperationException("The server is starting."),
            TimeSpan.FromMinutes(10), MostAnswer, principal, "Graticula-Notebook", synchronising: false)), principal);
    }

    /// <summary>Why a notebook may not ask for this, or null when it may.</summary>
    public static string? Refusal(string method, string path)
    {
        if (method is not ("GET" or "POST"))
        {
            return "A notebook sends GET and POST.";
        }

        // The path is matched as it is written, so nothing in it may be another way of writing something else.
        if (!Plain().IsMatch(path) || path.Contains("..", StringComparison.Ordinal) || path.Contains("//", StringComparison.Ordinal))
        {
            return $"'{path}' is not a path of this server: start it with /rest/services or /sharing/rest, and send its parameters apart from it.";
        }

        bool Under(string root) => path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) || path.Equals(root, StringComparison.OrdinalIgnoreCase);

        bool open = Under("/rest/services")
            || Under("/sharing/rest/content")
            || Under("/sharing/rest/search")
            || (method == "GET" && (path.Equals("/sharing/rest/community/self", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/sharing/rest/portals/self", StringComparison.OrdinalIgnoreCase)
                || Group().IsMatch(path)))
            || (method == "POST" && path.Equals("/admin/coverages/upload", StringComparison.OrdinalIgnoreCase));

        return open ? null : $"{path} is not reached from a notebook: it reads and publishes services and content, and administers nothing.";
    }

    /// <summary>Asks, and answers what came back.</summary>
    public Task<RestAnswer> SendAsync(
        string method, string path, IReadOnlyDictionary<string, string> values, RestFile? file, CancellationToken cancellation) =>
        _rest.SendAsync(method == "GET" ? new RestRequest("GET", path, Query: values) : new RestRequest("POST", path, Form: values, File: file), cancellation);

    [GeneratedRegex(@"^/(?:[A-Za-z0-9_.~()@+,=&;:!$'* -]|%20|%[C-Fc-f][0-9A-Fa-f]%[89ABab][0-9A-Fa-f]|%[89ABab][0-9A-Fa-f]|[^\x00-\x7F]|/)*\z")]
    private static partial Regex Plain();

    [GeneratedRegex(@"^/sharing/rest/community/groups/[0-9a-f]{32}\z", RegexOptions.IgnoreCase)]
    private static partial Regex Group();
}
