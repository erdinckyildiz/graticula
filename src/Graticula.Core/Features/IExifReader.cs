using System;
using System.Collections.Generic;

namespace Graticula.Features;

/// <summary>One EXIF tag as an attachment answer carries it: its name, a description a person reads, and its value.</summary>
/// <param name="Name">The tag's name, as the EXIF specification names it (<c>Make</c>, <c>DateTimeOriginal</c>, <c>GPSLatitude</c>).</param>
/// <param name="Description">The value written for a person.</param>
/// <param name="Value">The value: text, a whole number, or a number with a fraction (a rational read as a double).</param>
public sealed record ExifTag(string Name, string Description, object Value);

/// <summary>One group of EXIF tags, by the image file directory they were read from.</summary>
/// <param name="Name">The group's name.</param>
/// <param name="Tags">Its tags, in the order they were read.</param>
public sealed record ExifGroup(string Name, IReadOnlyList<ExifTag> Tags);

/// <summary>
/// Reads the EXIF metadata a picture carries — D-462, <c>queryAttachments</c>' <c>returnMetadata</c>. A port: image
/// metadata is Tier 2 (build-vs-adopt §4), and no library that reads it is in this repository, so the implementation
/// behind it is this server's own minimal reader of the documented fields; a library could stand in without any
/// Tier 1 signature changing.
/// </summary>
public interface IExifReader
{
    /// <summary>The most bytes from a file's start the reader needs to see; EXIF lives in a JPEG's first APP1 segment.</summary>
    int HeadBytes { get; }

    /// <summary>The EXIF groups a picture's first bytes carry, or null when they carry none or are not a picture it reads.</summary>
    /// <param name="head">The file's first bytes, up to <see cref="HeadBytes"/>.</param>
    /// <returns>The groups, or null.</returns>
    IReadOnlyList<ExifGroup>? Read(ReadOnlySpan<byte> head);
}
