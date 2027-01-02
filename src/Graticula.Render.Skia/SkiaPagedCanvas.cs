using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Graticula.Cartography;
using Graticula.Reports;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Graticula.Render.Skia;

/// <summary>Opens the documents reports are drawn on — ADR-404 §5.3.</summary>
public sealed class SkiaPagedCanvasFactory : IPagedCanvasFactory
{
    /// <inheritdoc/>
    public IPagedCanvas Pdf(double width, double height, string title, string language) => new SkiaPagedCanvas(width, height, title, language);

    /// <inheritdoc/>
    public IPagedCanvas Png(double width, double height, int page, double scale) => new SkiaPagedCanvas(width, height, page, scale);
}

/// <summary>
/// <see cref="IPagedCanvas"/> over Skia's own PDF writer, whose text is text: it can be searched, copied and read aloud. Or one page of the
/// same as a picture.
/// </summary>
/// <remarks>
/// <b>From the faces a map's labels are drawn with, Noto Sans first</b>: DejaVu, which a label is drawn from, is a wide face made for
/// screens. What a script needs beyond its letters is done as <see cref="LabelFaces"/> does it, by HarfBuzz; the order of a line that
/// holds both directions is <see cref="BidiLine"/>'s, because whole sentences are written here and not names.
/// </remarks>
internal sealed class SkiaPagedCanvas : IPagedCanvas
{
    private readonly float _width, _height;
    private readonly MemoryStream _bytes = new();
    private readonly SKDocument? _document;
    private readonly SKSurface? _surface;
    private readonly SKPictureRecorder? _nowhere;
    private readonly SKCanvas? _elsewhere;
    private readonly int _shown;
    private readonly Dictionary<LabelFace, SKFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string, double, bool), double> _measured = [];
    private SKCanvas? _canvas;
    private int _page;

    internal SkiaPagedCanvas(double width, double height, string title, string language)
    {
        (_width, _height) = ((float)width, (float)height);
        _document = SKDocument.CreatePdf(_bytes, new SKDocumentPdfMetadata
        {
            Title = title,
            Creator = "Graticula",
            Producer = "Graticula",
            Creation = DateTime.UtcNow,
            Modified = DateTime.UtcNow,
            RasterDpi = 200,
            EncodingQuality = 88,
        }) ?? throw new RenderException("A PDF could not be begun.");
        _ = language;
    }

    internal SkiaPagedCanvas(double width, double height, int page, double scale)
    {
        (_width, _height, _shown) = ((float)width, (float)height, page);
        _nowhere = new SKPictureRecorder();
        _elsewhere = _nowhere.BeginRecording(SKRect.Create(1, 1));

        if (page > 0)
        {
            _surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), SKColorType.Rgba8888, SKAlphaType.Premul))
                ?? throw new RenderException("A page could not be begun.");
            _surface.Canvas.Clear(SKColors.White);
            _surface.Canvas.Scale((float)scale);
        }
    }

    private SKCanvas On => _canvas ?? throw new InvalidOperationException("No page was begun.");

    public void NewPage()
    {
        if (_document is not null)
        {
            if (_page > 0)
            {
                _document.EndPage();
            }

            _canvas = _document.BeginPage(_width, _height);
        }
        else
        {
            _canvas = _page + 1 == _shown ? _surface!.Canvas : _elsewhere;
        }

        _page++;
    }

    private static SKPaint Paint(Rgba colour) => new() { Color = new SKColor(colour.R, colour.G, colour.B, colour.A), IsAntialias = true };

    public double Measure(string text, TextLook look)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        // The composer asks for the same words when it sets them and when it draws them.
        if (_measured.Count > 20_000)
        {
            _measured.Clear();
        }

        (string, double, bool) key = (text, look.Size, look.Bold);

        if (!_measured.TryGetValue(key, out double width))
        {
            _measured[key] = width = Lay(text, look, BidiLine.IsRightToLeft(text)).Sum(r => (double)r.Result.Width);
        }

        return width;
    }

    public void Write(string text, TextLook look, double x, double baseline, bool rightToLeft)
    {
        using SKPaint paint = Paint(look.Colour);
        float at = (float)x;

        foreach ((SKFont font, SKShaper.Result result) in Lay(text, look, rightToLeft))
        {
            int count = result.Codepoints.Length;

            if (count > 0)
            {
                using SKTextBlobBuilder builder = new();
                SKPositionedRunBuffer buffer = builder.AllocatePositionedRun(font, count);
                Span<ushort> glyphs = buffer.Glyphs;
                Span<SKPoint> positions = buffer.Positions;

                for (int i = 0; i < count; i++)
                {
                    glyphs[i] = (ushort)result.Codepoints[i];
                    positions[i] = result.Points[i];
                }

                using SKTextBlob? blob = builder.Build();

                if (blob is not null)
                {
                    On.DrawText(blob, at, (float)baseline, paint);
                }
            }

            at += result.Width;
        }
    }

    private List<(SKFont Font, SKShaper.Result Result)> Lay(string text, TextLook look, bool rightToLeft)
    {
        // Marks that only say a direction have no glyph, and a face without them would draw a box.
        string plain = string.Concat(text.Where(c => c is not ((>= '\u2066' and <= '\u2069') or '\u200e' or '\u200f' or (>= '\u202a' and <= '\u202e'))));
        List<(SKFont, SKShaper.Result)> laid = [];

        foreach (BidiRun part in BidiLine.Order(plain, rightToLeft))
        {
            List<LabelFaces.Run> runs = Runs(part.Text);

            if (part.RightToLeft)
            {
                runs.Reverse();
            }

            foreach (LabelFaces.Run run in runs)
            {
                LabelFace? bolder = look.Bold && LabelFaces.Bolder(run.Face) is { } cut && run.Text.EnumerateRunes().All(c => cut.Has(c.Value)) ? cut : null;
                LabelFace face = bolder ?? run.Face;
                SKFont font = FontOf(face);
                font.Size = (float)look.Size;
                font.Embolden = look.Bold && bolder is null;
                laid.Add((font, face.Shape(run.Text, font, !part.RightToLeft, part.RightToLeft)));
            }
        }

        return laid;
    }

    private static readonly Lazy<LabelFace?> Plain = new(() => LabelFaces.Stack.FirstOrDefault(f => f.File == "NotoSans-Regular.ttf"));

    /// <summary>A label's runs, those of DejaVu drawn with Noto Sans where that has all of their letters.</summary>
    private static List<LabelFaces.Run> Runs(string text)
    {
        LabelFace first = LabelFaces.Stack.Count > 0 ? LabelFaces.Stack[0] : new LabelFace(SKTypeface.Default, "the system default", []);
        List<LabelFaces.Run> runs = LabelFaces.Segment(text, _ => first);

        return Plain.Value is not { } plain ? runs
            : [.. runs.Select(r => ReferenceEquals(r.Face, first) && r.Text.EnumerateRunes().All(c => plain.Has(c.Value)) ? r with { Face = plain } : r)];
    }

    private SKFont FontOf(LabelFace face)
    {
        if (!_fonts.TryGetValue(face, out SKFont? font))
        {
            _fonts[face] = font = new SKFont(face.Typeface) { Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true };
        }

        return font;
    }

    public void Fill(double x, double y, double width, double height, Rgba colour)
    {
        using SKPaint paint = Paint(colour);
        On.DrawRect((float)x, (float)y, (float)width, (float)height, paint);
    }

    public void Stroke(ReadOnlySpan<(double X, double Y)> points, double width, Rgba colour)
    {
        if (points.Length < 2)
        {
            return;
        }

        using SKPaint paint = Paint(colour);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = (float)width;
        paint.StrokeJoin = SKStrokeJoin.Round;
        using SKPath path = new();
        path.MoveTo((float)points[0].X, (float)points[0].Y);

        foreach ((double x, double y) in points[1..])
        {
            path.LineTo((float)x, (float)y);
        }

        On.DrawPath(path, paint);
    }

    public void Slice(double x, double y, double radius, double from, double sweep, Rgba colour)
    {
        using SKPaint paint = Paint(colour);
        SKRect box = SKRect.Create((float)(x - radius), (float)(y - radius), (float)(2 * radius), (float)(2 * radius));

        if (sweep >= 359.99)
        {
            On.DrawOval(box, paint);
        }
        else
        {
            On.DrawArc(box, (float)from - 90, (float)sweep, true, paint);
        }
    }

    public void Picture(byte[] encoded, double x, double y, double width, double height)
    {
        using SKData data = SKData.CreateCopy(encoded);
        using SKImage? image = SKImage.FromEncodedData(data);

        if (image is not null)
        {
            using SKPaint paint = new() { IsAntialias = true };
            On.DrawImage(image, SKRect.Create((float)x, (float)y, (float)width, (float)height), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }
    }

    public byte[] Finish()
    {
        if (_document is not null)
        {
            if (_page > 0)
            {
                _document.EndPage();
            }

            _canvas = null;
            _document.Close();
            return _bytes.ToArray();
        }

        if (_surface is null)
        {
            return [];
        }

        using SKImage image = _surface.Snapshot();
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    public void Dispose()
    {
        foreach (SKFont font in _fonts.Values)
        {
            font.Dispose();
        }

        _document?.Dispose();
        _surface?.Dispose();
        _nowhere?.Dispose();
        _bytes.Dispose();
    }
}
