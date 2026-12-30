using System;
using Graticula.Coverages;
using SkiaSharp;

namespace Graticula.Render.Skia;

/// <summary>Small pictures by Skia — ADR-374.</summary>
/// <remarks>
/// <b>The decoder gives a JPEG at an eighth to eight eighths of its size</b>, so a photograph of fifty megapixels is never held
/// whole for a picture of 240.
/// </remarks>
public sealed class SkiaPictureShrinker : IPictureShrinker
{
    /// <summary>The most pixels a picture is decoded at: a small file may claim a side of sixty thousand.</summary>
    private const long MostDecoded = 40_000_000;

    /// <inheritdoc/>
    public byte[]? Shrink(ReadOnlyMemory<byte> encoded, int most)
    {
        using SKData data = SKData.CreateCopy(encoded.Span);
        using SKCodec? codec = SKCodec.Create(data);

        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || most <= 0)
        {
            return null;
        }

        float scale = Math.Min(1f, (float)most / Math.Max(codec.Info.Width, codec.Info.Height));
        SKSizeI near = codec.GetScaledDimensions(scale);

        if ((long)near.Width * near.Height > MostDecoded)
        {
            return null;
        }

        using SKBitmap? read = SKBitmap.Decode(codec, new SKImageInfo(near.Width, near.Height, SKColorType.Rgba8888, SKAlphaType.Premul));

        if (read is null)
        {
            return null;
        }

        int width = Math.Max(1, (int)MathF.Round(codec.Info.Width * scale)), height = Math.Max(1, (int)MathF.Round(codec.Info.Height * scale));
        bool aside = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        using SKBitmap made = new(aside ? height : width, aside ? width : height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using SKCanvas canvas = new(made);
        canvas.Clear(SKColors.White);
        canvas.SetMatrix(Upright(codec.EncodedOrigin, width, height));

        using (SKImage image = SKImage.FromBitmap(read))
        {
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        canvas.Flush();
        using SKImage finished = SKImage.FromBitmap(made);
        using SKData jpeg = finished.Encode(SKEncodedImageFormat.Jpeg, 80);
        return jpeg.ToArray();
    }

    /// <summary>What turns a stored picture the way up its camera was held.</summary>
    private static SKMatrix Upright(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity,
    };
}
