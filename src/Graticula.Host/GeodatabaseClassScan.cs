using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Asks, after the server has started and then once a day, how the geodatabase behind each registered layer keeps it now,
/// and brings the layer up to date with the answer — ADR-217 condition 3, ADR-389 §5.6.
/// </summary>
/// <remarks>
/// <para>
/// <b>A table's owner can version or archive it long after it was published here</b>, and from that moment a plain read of
/// it answers deleted and superseded rows as current. How a layer is read is decided at its publish and kept with it, so
/// this asks the publish's own question again (<see cref="GeodatabaseSources.OfAsync"/>) and stores the new answer when it
/// differs: a layer that was right yesterday is right again without anybody republishing it.
/// </para>
/// <para>
/// <b>A layer that cannot be read rightly any more is said, not unpublished.</b> Taking somebody's layer down is a decision
/// this server has no business taking alone; the log line names the layer and what to do. One layer at a time, after the
/// start has settled, and a source that does not answer is passed over until tomorrow.
/// </para>
/// </remarks>
internal sealed partial class GeodatabaseClassScan(
    PostgresLayerCatalog layers, IAdminCatalog catalog, ServiceContexts contexts, Graticula.Tiles.ITileCache tiles,
    ILogger<GeodatabaseClassScan> logger)
    : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, stoppingToken).ConfigureAwait(false);

            while (true)
            {
                await ScanAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Every, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One pass over every registered layer.</summary>
    /// <param name="stoppingToken">Cancellation.</param>
    /// <returns>The task.</returns>
    internal async Task ScanAsync(CancellationToken stoppingToken)
    {
        try
        {
            (var all, _) = await layers.ListWhatCanBeReadAsync(stoppingToken).ConfigureAwait(false);
            int found = 0;

            foreach (PublishedLayer layer in all)
            {
                if (layer.Definition.IsHosted
                    || GeoParquetLocator.KindOf(layer.ConnectionString)
                        is not (DataSourceKinds.PostGis or DataSourceKinds.SqlServer or DataSourceKinds.Oracle))
                {
                    continue;
                }

                GeodatabaseClass? now;

                try
                {
                    now = await GeodatabaseSources.OfAsync(
                        layer.ConnectionString, layer.Definition.SchemaName, layer.Definition.TableName,
                        layer.Definition.GeometryColumn, stoppingToken)
                        .ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    continue;
                }

                if (now is null)
                {
                    continue;
                }

                if (now.Refusal is { } why)
                {
                    found++;
                    LogServedWrongly(logger, layer.ServiceName, layer.Definition.Name, why);
                }
                else if (layer.Definition.Geodatabase is { } kept && now is { Reading: null, Column: null })
                {
                    // Neither the table's columns nor the registry says anything any more: a grant withdrawn looks the same
                    // as a class unregistered, and guessing the second would serve every past row if it is the first.
                    LogNoLongerTold(logger, layer.ServiceName, layer.Definition.Name, GeodatabaseClasses.Says(kept));
                }
                else if (now.Reading != layer.Definition.Geodatabase)
                {
                    await catalog.SetGeodatabaseAsync(layer.Id, now.Reading, stoppingToken).ConfigureAwait(false);
                    contexts.Forget(layer.Id);
                    tiles.Purge(layer.Id);
                    LogReadDifferently(
                        logger, layer.ServiceName, layer.Definition.Name,
                        now.Reading is { } reading ? GeodatabaseClasses.Says(reading) : "a plain table");
                }
            }

            if (found > 0)
            {
                LogFound(logger, found);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            LogScanFailed(logger, e);
        }
    }

    [LoggerMessage(EventId = 2359, Level = LogLevel.Warning,
        Message = "Layer '{Layer}' of '{Service}' is a class of a geodatabase this server cannot read rightly any more, and is "
            + "served wrongly: {Why}")]
    private static partial void LogServedWrongly(ILogger logger, string service, string layer, string why);

    [LoggerMessage(EventId = 2360, Level = LogLevel.Warning,
        Message = "{Count} registered layer(s) are geodatabase classes that cannot be read rightly; each is named above (ADR-389).")]
    private static partial void LogFound(ILogger logger, int count);

    [LoggerMessage(EventId = 2390, Level = LogLevel.Warning,
        Message = "The database no longer says that layer '{Layer}' of '{Service}' is a class of a geodatabase, and it goes on being "
            + "read as one: {Reads}. If its table is a plain table now, publish it again.")]
    private static partial void LogNoLongerTold(ILogger logger, string service, string layer, string reads);

    [LoggerMessage(EventId = 2389, Level = LogLevel.Information,
        Message = "The geodatabase of layer '{Layer}' of '{Service}' keeps it differently now, and it is read accordingly: {Reads}.")]
    private static partial void LogReadDifferently(ILogger logger, string service, string layer, string reads);

    [LoggerMessage(EventId = 2361, Level = LogLevel.Warning,
        Message = "The scan for registered layers that are versioned or archived geodatabase classes did not finish.")]
    private static partial void LogScanFailed(ILogger logger, Exception exception);
}
