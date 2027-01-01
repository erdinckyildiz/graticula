using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Tenancy;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Field;

/// <summary>Deletes, every hour and once a site, the positions an organisation no longer keeps — ADR-398 §5.3.</summary>
/// <remarks><b>Whether sharing is on is not asked</b>: what was collected before it was turned off gets older all the same.</remarks>
internal sealed partial class FieldRetention(FieldStore store, IServerSettingStore settings, ILogger<FieldRetention> logger, SiteSingletons? site = null)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (site is null || await site.LeadsAsync(SiteSingletons.FieldPositions, stoppingToken).ConfigureAwait(false))
                {
                    await PassAsync(DateTimeOffset.UtcNow, stoppingToken).ConfigureAwait(false);
                }

                await Task.Delay(Every, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // one bad hour does not end the sweep: the next one is tried
            catch (Exception failed)
#pragma warning restore CA1031
            {
                Log.Failed(logger, failed);
                await Task.Delay(Every, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>One pass over every organisation.</summary>
    internal async Task PassAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        foreach (Guid organisation in await store.OrganisationsAsync(cancellation).ConfigureAwait(false))
        {
            using (TenantScope.Enter(organisation))
            {
                FieldSettings setting = FieldSettings.Parse((await settings.ReadAsync(FieldSettings.Name, cancellation).ConfigureAwait(false))?.Value);
                long gone = await store.ExpireAsync(organisation, now.AddDays(-setting.Days), cancellation).ConfigureAwait(false);

                if (gone > 0)
                {
                    Log.Expired(logger, gone, setting.Days);
                }
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 2629, Level = LogLevel.Information, Message = "Deleted {Positions} shared locations older than the {Days} days an organization keeps them.")]
        public static partial void Expired(ILogger logger, long positions, int days);

        [LoggerMessage(EventId = 2630, Level = LogLevel.Warning, Message = "Old shared locations could not be deleted; it is tried again in an hour.")]
        public static partial void Failed(ILogger logger, Exception failed);
    }
}
