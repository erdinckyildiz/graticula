using System;
using Graticula.Cartography;

namespace Graticula.Coverages;

/// <summary>A picture's pixels, row by row from the top left.</summary>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Pixels">Its pixels.</param>
public sealed record Photo(int Width, int Height, Rgba[] Pixels);

/// <summary>A picture whose pixels are distances from the camera, in metres — ADR-374.</summary>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Metres">The distances, not a number where nothing was measured.</param>
public sealed record DepthPicture(int Width, int Height, float[] Metres);

/// <summary>
/// Reads a TIFF photograph a browser does not open — ADR-374. Not <see cref="ICoverageReader"/>, which reads a picture that
/// lies on the ground: a photograph from a camera has no place of its own.
/// </summary>
public interface IPhotoReader
{
    /// <summary>The picture, no larger than asked, from the smallest overview that is large enough.</summary>
    /// <param name="path">The file.</param>
    /// <param name="most">The longest side of the answer, in pixels.</param>
    /// <returns>The picture.</returns>
    /// <exception cref="System.IO.InvalidDataException">The file is not a picture this reads.</exception>
    Photo Read(string path, int most);

    /// <summary>The distances of a depth picture: one band of whole or floating point numbers.</summary>
    /// <param name="path">The file.</param>
    /// <param name="most">The longest side of the answer, in pixels.</param>
    /// <returns>The distances.</returns>
    /// <exception cref="System.IO.InvalidDataException">The file is not a depth picture.</exception>
    DepthPicture ReadDepth(string path, int most);
}
