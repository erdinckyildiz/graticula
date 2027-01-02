using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Streams;

/// <summary>What became of a batch.</summary>
/// <param name="Sent">The observations its subscribers were sent.</param>
/// <param name="Dropped">Those the stream's condition left out.</param>
/// <param name="Repeated">Those its feed had already sent.</param>
/// <param name="Alerts">The alerts raised.</param>
internal sealed record StreamSent(int Sent, int Dropped, int Repeated, int Alerts);

/// <summary>
/// An observation's way from the door to the subscribers — ADR-381 §5.3: the stream's rules, then delivery, the latest layer, the
/// history and the alerts. A POST and a feed go the same way.
/// </summary>
internal sealed partial class StreamPipeline(
    StreamRulesStore store, StreamLayers layers, StreamHub hub, StreamLatestWriter writer, IProjector projector, TimeProvider clock, ILogger<StreamPipeline> log)
{
    /// <summary>The largest observation that can still be sent when values were computed for it: one site announcement's room.</summary>
    private const int MaximumComputedBytes = SiteAnnouncements.MaximumStreamDetailBytes - StreamHub.ReplayHeadroom - 40;

    /// <summary>Takes a batch in.</summary>
    /// <param name="services">The services.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="definition">Its definition.</param>
    /// <param name="accepted">The observations, numbered and in the stream's reference.</param>
    /// <param name="editor">Who sent them.</param>
    /// <param name="admitted">Whether the site's other nodes are to be told of a POST that was admitted here (D-517).</param>
    /// <param name="fed">Whether the stream's own feed sent them.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What became of them.</returns>
    public async Task<StreamSent> SendAsync(
        IServiceProvider services, Document stream, StreamDefinition definition, IReadOnlyList<StreamFeature> accepted, string editor, bool admitted, bool fed,
        CancellationToken cancellation)
    {
        Guid id = Guid.Parse(stream.Id);

        if (await store.FindAsync(id, cancellation).ConfigureAwait(false) is not { Rules.Empty: false } row)
        {
            await hub.PublishAsync(stream.Id, definition, accepted, cancellation, admitted).ConfigureAwait(false);
            await writer.WriteAsync(services, editor, stream, definition, accepted, cancellation).ConfigureAwait(false);
            return new StreamSent(accepted.Count, 0, 0, 0);
        }

        StreamRules rules = row.Rules;
        IReadOnlyList<StreamArrival> arrivals = await ArrivalsAsync(definition, rules, accepted, cancellation).ConfigureAwait(false);
        (IStreamPlaces places, IReadOnlyList<string> problems) = await layers.PlacesAsync(
            services, stream, definition, [.. (rules.Tags ?? []).Select(t => t.Layer), .. (rules.Alerts ?? []).Where(a => a.Areal).Select(a => a.Area!)], cancellation)
            .ConfigureAwait(false);
        DateTimeOffset now = clock.GetUtcNow();
        StreamOutcome outcome;

        if (rules.Remembers)
        {
            await using StreamRulesStore.Turn turn = await store.TurnAsync(id, cancellation).ConfigureAwait(false);
            Dictionary<string, StreamTrack> tracks = await turn.TracksAsync(
                [.. arrivals.Select(a => StreamEngine.TrackOf(a.Feature, definition)).Distinct(StringComparer.Ordinal)], cancellation).ConfigureAwait(false);
            outcome = StreamEngine.Run(rules, definition, arrivals, places, tracks, now, fed);
            await turn.WriteAsync(tracks.Where(t => outcome.Changed.Contains(t.Key)), now, cancellation).ConfigureAwait(false);
            await turn.RaiseAsync(outcome.Raised, cancellation).ConfigureAwait(false);
            await turn.CommitAsync(cancellation).ConfigureAwait(false);
        }
        else
        {
            outcome = StreamEngine.Run(rules, definition, arrivals, places, new Dictionary<string, StreamTrack>(StringComparer.Ordinal), now, fed);
        }

        List<StreamFeature> kept = [.. outcome.Kept.Where(f => StreamObservations.ToEsriJson(f, definition.Wkid).Length <= MaximumComputedBytes)];

        if (kept.Count < outcome.Kept.Count)
        {
            problems = [.. problems, "Some observations were too large to send once their values were computed."];
        }

        // Told even when nothing is left to send: the POST was admitted, and the other nodes count it.
        await hub.PublishAsync(stream.Id, definition, kept, cancellation, admitted).ConfigureAwait(false);
        await writer.WriteAsync(services, editor, stream, definition, kept, cancellation).ConfigureAwait(false);

        if (rules.History is not null || outcome.Raised.Any(r => r.Rule.Layer is not null))
        {
            problems = [.. problems, .. await KeepAsync(services, stream, definition, rules, kept, outcome.Raised, now, cancellation).ConfigureAwait(false)];
        }

        await TellAsync(services, id, outcome.Raised, cancellation).ConfigureAwait(false);
        await NoteAsync(row, problems, cancellation).ConfigureAwait(false);
        return new StreamSent(kept.Count, outcome.Dropped, outcome.Repeated, outcome.Raised.Count);
    }

    /// <summary>Raises what is said of tracks that have not been heard of for a while.</summary>
    /// <param name="services">The services.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="definition">Its definition.</param>
    /// <param name="row">Its rules.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task SilentAsync(IServiceProvider services, Document stream, StreamDefinition definition, StreamRulesRow row, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        List<StreamRaised> all = [];

        foreach (StreamAlertRule rule in (row.Rules.Alerts ?? []).Where(a => a.When == "silent"))
        {
            await using StreamRulesStore.Turn turn = await store.TurnAsync(row.Stream, cancellation).ConfigureAwait(false);
            Dictionary<string, StreamTrack> silent = await turn.SilentAsync(rule.Name, now.AddMinutes(-rule.Minutes), 1000, cancellation).ConfigureAwait(false);
            List<StreamRaised> raised = [];

            foreach ((string name, StreamTrack track) in silent)
            {
                StreamLatch latch = track.Alerts.TryGetValue(rule.Name, out StreamLatch? held) ? held : new StreamLatch();
                bool quiet = rule.QuietMinutes > 0 && latch.Said is { } last && now.ToUnixTimeMilliseconds() - last < rule.QuietMinutes * 60_000;
                latch.On = true;
                track.Alerts[rule.Name] = latch;

                if (!quiet)
                {
                    latch.Said = now.ToUnixTimeMilliseconds();
                    raised.Add(new StreamRaised(rule, name, null, track.At, await LastAsync(definition, name, track, cancellation).ConfigureAwait(false)));
                }
            }

            if (silent.Count > 0)
            {
                await turn.WriteAsync(silent, null, cancellation).ConfigureAwait(false);
                await turn.RaiseAsync(raised, cancellation).ConfigureAwait(false);
                await turn.CommitAsync(cancellation).ConfigureAwait(false);
                all.AddRange(raised);
            }
        }

        await TellAsync(services, row.Stream, all, cancellation).ConfigureAwait(false);

        if (all.Exists(r => r.Rule.Layer is not null))
        {
            await NoteAsync(row, await KeepAsync(services, stream, definition, row.Rules with { History = null }, [], all, now, cancellation).ConfigureAwait(false), cancellation)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Tells whoever follows the stream, once for each alert and with the last track that raised it — ADR-400 §5.3.</summary>
    private static async Task TellAsync(IServiceProvider services, Guid stream, IReadOnlyList<StreamRaised> raised, CancellationToken cancellation)
    {
        if (raised.Count > 0 && services.GetService<Notifications.Notifier>() is { } notifier)
        {
            foreach (IGrouping<string, StreamRaised> alert in raised.GroupBy(r => r.Rule.Name, StringComparer.OrdinalIgnoreCase))
            {
                await notifier.AlertAsync(stream, alert.Key, alert.Last().Track, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Where a track was last heard, as an observation with its name and its time; null for one that was never placed.</summary>
    private async Task<StreamArrival?> LastAsync(StreamDefinition definition, string name, StreamTrack track, CancellationToken cancellation)
    {
        if (track is not { Lon: { } lon, Lat: { } lat })
        {
            return null;
        }

        IReadOnlyList<Geometry> shape = [new Point(lon, lat)];

        if (definition.Wkid != 4326)
        {
            (shape, _) = await projector.ProjectAsync(shape, 4326, definition.Wkid, cancellation).ConfigureAwait(false);
        }

        Dictionary<string, object?> values = new(StringComparer.Ordinal) { [definition.TrackIdField] = name };

        if (definition.StartTimeField is { } time)
        {
            values[time] = track.At;
        }

        return new StreamArrival(new StreamFeature(0, shape[0], values), lon, lat);
    }

    private async Task<IReadOnlyList<StreamArrival>> ArrivalsAsync(
        StreamDefinition definition, StreamRules rules, IReadOnlyList<StreamFeature> accepted, CancellationToken cancellation)
    {
        if (!rules.Remembers || definition.GeometryType != "esriGeometryPoint")
        {
            return [.. accepted.Select(f => new StreamArrival(f, null, null))];
        }

        IReadOnlyList<Geometry> shapes = [.. accepted.Select(f => f.Geometry)];

        if (definition.Wkid != 4326)
        {
            (shapes, _) = await projector.ProjectAsync(shapes, definition.Wkid, 4326, cancellation).ConfigureAwait(false);
        }

        return [.. accepted.Select((f, i) => new StreamArrival(f, shapes[i].Envelope.MinX, shapes[i].Envelope.MinY))];
    }

    private async Task<List<string>> KeepAsync(
        IServiceProvider services, Document stream, StreamDefinition definition, StreamRules rules, IReadOnlyList<StreamFeature> kept, IReadOnlyList<StreamRaised> raised,
        DateTimeOffset now, CancellationToken cancellation)
    {
        if (await StreamLayers.OwnerAsync(services, stream, cancellation).ConfigureAwait(false) is not { } owner)
        {
            return ["The stream's owner is disabled or gone, so nothing is written to a layer for it."];
        }

        List<string> problems = [];

        if (rules.History is { } history
            && await writer.AppendAsync(services, owner, stream, history.Layer, definition.Wkid, kept, cancellation).ConfigureAwait(false) is { } unkept)
        {
            problems.Add(unkept);
        }

        foreach (IGrouping<StreamLatest, StreamRaised> group in raised.Where(r => r is { Rule.Layer: not null, Arrival: not null }).GroupBy(r => r.Rule.Layer!))
        {
            if (await writer.AppendAsync(services, owner, stream, group.Key, definition.Wkid, [.. group.Select(r => StreamAlerts.Row(r, now))], cancellation)
                .ConfigureAwait(false) is { } unwritten)
            {
                problems.Add(unwritten);
            }
        }

        return problems;
    }

    /// <summary>Records what is wrong when that changed, for the owner to read on the stream's page.</summary>
    private async Task NoteAsync(StreamRulesRow row, IReadOnlyList<string> problems, CancellationToken cancellation)
    {
        string said = string.Join(" ", problems.Distinct());

        if (said == (row.Feed["problem"]?.GetValue<string>() ?? string.Empty))
        {
            return;
        }

        if (said.Length > 0)
        {
            Wrong(log, row.Stream, said);
        }

        await store.NoteAsync(row.Stream, row.Version, new JsonObject { ["problem"] = said }, cancellation).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 2940, Level = LogLevel.Warning, Message = "Stream {Stream}'s rules could not all be applied: {Problem}")]
    private static partial void Wrong(ILogger logger, Guid stream, string problem);
}
