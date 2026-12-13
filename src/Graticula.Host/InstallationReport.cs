using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Tells graticula.com that this server is running — ADR-352. Ten minutes after start, then weekly: a random id kept in
/// the platform store, the version, and whether this is the first report. Nothing else. Off with
/// <c>GRATICULA_TELEMETRY=off</c>, and off wherever <c>CI</c> is set.
/// </summary>
internal sealed partial class InstallationReport : BackgroundService
{
    /// <summary>The server-wide setting the install's id is kept under, shared by every node of a site.</summary>
    public const string IdSetting = "install_id";

    /// <summary>The server-wide setting that records when the last report was answered.</summary>
    public const string ReportedSetting = "install_reported";

    /// <summary>Where reports go unless <c>GRATICULA_TELEMETRY_URL</c> says otherwise.</summary>
    public const string DefaultUrl = "https://graticula.com/telemetry/v1/ping";

    /// <summary>How long a server must have been up before its first report: a start-and-stop is not an install.</summary>
    public static readonly TimeSpan FirstAfter = TimeSpan.FromMinutes(10);

    /// <summary>How often a running server reports.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(7);

    /// <summary>How often the server looks whether a week has passed; a failed report is tried again then.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromDays(1);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly IServerSettingStore _settings;
    private readonly ILogger<InstallationReport> _log;
    private readonly SiteSingletons? _site;
    private readonly TimeProvider _time;
    private readonly bool _on;
    private readonly Uri _url;

    public InstallationReport(
        IServerSettingStore settings, IConfiguration configuration, ILogger<InstallationReport> log,
        SiteSingletons? site = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(log);
        _settings = settings;
        _log = log;
        _site = site;
        _time = time ?? TimeProvider.System;
        _on = IsOn(configuration["GRATICULA_TELEMETRY"], configuration["CI"]);
        _url = Uri.TryCreate(configuration["GRATICULA_TELEMETRY_URL"], UriKind.Absolute, out Uri? url) ? url : new Uri(DefaultUrl);
    }

    /// <summary>
    /// Whether reports are sent: not when the setting says off, false, 0 or no, and not when a CI system set <c>CI</c>
    /// (to anything but false), so a pipeline that runs the server is not counted as an install.
    /// </summary>
    public static bool IsOn(string? setting, string? ci)
    {
        if (setting is { } s && s.Trim().ToLowerInvariant() is "off" or "false" or "0" or "no")
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(ci) || ci.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a report is due: never sent, or the last one a week ago or more.</summary>
    public static bool Due(DateTimeOffset? lastReported, DateTimeOffset now) =>
        lastReported is not { } last || now - last >= Every;

    /// <summary>The body sent: the id, the version and the event, and nothing else.</summary>
    public static object Body(string id, string version, bool first) =>
        new { id, version, @event = first ? "install" : "running" };

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_on)
        {
            Log.Off(_log);
            return;
        }

        Log.On(_log, _url.Host);

        try
        {
            await Task.Delay(FirstAfter, _time, stoppingToken).ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_site is null || await _site.LeadsAsync(SiteSingletons.InstallationReport, stoppingToken).ConfigureAwait(false))
                    {
                        await ReportIfDueAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Never what an administrator sees go wrong: tried again tomorrow.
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

    private async Task ReportIfDueAsync(CancellationToken cancellation)
    {
        StoredSetting? reported = await _settings.ReadAsync(ReportedSetting, cancellation).ConfigureAwait(false);
        DateTimeOffset? last = reported is not null
            && DateTimeOffset.TryParse(reported.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at)
            ? at
            : null;
        DateTimeOffset now = _time.GetUtcNow();

        if (!Due(last, now))
        {
            return;
        }

        StoredSetting? stored = await _settings.ReadAsync(IdSetting, cancellation).ConfigureAwait(false);
        string id = stored?.Value ?? Guid.NewGuid().ToString("N");

        if (stored is null)
        {
            await _settings.WriteAsync(IdSetting, id, null, cancellation).ConfigureAwait(false);
        }

        using HttpResponseMessage response = await Http.PostAsJsonAsync(_url, Body(id, Version(), first: last is null), cancellation)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            Log.Answered(_log, (int)response.StatusCode, _url.Host);
            return;
        }

        await _settings.WriteAsync(ReportedSetting, now.ToString("O", CultureInfo.InvariantCulture), null, cancellation).ConfigureAwait(false);
        Log.Reported(_log, _url.Host);
    }

    private static string Version() =>
        typeof(InstallationReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";

    private static partial class Log
    {
        [LoggerMessage(EventId = 3155, Level = LogLevel.Information,
            Message = "Installation report: on. Once a week this server sends a random id and its version to {Host}; GRATICULA_TELEMETRY=off turns it off (ADR-352).")]
        public static partial void On(ILogger logger, string host);

        [LoggerMessage(EventId = 3156, Level = LogLevel.Information, Message = "Installation report: off.")]
        public static partial void Off(ILogger logger);

        [LoggerMessage(EventId = 3157, Level = LogLevel.Debug, Message = "Installation report sent to {Host}.")]
        public static partial void Reported(ILogger logger, string host);

        [LoggerMessage(EventId = 3158, Level = LogLevel.Debug, Message = "Installation report answered {Status} by {Host}. Tried again tomorrow.")]
        public static partial void Answered(ILogger logger, int status, string host);

        [LoggerMessage(EventId = 3159, Level = LogLevel.Debug, Message = "Installation report not sent: {Reason}. Tried again tomorrow.")]
        public static partial void Failed(ILogger logger, string reason);
    }
}
