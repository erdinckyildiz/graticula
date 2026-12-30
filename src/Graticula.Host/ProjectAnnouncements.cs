using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>Something the project tells whoever runs its server — ADR-382 §5.3.</summary>
/// <param name="Id">Its id, kept so that a reader's dismissal of it is.</param>
/// <param name="Title">The title.</param>
/// <param name="Description">A sentence or two.</param>
/// <param name="LinkText">The link's words, or null.</param>
/// <param name="LinkUrl">Where more is said, or null.</param>
/// <param name="Severity"><c>critical</c>, <c>important</c> or <c>information</c>.</param>
/// <param name="Published">When it was published.</param>
/// <param name="Expires">When it stops being shown, or null.</param>
/// <param name="Translations">Its words in other languages, by language: <c>title</c>, <c>description</c>, <c>linkText</c>.</param>
internal sealed record ProjectAnnouncement(
    string Id, string Title, string Description, string? LinkText, string? LinkUrl, string Severity, DateTimeOffset Published, DateTimeOffset? Expires,
    JsonObject? Translations);

/// <summary>
/// The project's announcements, read once a day and shown to whoever runs the server — ADR-382 §5.3, as ArcGIS Enterprise 12.2
/// brings Esri's.
/// </summary>
/// <remarks>
/// <para>
/// <b>A plain GET of one public file, the same for every server.</b> Nothing about this server is sent: which announcements
/// concern it — its version, its operating system — is decided here, from the whole file.
/// </para>
/// <para>
/// <b>Under the installation report's switch (ADR-352)</b>: off with <c>GRATICULA_TELEMETRY=off</c> and wherever <c>CI</c> is
/// set, because whoever turned that off was told that nothing would leave. An administrator may also turn only this off.
/// </para>
/// <para>
/// <b>Read as strictly as a stranger's file</b>: at most 256 KB, no redirect, plain text, and links only to the project's own two
/// addresses, so whoever could change the file could say something and could not send an administrator elsewhere.
/// </para>
/// </remarks>
internal sealed partial class ProjectAnnouncements : BackgroundService
{
    /// <summary>Whether they are wanted: <c>off</c>, or nothing for yes.</summary>
    public const string Setting = "announcements";

    /// <summary>The file as it was last read.</summary>
    public const string ReadSetting = "announcements_read";

    /// <summary>Where they are read from unless <c>GRATICULA_ANNOUNCEMENTS_URL</c> says otherwise.</summary>
    public const string DefaultUrl = "https://graticula.com/announcements.json";

    /// <summary>The largest file read.</summary>
    private const int MaximumBytes = 256 * 1024;

