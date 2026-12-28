using System;

namespace Graticula.Coverages;

/// <summary>Makes a small picture of a large one — ADR-374: the list of the photographs that show a place.</summary>
public interface IPictureShrinker
{
    /// <summary>A JPEG no larger than asked, the way up its camera said, or null for bytes that are not a picture.</summary>
    /// <param name="encoded">The picture as it is kept: JPEG, PNG or WebP.</param>
    /// <param name="most">The longest side of the answer, in pixels.</param>
    /// <returns>The small picture, or null.</returns>
    byte[]? Shrink(ReadOnlyMemory<byte> encoded, int most);
}
