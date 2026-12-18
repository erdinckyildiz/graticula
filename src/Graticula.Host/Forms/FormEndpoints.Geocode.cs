using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Geocoding;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Forms;

/// <summary>
/// Address questions — Survey123's Address, a <c>text</c> question with the <c>geocode</c> appearance (ADR-362 §5.16): which
/// locator each one searches with, for whom.
/// </summary>
/// <remarks>
/// <para>
/// <b>Worked out per request, not stored with the form.</b> A locator is an item with its own sharing, and the portal's
/// order of locators is the administrator's to change, so the address a question is given depends on who opens the form
/// and when: the locator <c>geocode=</c> names when that person may use it, otherwise the first locator of the portal's
/// order they may use — the one <c>portals/self</c> gives them first in <c>helperServices.geocode</c>, as Survey123's
/// default is the organization's.
/// </para>
/// <para>
/// <b>A named locator the person may not use gives no locator, not the default</b> (INFERRED, ADR-362 §5.16 (af)): the
/// author chose that one, and a different locator's addresses in its place would be answers nobody chose. The question is
/// then a text box, which is what it is offline too.
/// </para>
/// <para>
/// <b>The addresses are relative to this server</b> — its path base and the service's path — so the form page fetches them
/// on its own origin with the member's own sign-in, as it fetches the layers a form queries (ADR-287 §5.23 (a)).
/// </para>
/// </remarks>
public static partial class FormEndpoints
{
    /// <summary>
    /// The GeocodeServer address of each locator the form's address questions name, and under the empty key the default,
    /// for the person asking; null where there is none they may use. Empty when the form has no address question.
    /// </summary>
    internal static async Task<Dictionary<string, string?>> GeocodersAsync(HttpContext context, FormDefinition definition, CancellationToken cancellation)
    {
        Dictionary<string, string?> found = new(StringComparer.Ordinal);
        List<FormQuestion> addresses = [.. definition.AllQuestions.Where(q => q.Geocodes)];

        if (addresses.Count == 0)
        {
            return found;
        }

        string origin = context.Request.PathBase.Value ?? string.Empty;
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (addresses.Any(q => q.Locator is null))
        {
            try
            {
                List<Dictionary<string, object?>> order = await GeocodeServerEndpoints.PortalLocatorsAsync(context, current, origin, cancellation).ConfigureAwait(false);
                found[string.Empty] = order.Select(e => e.GetValueOrDefault("url") as string).FirstOrDefault(u => !string.IsNullOrEmpty(u));
            }
            catch (System.Data.Common.DbException)
            {
                found[string.Empty] = null;
            }
        }

        IDocumentStore? documents = context.RequestServices.GetService<IDocumentStore>();

        foreach (string id in addresses.Select(q => q.Locator).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            Document? locator;

            try
            {
                locator = documents is null ? null : await GeocodeServerEndpoints.ReadableLocatorAsync(context, documents, id, cancellation).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException)
            {
                locator = null;
            }

            found[id] = locator is null ? null : GeocodeServerEndpoints.LocatorAddress(origin, locator.Id);
        }

        return found;
    }

    /// <summary>
    /// Address questions that name a locator the person publishing may not use, or that is not a locator: refused at the
    /// row, as a layer a form queries is (ADR-287 §5.23). A locator is answered as not there whether it is missing or not
    /// shared with them, as the locator's own service answers.
    /// </summary>
    private static async Task<List<FormIssue>> LocatorProblemsAsync(HttpContext context, FormDefinition definition, CancellationToken cancellation)
    {
        List<FormIssue> problems = [];
        List<FormQuestion> named = [.. definition.AllQuestions.Where(q => q.Geocodes && q.Locator is not null)];

        if (named.Count == 0)
        {
            return problems;
        }

        Dictionary<string, string?> geocoders = await GeocodersAsync(context, definition, cancellation).ConfigureAwait(false);

        foreach (FormQuestion q in named)
        {
            if (geocoders.GetValueOrDefault(q.Locator!) is null)
            {
                problems.Add(new FormIssue("survey", q.Row, "bind::esri:parameters",
                    $"There is no locator '{q.Locator}' on this server that you can use. Name one you can use in geocode=, or leave geocode= out to search with the organization's default locator."));
            }
        }

        return problems;
    }

    /// <summary>
    /// The check's notices, and one for each address question that has no locator the person checking may use: the form
    /// is still accepted, and the question is filled in as plain text until there is one (ADR-362 §5.16).
    /// </summary>
    internal static async Task<IReadOnlyList<FormIssue>> NoticesAsync(HttpContext context, FormCheck check, CancellationToken cancellation)
    {
        if (check.Definition is not { } definition || !definition.AllQuestions.Any(q => q.Geocodes && q.Locator is null))
        {
            return check.Notices;
        }

        Dictionary<string, string?> geocoders = await GeocodersAsync(context, definition, cancellation).ConfigureAwait(false);

        if (geocoders.GetValueOrDefault(string.Empty) is not null)
        {
            return check.Notices;
        }

        return [.. check.Notices, .. definition.AllQuestions.Where(q => q.Geocodes && q.Locator is null).Select(q => new FormIssue("survey", q.Row, "appearance",
            $"'{q.Name}' searches addresses, and there is no locator on this server that you can use, so it is filled in as plain text. An administrator sets the organization's locators in its settings, under Geocoding."))];
    }
}
