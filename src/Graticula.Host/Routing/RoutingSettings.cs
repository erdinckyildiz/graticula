using System;
using System.Globalization;
using Graticula.Platform.Identity;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host.Routing;

/// <summary>
/// The optional Valhalla behind <c>Utilities/Routing/NAServer</c> — ADR-323 §5.2. Read once at start; a value that cannot
/// work refuses to start with its key named, as the geocoder's settings do (ADR-258).
/// </summary>
/// <param name="ValhallaUrl">Valhalla's address, ending in a slash.</param>
/// <param name="Costing">The costing model: <c>auto</c>, <c>truck</c>, <c>bicycle</c> or <c>pedestrian</c>.</param>
/// <param name="Timeout">One request's deadline.</param>
/// <param name="Sharing">Who may use the service.</param>
internal sealed record RoutingSettings(Uri ValhallaUrl, string Costing, TimeSpan Timeout, SharingScope Sharing)
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Graticula:Routing";

    /// <summary>The folder the service is listed in.</summary>
    public const string Folder = "Utilities";

    /// <summary>The service's name in its folder.</summary>
    public const string Name = "Routing";

    /// <summary>The value of the organisation's <c>network_service</c> setting that chooses this service (ADR-322 §5.8).</summary>
    public const string SettingValue = "Utilities/Routing";

    /// <summary>The service's path.</summary>
    public const string Path = "/rest/services/Utilities/Routing/NAServer";

    /// <summary>The settings, or null when no Valhalla is configured.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The settings.</returns>
    public static RoutingSettings? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration[$"{Section}:ValhallaUrl"] is not { Length: > 0 } url)
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? address)
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(address.Query))
        {
            throw new InvalidOperationException(
                $"{Section}:ValhallaUrl is '{url}', which is not an absolute http or https URL without a query. "
                + "It is the address of a Valhalla router this server's operator runs, such as http://127.0.0.1:8002/ — "
                + "the server asks it /route, /isochrone and /sources_to_targets.");
        }

        if (!address.AbsolutePath.EndsWith('/'))
        {
            address = new Uri(address.GetLeftPart(UriPartial.Path) + "/");
        }

        string costing = (configuration[$"{Section}:Costing"] ?? "auto").Trim().ToLowerInvariant();

        if (costing is not ("auto" or "truck" or "bicycle" or "pedestrian"))
        {
            throw new InvalidOperationException(
                $"{Section}:Costing is '{costing}'; it must be auto, truck, bicycle or pedestrian — the Valhalla costing model asked for.");
        }

        double seconds = 10;

        if (configuration[$"{Section}:TimeoutSeconds"] is { Length: > 0 } timeout
            && (!double.TryParse(timeout, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                || seconds <= 0 || seconds > 120))
        {
            throw new InvalidOperationException(
                $"{Section}:TimeoutSeconds is '{timeout}'; it must be a number of seconds above 0 and at most 120.");
        }

        // The organisation by default, as the geocoder (ADR-258 §5.7 (2)): public would make every configured server an
        // open proxy onto the operator's router.
        SharingScope sharing = (configuration[$"{Section}:Sharing"] ?? "organization").Trim().ToLowerInvariant() switch
        {
            "public" => SharingScope.Public,
            "organization" or "organisation" => SharingScope.Organization,
            "private" => SharingScope.Private,
            "allorganizations" => SharingScope.AllOrganizations,

            // A group scope names groups an item is shared with; a service that lives in configuration has no item and no
            // list, so it is refused by name rather than read as something narrower — the geocoder's rule (ADR-258).
            "group" => throw new InvalidOperationException(
                $"{Section}:Sharing cannot be group: the routing service is configuration, not an item, and has no groups "
                + "to be shared with. Use organization, or private for administrators only."),
            string other => throw new InvalidOperationException(
                $"{Section}:Sharing is '{other}'; it must be public, allorganizations, organization or private."),
        };

        return new RoutingSettings(address, costing, TimeSpan.FromSeconds(seconds), sharing);
    }
}
