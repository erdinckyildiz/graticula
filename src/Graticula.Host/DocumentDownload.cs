using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Graticula.Host;

/// <summary>
/// How a document's bytes leave this server, for Studio and for the portal alike — ADR-188 §5.4.
/// </summary>
/// <remarks>
/// <para>
/// <b>Always a download, never a page.</b> A document is bytes somebody else chose, served from this server's own
/// origin to everybody it is shared with; rendered here, an HTML file that slipped past recognition would run as this
/// site. So the four headers are written on every answer, whatever the kind: <c>attachment</c>, the media type this
/// server decided rather than the one the uploader sent, <c>nosniff</c> so a browser does not decide differently, and
/// a sandbox so that even a browser that renders it anyway runs nothing.
/// </para>
/// <para>
/// <b>One method, because two callers.</b> The headers are the security of this feature, and a second copy of them on
/// the portal face is how one face would come to lack one.
/// </para>
/// </remarks>
internal static class DocumentDownload
{
    /// <summary>Writes a document's bytes as a download.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>A task.</returns>
    public static async Task WriteAsync(
        HttpContext context, Document document, byte[] content, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(content);

        HttpResponse response = context.Response;

        ContentDispositionHeaderValue disposition = new("attachment");
        disposition.SetHttpFileName(document.FileName);

        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = document.Kind.MediaType;
        response.ContentLength = content.Length;
        response.Headers.ContentDisposition = disposition.ToString();
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";

        // The item's sharing decides who may read it, and it can change; a shared cache must not keep it.
        response.Headers.CacheControl = "private, no-cache";

        await response.Body.WriteAsync(content, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// A scene layer package kept as a file (ADR-274), streamed from the server directories rather than read into memory;
    /// false when its file is missing, and nothing has been written.
    /// </summary>
    public static async Task<bool> WriteFileAsync(HttpContext context, Document document, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);

        if (context.RequestServices.GetService(typeof(ScenePackageFiles)) is not ScenePackageFiles files
            || files.PathOf(document.ContentFile) is not { } path || !System.IO.File.Exists(path))
        {
            return false;
        }

        HttpResponse response = context.Response;
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        response.Headers.CacheControl = "private, no-cache";

        // Ranges, because a file of gigabytes is the one whose download is broken off and gone on with.
        cancellation.ThrowIfCancellationRequested();
        await Results.File(path, document.Kind.MediaType, document.FileName, enableRangeProcessing: true).ExecuteAsync(context).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The download of a document kept as a file, as an <see cref="IResult"/>; <paramref name="missing"/> answers when the
    /// file is not there.
    /// </summary>
    /// <remarks>
    /// Its <c>content</c> column is empty by a constraint, so a handler that answers with that column sends a file of no
    /// bytes and says 200. The portal's <c>data</c> did, for every package above the document limit, until 2026-12-31.
    /// </remarks>
    public static IResult FileResult(Document document, IResult missing) => new FileDownload(document, missing);

    private sealed class FileDownload(Document document, IResult missing) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            if (!await WriteFileAsync(httpContext, document, httpContext.RequestAborted).ConfigureAwait(false))
            {
                await missing.ExecuteAsync(httpContext).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The same download as an <see cref="IResult"/>, for a handler that answers with one.</summary>
    /// <param name="document">The document.</param>
    /// <param name="content">Its bytes.</param>
    /// <returns>The result.</returns>
    public static IResult Result(Document document, byte[] content) => new Download(document, content);

    private sealed class Download(Document document, byte[] content) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            WriteAsync(httpContext, document, content, httpContext.RequestAborted);
    }
}
