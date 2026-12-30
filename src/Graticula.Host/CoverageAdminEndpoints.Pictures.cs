using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Raster.Tiff;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Image services an analysis task makes or changes out of several images — ADR-376 §5.8: a multidimensional result's
/// slices, a collection made from other services' images, and the tasks that write over the service they are given.
/// </summary>
/// <remarks>
/// <b>The upload door's checks, in its order</b>: every image opened in the import reader's process, measured against the
/// others from its header, put on their grid when it can be, given overviews, and joined by one virtual raster. New files
/// are written beside the old and the catalogue is pointed at them last, so a run that fails leaves the service as it was.
/// </remarks>
internal static partial class CoverageAdminEndpoints
{
    /// <summary>One image of several: the server's own file for it, and what its catalog says of it.</summary>
    internal sealed record Picture(
        string Path, string Name, DateTimeOffset? Acquired = null, string? Variable = null,
        IReadOnlyDictionary<string, double>? Dimensions = null, int? ZOrder = null);

    /// <summary>A change made to an image service, that can be taken back until it is finished.</summary>
    /// <param name="Coverage">The service as it is now.</param>
    /// <param name="Undo">Points the service at what it had and removes what was written.</param>
    /// <param name="Finish">Removes the files it no longer uses.</param>
    internal sealed record PictureChange(PublishedCoverage Coverage, Func<Task> Undo, Action Finish);

    /// <summary>
    /// Images admitted and joined: the file that serves them, every image's file in order, and what was written. The sent
    /// files are this method's from the call on: joined, or removed.
    /// </summary>
    private static async Task<(string? Served, CoverageInfo? Info, List<string> Files, List<string> Written, string? Refusal)> JoinAsync(
        IServiceProvider services, string directory, IReadOnlyList<string> existing, IReadOnlyList<Picture> sent, CancellationToken cancellation)
    {
        ICoverageReaderFactory readers = services.GetRequiredService<ICoverageReaderFactory>();
        List<string> files = [.. existing, .. sent.Select(p => p.Path)];
        List<string> written = [.. sent.Select(p => p.Path)];
        CoverageInfo[] infos = new CoverageInfo[files.Count];
        bool joined = false;

        try
        {
            if (sent.Count == 0 || files.Count > MaximumMosaicImages)
            {
                return (null, null, files, written, sent.Count == 0
                    ? "There is no image to keep."
                    : $"An image service holds at most {MaximumMosaicImages} images; this would be {files.Count:N0}.");
            }

            for (int i = 0; i < existing.Count; i++)
            {
                using ICoverageReader reader = await readers.OpenAsync(existing[i], cancellation).ConfigureAwait(false);
                infos[i] = reader.Info;
            }

            // Each opened apart and read here, a few at once: a result of hundreds of slices opens hundreds of files.
            string? refused = null;
            ParallelOptions few = new() { MaxDegreeOfParallelism = 4, CancellationToken = cancellation };
            await Parallel.ForAsync(existing.Count, files.Count, few, async (i, token) =>
            {
                (CoverageInfo? info, string? why) = await AdmitAsync(services, readers, files[i], sent[i - existing.Count].Name, token).ConfigureAwait(false);

                if (info is not null && (long)info.Width * info.Height > RasterAnalysisEndpoints.CellLimit)
                {
                    why = $"{sent[i - existing.Count].Name} has {(long)info.Width * info.Height:N0} cells; an image is kept with at most "
                        + $"{RasterAnalysisEndpoints.CellLimit:N0}.";
                }

                if (why is not null)
                {
                    Interlocked.CompareExchange(ref refused, why, null);
                }
                else
                {
                    infos[i] = info!;
                }
            }).ConfigureAwait(false);

            if (refused is not null)
            {
                return (null, null, files, written, refused);
            }

            if (files.Count > 1)
            {
                List<CoverageInfo> measured = [.. infos];
                (string? misfit, _) = await ConformAsync(
                    new DefaultHttpContext { RequestServices = services }, files, measured,
                    existing.Count > 0 ? 0 : VrtMosaicReader.ReferenceOf(measured),
                    i => i < existing.Count ? $"image {i + 1}" : sent[i - existing.Count].Name,
                    directory, readers, cancellation, existing.Count).ConfigureAwait(false);

                // One put on the others' grid was written again, and the one it stood for removed.
                written = [.. files.Skip(existing.Count)];

                if (misfit is not null)
                {
                    return (null, null, files, written, misfit);
                }

                infos = [.. measured];
            }

            await Parallel.ForAsync(existing.Count, files.Count, few, async (i, token) =>
                infos[i] = await WithOverviewsAsync(services, readers, files[i], infos[i], token).ConfigureAwait(false)).ConfigureAwait(false);

            if (files.Count == 1)
            {
                joined = true;
                return (files[0], infos[0], files, written, null);
            }

            string served = Path.Combine(directory, $"{Guid.NewGuid():N}.vrt");
            written.Add(served);

            try
            {
                VrtMosaicReader.Write(served, files);
            }
            catch (InvalidDataException why)
            {
                return (null, null, files, written, $"The images cannot be one image service: {why.Message.TrimEnd('.')}.");
            }

            using ICoverageReader whole = await readers.OpenAsync(served, cancellation).ConfigureAwait(false);
            joined = true;
            return (served, whole.Info, files, written, null);
        }
        finally
        {
            if (!joined)
            {
                ForgetOnly(written);
            }
        }
    }

