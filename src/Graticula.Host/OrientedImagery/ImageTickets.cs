using System;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Graticula.Host.OrientedImagery;

/// <summary>
/// The part of a picture's address that says for whom it is opened (ADR-374 §5.9).
/// </summary>
/// <remarks>
/// ArcGIS Pro asks for a picture at <c>imagePathPrefix</c> + <c>ImagePath</c> and sends no token with it (measured 2026-12-30), so a
/// layer that is not public could not show its pictures there. The address in a layer's document therefore carries who read
/// that document, for a day at most. It is no sign-in: it opens the pictures of one layer, and whether that person may read the
/// layer is asked again each time.
/// </remarks>
internal static class ImageTickets
{
    /// <summary>How long an address stays the same, so that documents and pictures can be kept by a client.</summary>
    internal static readonly TimeSpan Turn = TimeSpan.FromHours(12);

    private const int MacBytes = 16;

    /// <summary>A ticket: good until the end of the turn after this one.</summary>
    /// <param name="secretKeyBase64">The site's key, equal on every node.</param>
    /// <param name="layer">The layer's address, <c>/rest/services/…/FeatureServer/0</c>.</param>
    /// <param name="name">Who read its document, or nothing for a caller who is not signed in.</param>
    /// <param name="now">The time.</param>
    /// <returns>Letters, digits, hyphens and underscores.</returns>
    public static string Make(string secretKeyBase64, string layer, string? name, DateTimeOffset now)
    {
        byte[] said = Encoding.UTF8.GetBytes(name ?? string.Empty);
        byte[] ticket = new byte[sizeof(int) + said.Length + MacBytes];
        BinaryPrimitives.WriteInt32BigEndian(ticket, checked((int)(now.UtcTicks / Turn.Ticks) + 2));
        said.CopyTo(ticket, sizeof(int));
        Seal(secretKeyBase64, layer, ticket.AsSpan(0, ticket.Length - MacBytes)).CopyTo(ticket, ticket.Length - MacBytes);
        return Base64Url.EncodeToString(ticket);
    }

    /// <summary>Whether a ticket is one of ours for this layer and still good.</summary>
    /// <param name="secretKeyBase64">The site's key.</param>
    /// <param name="layer">The layer asked for.</param>
    /// <param name="ticket">The ticket.</param>
    /// <param name="now">The time.</param>
    /// <param name="name">For whom; empty for a caller who was not signed in.</param>
    /// <returns>Whether it is.</returns>
    public static bool TryRead(string secretKeyBase64, string layer, string ticket, DateTimeOffset now, out string name)
    {
        name = string.Empty;

        if (ticket.Length > 2048 || !Base64Url.IsValid(ticket))
        {
            return false;
        }

        byte[] bytes = Base64Url.DecodeFromChars(ticket);

        if (bytes.Length < sizeof(int) + MacBytes
            || !CryptographicOperations.FixedTimeEquals(Seal(secretKeyBase64, layer, bytes.AsSpan(0, bytes.Length - MacBytes)), bytes.AsSpan(bytes.Length - MacBytes))
            || now.UtcTicks / Turn.Ticks >= BinaryPrimitives.ReadInt32BigEndian(bytes))
        {
            return false;
        }

        name = Encoding.UTF8.GetString(bytes, sizeof(int), bytes.Length - sizeof(int) - MacBytes);
        return true;
    }

    private static byte[] Seal(string secretKeyBase64, string layer, ReadOnlySpan<byte> said)
    {
        byte[] key = HMACSHA256.HashData(Convert.FromBase64String(secretKeyBase64), "graticula.oriented-images"u8);
        byte[] of = SHA256.HashData(Encoding.UTF8.GetBytes(layer.ToUpperInvariant()));
        return HMACSHA256.HashData(key, (byte[])[.. of, .. said])[..MacBytes];
    }
}
