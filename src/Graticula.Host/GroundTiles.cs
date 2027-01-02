using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Cartography;
using Graticula.Geometries;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// OpenStreetMap's own tiles under a map this server draws for a report — ADR-404 §5.3. From one address that is written here and is nobody's
/// to choose, as OpenStreetMap asks of whoever uses its tiles: named, kept for a week, two at a time, the few a picture needs, and credited.
/// </summary>
/// <remarks>
/// A server that reaches no other draws the map without a ground, waits for it once, and does not try again for ten minutes.
/// </remarks>
internal sealed partial class GroundTiles(TimeProvider clock, ILogger<GroundTiles> log) : IDisposable
{
    /// <summary>What a web map calls a layer of these.</summary>
    public const string Kind = "OpenStreetMap";

    private const string Credit = "© OpenStreetMap contributors";
    private const double Half = 20037508.342789244;
    private const int Side = 256, Deepest = 19, MostKept = 400, MostBytes = 200 * 1024, MostForOne = 80;
    private static readonly TimeSpan Kept = TimeSpan.FromDays(7), Patience = TimeSpan.FromSeconds(20), Rest = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(int Z, int X, int Y), (MarkerPicture Picture, DateTimeOffset At)> _tiles = new();
    private readonly SemaphoreSlim _two = new(2, 2);
    private readonly HttpClient _http = Client();
    private DateTimeOffset _not;

    [LoggerMessage(EventId = 2638, Level = LogLevel.Information, Message = "OpenStreetMap's tiles could not be read, and maps in reports have no ground for ten minutes: {Reason}")]
    private partial void Away(string reason);

    private static HttpClient Client()
    {
        HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5), MaxConnectionsPerServer = 2, AutomaticDecompression = DecompressionMethods.None })
        {
            BaseAddress = new Uri("https://tile.openstreetmap.org/"), Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MostBytes,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Graticula-Report/1 (+https://graticula.com)");
        return http;
    }

    /// <summary>Draws the ground of a picture. <see cref="Sign"/> writes whose it is once the rest is drawn.</summary>
    /// <param name="canvas">What is drawn on.</param>
    /// <param name="transform">Where on it a place is.</param>
    /// <param name="srid">The map's reference: the tiles are in Web Mercator, and under no other.</param>
    /// <param name="cancellation">Ends it.</param>
    /// <returns>Why there is no ground, or null.</returns>
    public async Task<string?> DrawAsync(IMapCanvas canvas, PixelTransform transform, int srid, CancellationToken cancellation)
    {
        if (srid is not (3857 or 102100 or 900913))
        {
            return "The ground was not drawn: OpenStreetMap's tiles are in Web Mercator, and this map is not.";
        }

        if (clock.GetUtcNow() < _not)
        {
            return "The ground was not drawn: OpenStreetMap's tiles could not be read a while ago.";
        }

        Envelope extent = transform.Extent;
        double pixel = extent.Width / transform.Width;
        // The level whose tiles are drawn nearest to their own size, a little smaller rather than larger.
        int level = Math.Clamp((int)Math.Ceiling(Math.Log2(2 * Half / Side / pixel) - 0.35), 0, Deepest), many = 1 << level;
        double side = 2 * Half / many;
        int first = (int)Math.Floor((extent.MinX + Half) / side), last = (int)Math.Floor((extent.MaxX + Half) / side);
        int top = Math.Max(0, (int)Math.Floor((Half - extent.MaxY) / side)), bottom = Math.Min(many - 1, (int)Math.Floor((Half - extent.MinY) / side));
        (int X, int Y)[] places = [.. from y in Enumerable.Range(top, Math.Max(0, bottom - top + 1)) from x in Enumerable.Range(first, last - first + 1) select (x, y)];

        if (places.Length > MostForOne)
        {
            return "The ground was not drawn: the picture is too large for it.";
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);

        try
        {
            MarkerPicture?[] read = await Task.WhenAll(places.Select(p => ReadAsync(level, ((p.X % many) + many) % many, p.Y, limit.Token))).ConfigureAwait(false);
            double wide = side / pixel;

            for (int i = 0; i < places.Length; i++)
            {
                if (read[i] is { } picture)
                {
                    double x = (-Half + ((places[i].X + 0.5) * side) - extent.MinX) / pixel, y = (extent.MaxY - (Half - ((places[i].Y + 0.5) * side))) / pixel;
                    // A half pixel over its neighbours, or a line of white shows between them.
                    canvas.DrawPicture(x, y, new MapSymbol.Picture(picture, wide + 1, wide + 1, 0, 0, 0, 1));
                }
            }

            return null;
        }
        catch (Exception failed) when (failed is HttpRequestException or Graticula.Cartography.SymbologyException or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            _not = clock.GetUtcNow() + Rest;
            Away(failed is OperationCanceledException ? "they did not come in time." : failed.Message);
            return "The ground was not drawn: OpenStreetMap's tiles could not be read.";
        }
    }

    /// <summary>Writes whose ground it is in the corner.</summary>
    public static void Sign(IMapCanvas canvas, int width, int height, MapSymbol.Label look)
    {
        PixelBox box = canvas.MeasureLabel(Credit, look, 0, 0);
        canvas.DrawLabel(Credit, look, width - box.MaxX - 6, height - box.MaxY - 4);
    }

    private async Task<MarkerPicture?> ReadAsync(int z, int x, int y, CancellationToken cancellation)
    {
        (int, int, int) key = (z, x, y);

        if (_tiles.TryGetValue(key, out (MarkerPicture Picture, DateTimeOffset At) held) && held.At + Kept > clock.GetUtcNow())
        {
            return held.Picture;
        }

        await _two.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            using HttpResponseMessage answer = await _http.GetAsync(
                new Uri(string.Create(CultureInfo.InvariantCulture, $"{z}/{x}/{y}.png"), UriKind.Relative), cancellation).ConfigureAwait(false);
            answer.EnsureSuccessStatusCode();
            byte[] bytes = await answer.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);

            if (MarkerPicture.FromBytes(bytes, null, "a tile") is { PixelWidth: Side, PixelHeight: Side } picture)
            {
                if (_tiles.Count >= MostKept)
                {
                    foreach ((int, int, int) old in _tiles.OrderBy(t => t.Value.At).Take(MostKept / 4).Select(t => t.Key))
                    {
                        _tiles.TryRemove(old, out _);
                    }
                }

                _tiles[key] = (picture, clock.GetUtcNow());
                return picture;
            }

            return null;
        }
        finally
        {
            _two.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _two.Dispose();
    }
}