    /// <summary>Deletes these files and the overviews beside them, and nothing a virtual raster among them places.</summary>
    private static void ForgetOnly(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            try
            {
                File.Delete(path);
                File.Delete(TiffCoverageReader.PyramidPath(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Under the server's own name, named by no catalogue entry.
            }
        }
    }

    /// <summary>Publishes several images as one private image service of <paramref name="owner"/>'s.</summary>
    internal static async Task<(PublishedCoverage? Published, string? Refusal)> PublishPicturesAsync(
        IServiceProvider services, IReadOnlyList<Picture> pictures, string name, Guid owner, Guid job, string? ownerName, string? address,
        CancellationToken cancellation)
    {
        ICoverageCatalog coverages = services.GetRequiredService<ICoverageCatalog>();
        const string folder = "hosted";

        if (await RefusedAsync(services, coverages, pictures, name, cancellation).ConfigureAwait(false) is { } over)
        {
            ForgetOnly(pictures.Select(p => p.Path));
            return (null, over);
        }

        if (await coverages.FindAsync(folder, name, cancellation).ConfigureAwait(false) is not null)
        {
            ForgetOnly(pictures.Select(p => p.Path));
            return (null, $"There is already an image service '{Qualify(name, folder)}'. Choose another name.");
        }

        (string? served, CoverageInfo? info, List<string> files, List<string> written, string? refusal) = await JoinAsync(
            services, ToolOutputsDirectory(services.GetRequiredService<HostSettings>()), [], pictures, cancellation).ConfigureAwait(false);

        if (served is null)
        {
            return (null, refusal);
        }

        bool registered = false;

        try
        {
            PublishedCoverage published = await coverages.RegisterAsync(folder, name, served, info!, owner, cancellation).ConfigureAwait(false);

            try
            {
                await coverages.SetImagesAsync(
                    folder, name, [.. pictures.Select((p, i) => EntryOf(i + 1, files[i], p))], null, cancellation).ConfigureAwait(false);
                await AuditAsync(services, "coverage.analysis-output", published, owner, job, ownerName, address, files.Count, cancellation)
                    .ConfigureAwait(false);
            }
            catch
            {
                await coverages.RemoveAsync(folder, name, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            registered = true;
            return (await coverages.FindAsync(folder, name, cancellation).ConfigureAwait(false) ?? published, null);
        }
        finally
        {
            if (!registered)
            {
                ForgetOnly(written);
            }
        }
    }

    /// <summary>
    /// Puts images in place of all an uploaded image service has. An image that stands where one stood — the same variable
    /// at the same time and dimensions, or, where neither is said, the same place in the list — keeps its id and its name.
    /// </summary>
    internal static async Task<(PictureChange? Change, string? Refusal)> ReplacePicturesAsync(
        IServiceProvider services, PublishedCoverage coverage, IReadOnlyList<Picture> pictures, Guid owner, Guid job, string? ownerName,
        string? address, CancellationToken cancellation)
    {
        List<CatalogImage> before = await ImageServerEndpoints.CatalogAsync(
            coverage, services.GetRequiredService<ICoverageReaderFactory>(), cancellation).ConfigureAwait(false);
        int next = NextOf(coverage, before);
        Queue<CatalogImage> plain = new(before.Where(b => b.Variable is null).OrderBy(b => b.Position));
        Dictionary<string, CatalogImage> placed = before.Where(b => b.Variable is not null)
            .GroupBy(b => PlaceOf(b.Variable, b.Acquired, b.Dimensions)).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        List<(int Id, Picture Picture)> kept = [];

        foreach (Picture picture in pictures)
        {
            CatalogImage? stood = picture.Variable is null ? plain.TryDequeue(out CatalogImage? first) ? first : null
                : placed.Remove(PlaceOf(picture.Variable, picture.Acquired, picture.Dimensions), out CatalogImage? same) ? same : null;
            kept.Add(stood is null ? (next++, picture)
                : (stood.Id, picture with { Name = stood.Name, Acquired = stood.Acquired ?? picture.Acquired, ZOrder = stood.ZOrder }));
        }

        return await ChangeAsync(
            services, coverage, ToolOutputsDirectory(services.GetRequiredService<HostSettings>()), [], pictures,
            files => [.. kept.Select((k, i) => EntryOf(k.Id, files[i], k.Picture))], next, UploadedFilesOf(coverage.Path),
            owner, job, ownerName, address, cancellation).ConfigureAwait(false);
    }

    /// <summary>Adds images to an uploaded image service, after those it has.</summary>
    /// <param name="services">The server's services.</param>
    /// <param name="coverage">The service.</param>
    /// <param name="pictures">The images, their files in <see cref="DirectoryOf"/> the service.</param>
    /// <param name="owner">Who runs the task.</param>
    /// <param name="job">The run.</param>
    /// <param name="ownerName">Their name.</param>
    /// <param name="address">Where they submitted it from.</param>
    /// <param name="cancellation">Cancellation.</param>
    internal static async Task<(PictureChange? Change, string? Refusal)> AddPicturesAsync(
        IServiceProvider services, PublishedCoverage coverage, IReadOnlyList<Picture> pictures, Guid owner, Guid job, string? ownerName,
        string? address, CancellationToken cancellation)
    {
        List<CatalogImage> before = await ImageServerEndpoints.CatalogAsync(
            coverage, services.GetRequiredService<ICoverageReaderFactory>(), cancellation).ConfigureAwait(false);
        List<string> existing = Files(coverage);
        int next = NextOf(coverage, before);

        return await ChangeAsync(
            services, coverage, DirectoryOf(coverage), existing, pictures,
            files =>
            [
                .. ImageServerEndpoints.Entries(coverage, before, existing),
                .. pictures.Select((p, i) => EntryOf(next + i, files[existing.Count + i], p)),
            ],
            next + pictures.Count,
            VrtMosaicReader.IsMosaic(coverage.Path) ? [coverage.Path] : [],
            owner, job, ownerName, address, cancellation).ConfigureAwait(false);
    }

    /// <summary>Where an uploaded service's files are: a virtual raster lies beside the images it places.</summary>
    internal static string DirectoryOf(PublishedCoverage coverage) => Path.GetDirectoryName(Path.GetFullPath(coverage.Path))!;

    private static async Task<(PictureChange? Change, string? Refusal)> ChangeAsync(
        IServiceProvider services, PublishedCoverage coverage, string directory, IReadOnlyList<string> existing, IReadOnlyList<Picture> pictures,
        Func<List<string>, List<CoverageImageEntry>> entries, int next, List<string> unused,
        Guid owner, Guid job, string? ownerName, string? address, CancellationToken cancellation)
    {
        ICoverageCatalog coverages = services.GetRequiredService<ICoverageCatalog>();

        if (await RefusedAsync(services, coverages, pictures, coverage.ServiceName, cancellation).ConfigureAwait(false) is { } over)
        {
            ForgetOnly(pictures.Select(p => p.Path));
            return (null, over);
        }

        (string? served, CoverageInfo? info, List<string> files, List<string> written, string? refusal) =
            await JoinAsync(services, directory, existing, pictures, cancellation).ConfigureAwait(false);

        if (served is null)
        {
            return (null, refusal);
        }

        async Task UndoAsync()
        {
            await coverages.ReplaceImageAsync(coverage.Folder, coverage.ServiceName, coverage.Path, coverage.Info, CancellationToken.None).ConfigureAwait(false);
            await coverages.SetImagesAsync(coverage.Folder, coverage.ServiceName, coverage.Images ?? [], coverage.NextImageId, CancellationToken.None)
                .ConfigureAwait(false);
            await coverages.SetClassesAsync(coverage.Folder, coverage.ServiceName, coverage.Classes, CancellationToken.None).ConfigureAwait(false);
            ForgetOnly(written);
        }

        try
        {
            await coverages.ReplaceImageAsync(coverage.Folder, coverage.ServiceName, served, info!, cancellation).ConfigureAwait(false);
            await coverages.SetImagesAsync(coverage.Folder, coverage.ServiceName, entries(files), next, cancellation).ConfigureAwait(false);
            await AuditAsync(services, "coverage.analysis-change", coverage, owner, job, ownerName, address, files.Count, cancellation).ConfigureAwait(false);
        }
        catch
        {
            await UndoAsync().ConfigureAwait(false);
            throw;
        }

        return (new PictureChange(
            await coverages.FindAsync(coverage.Folder, coverage.ServiceName, cancellation).ConfigureAwait(false) ?? coverage,
            UndoAsync, () => ForgetOnly(unused)), null);
    }

    /// <summary>The images' records written again as given: names, dates, variables, dimensions and order.</summary>
    internal static async Task SetPicturesAsync(
        IServiceProvider services, PublishedCoverage coverage, IReadOnlyList<CatalogImage> images, Guid owner, Guid job, string? ownerName, string? address,
        CancellationToken cancellation)
    {
        await services.GetRequiredService<ICoverageCatalog>().SetImagesAsync(
            coverage.Folder, coverage.ServiceName, ImageServerEndpoints.Entries(coverage, images, Files(coverage)),
            NextOf(coverage, [.. images]), cancellation).ConfigureAwait(false);
        await AuditAsync(services, "coverage.analysis-change", coverage, owner, job, ownerName, address, images.Count, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The images of a service copied into <paramref name="directory"/> under names of the server's own, with what its
    /// catalog says of each; or why they cannot be. Copies already made are removed when a later one fails.
    /// </summary>
    internal static async Task<(List<Picture> Pictures, string? Refusal)> CopyPicturesAsync(
        IServiceProvider services, PublishedCoverage coverage, string directory, IReadOnlySet<int>? only, CancellationToken cancellation)
    {
        List<string> files = Files(coverage);
        List<Picture> copies = [];
        bool copied = false;

        try
        {
            Directory.CreateDirectory(directory);

            foreach (CatalogImage image in (await ImageServerEndpoints.CatalogAsync(
                coverage, services.GetRequiredService<ICoverageReaderFactory>(), cancellation).ConfigureAwait(false))
                .Where(i => only?.Contains(i.Id) != false).OrderBy(i => i.Position))
            {
                string from = files[image.Position];

                if (!File.Exists(from))
                {
                    return ([], $"'{coverage.QualifiedName}' reads its images from somewhere else than this server's disk, so they are not copied.");
                }

                string to = Path.Combine(directory, $"{Guid.NewGuid():N}.tif");
                copies.Add(new Picture(to, image.Name, image.Acquired, image.Variable, image.Dimensions, image.ZOrder));
                await using FileStream source = File.OpenRead(from);
                await using FileStream target = new(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                await source.CopyToAsync(target, cancellation).ConfigureAwait(false);
            }

            copied = true;
            return (copies, null);
        }
        finally
        {
            if (!copied)
            {
                ForgetOnly(copies.Select(c => c.Path));
            }
        }
    }

    /// <summary>Overviews built for the images that have none; how many were, and the service as it is then.</summary>
    internal static async Task<int> BuildOverviewsAsync(IServiceProvider services, PublishedCoverage coverage, CancellationToken cancellation)
    {
        ICoverageReaderFactory readers = services.GetRequiredService<ICoverageReaderFactory>();
        int built = 0;

        foreach (string file in Files(coverage))
        {
            CoverageInfo info;

            using (ICoverageReader reader = await readers.OpenAsync(file, cancellation).ConfigureAwait(false))
            {
                info = reader.Info;
            }

            built += info.Overviews.Count == 0
                && (await WithOverviewsAsync(services, readers, file, info, cancellation).ConfigureAwait(false)).Overviews.Count > 0 ? 1 : 0;
        }

        if (built > 0)
        {
            using ICoverageReader whole = await readers.OpenAsync(coverage.Path, cancellation).ConfigureAwait(false);
            await services.GetRequiredService<ICoverageCatalog>()
                .ReplaceImageAsync(coverage.Folder, coverage.ServiceName, coverage.Path, whole.Info, cancellation).ConfigureAwait(false);
        }

        return built;
    }

    /// <summary>Withdraws a service a run published, its files with it.</summary>
    internal static Task WithdrawPicturesAsync(IServiceProvider services, PublishedCoverage published) => WithdrawProducedAsync(services, published);

    private static CoverageImageEntry EntryOf(int id, string file, Picture picture) =>
        new(id, Path.GetFileName(file), picture.Name, picture.Acquired, picture.Variable, picture.Dimensions, picture.ZOrder);

    private static string PlaceOf(string? variable, DateTimeOffset? acquired, IReadOnlyDictionary<string, double>? dimensions) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"{variable}|{acquired?.ToUnixTimeMilliseconds()}|{string.Join(";", (dimensions ?? new Dictionary<string, double>())
            .OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{d.Key}={d.Value:R}")))}");

    /// <summary>Why these images may not be kept: too large for an image service, or past the organisation's limit.</summary>
    private static async Task<string?> RefusedAsync(
        IServiceProvider services, ICoverageCatalog coverages, IReadOnlyList<Picture> pictures, string named, CancellationToken cancellation)
    {
        long size = pictures.Sum(p => new FileInfo(p.Path).Length);
        return size > MaximumUploadBytes
            ? $"{named} would be {size / (1024 * 1024):N0} MB; an image service is made from at most {MaximumUploadBytes / (1024 * 1024 * 1024)} GB."
            : await OverQuotaAsync(services, coverages, services.GetRequiredService<HostSettings>(), named, size, cancellation).ConfigureAwait(false);
    }

    private static Task AuditAsync(
        IServiceProvider services, string action, PublishedCoverage coverage, Guid owner, Guid job, string? ownerName, string? address, int images,
        CancellationToken cancellation) =>
        services.GetRequiredService<IAuditLog>().RecordAsync(
            new AuditEvent(
                owner, ownerName ?? $"job {job:N}", address, action, coverage.QualifiedName,
                System.Text.Json.JsonSerializer.Serialize(new { job, images }), true),
            cancellation);
}