    private static readonly TimeSpan FirstAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(30);
    private static readonly string[] Hosts = ["graticula.com", "github.com"];
    private static readonly string[] Severities = ["critical", "important", "information"];

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };

    private readonly IServerSettingStore _settings;
    private readonly ILogger<ProjectAnnouncements> _log;
    private readonly SiteSingletons? _site;
    private readonly TimeProvider _time;
    private readonly Uri _url;

    public ProjectAnnouncements(
        IServerSettingStore settings, IConfiguration configuration, ILogger<ProjectAnnouncements> log, SiteSingletons? site = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(configuration);
        (_settings, _log, _site, _time) = (settings, log, site, time ?? TimeProvider.System);
        Allowed = InstallationReport.IsOn(configuration["GRATICULA_TELEMETRY"], configuration["CI"]);
        _url = Uri.TryCreate(configuration["GRATICULA_ANNOUNCEMENTS_URL"], UriKind.Absolute, out Uri? url) ? url : new Uri(DefaultUrl);
    }

    /// <summary>Whether this server may read them at all; an administrator cannot turn on what the deployment turned off.</summary>
    public bool Allowed { get; }

    /// <summary>Whether they are read: allowed here, and not turned off by an administrator.</summary>
    public async Task<bool> WantedAsync(CancellationToken cancellation) =>
        Allowed && (await _settings.ReadAsync(Setting, cancellation).ConfigureAwait(false))?.Value is not "off";

    /// <summary>When the file was last read, or null.</summary>
    public async Task<DateTimeOffset?> ReadAtAsync(CancellationToken cancellation) =>
        (await _settings.ReadAsync(ReadSetting, cancellation).ConfigureAwait(false))?.ChangedAt;

    /// <summary>Those that concern this server now, newest first; none while they are not wanted.</summary>
    public async Task<IReadOnlyList<ProjectAnnouncement>> ListAsync(CancellationToken cancellation) =>
        await WantedAsync(cancellation).ConfigureAwait(false) && await _settings.ReadAsync(ReadSetting, cancellation).ConfigureAwait(false) is { } read
            ? Concerning(read.Value, RunningVersion, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" : "linux", _time.GetUtcNow()) : [];

    /// <summary>This server's version.</summary>
    internal static string RunningVersion { get; } =
        typeof(ProjectAnnouncements).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    /// <summary>The announcements of a file that concern a server; one that cannot be read is left out, not the file.</summary>
    /// <param name="json">The file.</param>
    /// <param name="version">The server's version.</param>
    /// <param name="system"><c>windows</c> or <c>linux</c>.</param>
    /// <param name="now">The time.</param>
    public static IReadOnlyList<ProjectAnnouncement> Concerning(string json, string version, string system, DateTimeOffset now)
    {
        JsonArray? list;

        try
        {
            list = (JsonNode.Parse(json) as JsonObject)?["announcements"] as JsonArray;
        }
        catch (JsonException)
        {
            return [];
        }

        Version? running = Number(version);

        return
        [
            .. (list ?? []).OfType<JsonObject>()
                // Shown from one version on, and until the version that has the repair. A server whose version cannot be read is told.
                .Where(o => running is null || ((Number(Text(o, "from")) is not { } from || running >= from) && (Number(Text(o, "before")) is not { } before || running < before)))
                .Where(o => Text(o, "os") is not { } os || os.Equals(system, StringComparison.OrdinalIgnoreCase))
                .Select(One).OfType<ProjectAnnouncement>()
                .Where(a => a.Published <= now && (a.Expires is not { } until || until > now))
                .GroupBy(a => a.Id, StringComparer.Ordinal).Select(g => g.First())
                .OrderByDescending(a => a.Published).Take(50),
        ];
    }

    private static ProjectAnnouncement? One(JsonObject o)
    {
        string? id = Text(o, "announcementId"), title = Text(o, "title"), link = Text(o, "linkUrl"), severity = Text(o, "severity");

        if (id is null || !Ids().IsMatch(id) || title is null || title.Length > 200 || Moment(o, "publicationDate") is not { } published)
        {
            return null;
        }

        string description = Text(o, "description") ?? string.Empty;

        // A link that leaves the project's own pages is dropped, and what it says stays.
        bool ours = Uri.TryCreate(link, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps && Hosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase)
            && (!url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || url.AbsolutePath.StartsWith("/erdinckyildiz/graticula", StringComparison.OrdinalIgnoreCase));

        return new ProjectAnnouncement(id, title, description.Length > 1000 ? description[..1000] : description, ours ? Text(o, "linkText") : null, ours ? url!.AbsoluteUri : null,
            Severities.Contains(severity) ? severity! : "information", published, Moment(o, "expirationDate"), (o["translations"] as JsonObject)?.DeepClone() as JsonObject);
    }

    private static string? Text(JsonObject o, string name) =>
        o[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static DateTimeOffset? Moment(JsonObject o, string name) =>
        o[name] is JsonValue value && value.TryGetValue(out long at) && at is > 0 and < 253_402_300_799_000 ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;

    private static Version? Number(string? text) => Version.TryParse((text ?? string.Empty).TrimStart('v').Split('-')[0], out Version? version) ? version : null;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Allowed)
        {
            Log.Off(_log);
            return;
        }

        Log.On(_log, _url.Host);

        try
        {
            await Task.Delay(FirstAfter, _time, stoppingToken).ConfigureAwait(false);
            DateTimeOffset tried = DateTimeOffset.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    DateTimeOffset now = _time.GetUtcNow();

                    // Tried once a day whatever came of it: a server that cannot reach the address does not go on asking.
                    if (now - tried >= Every && (_site is null || await _site.LeadsAsync(SiteSingletons.Announcements, stoppingToken).ConfigureAwait(false))
                        && await WantedAsync(stoppingToken).ConfigureAwait(false)
                        && (await ReadAtAsync(stoppingToken).ConfigureAwait(false) is not { } last || now - last >= Every))
                    {
                        tried = now;
                        await FetchAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    Log.Failed(_log, e.Message);
                }

                await Task.Delay(Look, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>Reads the file now; false, and only noted, when it could not be.</summary>
    public async Task<bool> TryFetchAsync(CancellationToken cancellation)
    {
        try
        {
            return await FetchAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            Log.Failed(_log, e.Message);
            return false;
        }
    }

    /// <summary>Reads the file now and keeps it; whether it was read.</summary>
    public async Task<bool> FetchAsync(CancellationToken cancellation)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, _url);
        request.Headers.UserAgent.ParseAdd("Graticula");
        using HttpResponseMessage answer = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);

        if (!answer.IsSuccessStatusCode)
        {
            Log.Refused(_log, (int)answer.StatusCode);
            return false;
        }

        await using Stream body = await answer.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using MemoryStream held = new();
        byte[] buffer = new byte[16 * 1024];

        for (int read; (read = await body.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0;)
        {
            if (held.Length + read > MaximumBytes)
            {
                Log.Failed(_log, "the file is too large");
                return false;
            }

            held.Write(buffer, 0, read);
        }

        string text = System.Text.Encoding.UTF8.GetString(held.ToArray()).TrimStart('\uFEFF');

        try
        {
            if ((JsonNode.Parse(text) as JsonObject)?["announcements"] is not JsonArray)
            {
                Log.Failed(_log, "the answer has no announcements");
                return false;
            }
        }
        catch (JsonException)
        {
            Log.Failed(_log, "the answer is not JSON");
            return false;
        }

        await _settings.WriteAsync(ReadSetting, text, null, cancellation).ConfigureAwait(false);
        return true;
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Ids();

    private static partial class Log
    {
        [LoggerMessage(EventId = 3160, Level = LogLevel.Information,
            Message = "Announcements: on. Once a day this server reads a public file from {Host} and sends nothing about itself; an administrator may turn it off, and GRATICULA_TELEMETRY=off does (ADR-382).")]
        public static partial void On(ILogger logger, string host);

        [LoggerMessage(EventId = 3161, Level = LogLevel.Information, Message = "Announcements: off. This server does not read the file of the project's announcements (ADR-382).")]
        public static partial void Off(ILogger logger);

        [LoggerMessage(EventId = 3162, Level = LogLevel.Debug, Message = "The announcements could not be read: {Reason}. Tried again tomorrow.")]
        public static partial void Failed(ILogger logger, string reason);

        [LoggerMessage(EventId = 3163, Level = LogLevel.Debug, Message = "The announcements' address answered {Status}. Tried again tomorrow.")]
        public static partial void Refused(ILogger logger, int status);
    }
}
