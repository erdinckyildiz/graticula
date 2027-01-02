using System;
using Graticula.Cartography;

namespace Graticula.Reports;

/// <summary>How a line of text looks.</summary>
/// <param name="Size">Its size, in points.</param>
/// <param name="Colour">Its colour.</param>
/// <param name="Bold">Whether it is thickened.</param>
public readonly record struct TextLook(double Size, Rgba Colour, bool Bold = false);

/// <summary>
/// A document of pages that is drawn on one page after another — ADR-404 §5.3. Everything is in points, from the top left corner.
/// </summary>
/// <remarks>
/// <b>Beside <see cref="IMapCanvas"/> and not a part of it</b>: that one is a raster of a map, with symbols; this is a document, whose text
/// stays text. Where anything stands on a page is decided here in Tier 1; the adapter shapes, measures and writes.
/// </remarks>
public interface IPagedCanvas : IDisposable
{
    /// <summary>Begins a page, ending the one before.</summary>
    void NewPage();

    /// <summary>How wide a line of text is.</summary>
    double Measure(string text, TextLook look);

    /// <summary>Writes a line of text, its left edge and its baseline given.</summary>
    /// <param name="text">The line.</param>
    /// <param name="look">How it looks.</param>
    /// <param name="x">Its left edge, whichever direction it is read in.</param>
    /// <param name="baseline">Its baseline.</param>
    /// <param name="rightToLeft">Which way the paragraph it belongs to is read.</param>
    void Write(string text, TextLook look, double x, double baseline, bool rightToLeft);

    /// <summary>Fills a rectangle.</summary>
    void Fill(double x, double y, double width, double height, Rgba colour);

    /// <summary>Draws a line through points.</summary>
    void Stroke(ReadOnlySpan<(double X, double Y)> points, double width, Rgba colour);

    /// <summary>Fills a slice of a circle, its angles in degrees clockwise from the top.</summary>
    void Slice(double x, double y, double radius, double from, double sweep, Rgba colour);

    /// <summary>Draws an encoded picture into a rectangle. One that cannot be read draws nothing.</summary>
    void Picture(byte[] encoded, double x, double y, double width, double height);

    /// <summary>The finished document.</summary>
    byte[] Finish();
}

/// <summary>Opens documents to draw on.</summary>
public interface IPagedCanvasFactory
{
    /// <summary>A PDF.</summary>
    /// <param name="width">A page's width, in points.</param>
    /// <param name="height">Its height.</param>
    /// <param name="title">What the document is called.</param>
    /// <param name="language">Its language, a BCP 47 tag.</param>
    IPagedCanvas Pdf(double width, double height, string title, string language);

    /// <summary>One page of the same document as a PNG, the others drawn nowhere: what a preview shows.</summary>
    /// <param name="width">A page's width, in points.</param>
    /// <param name="height">Its height.</param>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="scale">How many pixels a point is.</param>
    IPagedCanvas Png(double width, double height, int page, double scale);
}
