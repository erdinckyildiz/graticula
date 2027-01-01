using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>What a message between the server and a joined machine is — ADR-397 §5.3.</summary>
internal enum NotebookFrame : byte
{
    /// <summary>The machine: what it offers, at the start and every ten seconds.</summary>
    Offer = 1,

    /// <summary>The server: start a process for a session.</summary>
    Start,

    /// <summary>Either: a line of JSON for the process, or from it.</summary>
    Line,

    /// <summary>The server: end the process.</summary>
    Kill,

    /// <summary>The server: a file for the process's folder, its name; its bytes follow.</summary>
    Put,

    /// <summary>The server: send a file of the process's folder.</summary>
    Take,

    /// <summary>The machine, to <see cref="Take"/>: the file's length, negative when there is none; its bytes follow when they were asked for.</summary>
    Length,

    /// <summary>Either: some of a file's bytes.</summary>
    Data,

    /// <summary>Either: the file is whole.</summary>
    End,

    /// <summary>The machine: the process has ended, and what it wrote to its error stream.</summary>
    Ended,
}

/// <summary>
/// The messages on the one connection a joined machine opens — ADR-397 §5.3: a byte for the kind, sixteen for the session, and the rest.
/// The sessions share the connection, and a file goes in pieces so that one does not hold up the others.
/// </summary>
internal sealed class NotebookWire(WebSocket socket, CancellationToken closing) : IDisposable
{
    /// <summary>The version of these messages. A machine that speaks another is told to be upgraded.</summary>
    public const int Speaks = 1;

    /// <summary>The bytes of a file sent at once.</summary>
    public const int Piece = 256 * 1024;

    // A cell's answer is one line, and the process bounds it at 24 million characters.
    private const int Longest = 80 * 1024 * 1024;
    private const int Head = 17;

    private readonly SemaphoreSlim _sending = new(1, 1);

    public async Task SendAsync(NotebookFrame kind, Guid session, ReadOnlyMemory<byte> payload, CancellationToken cancellation)
    {
        byte[] message = new byte[Head + payload.Length];
        message[0] = (byte)kind;
        session.TryWriteBytes(message.AsSpan(1));
        payload.CopyTo(message.AsMemory(Head));
        await _sending.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            // Not the caller's token: a send that is cancelled half way breaks the connection under every other session.
            await socket.SendAsync(message, WebSocketMessageType.Binary, endOfMessage: true, closing).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    public Task SendAsync(NotebookFrame kind, Guid session, string text, CancellationToken cancellation) =>
        SendAsync(kind, session, Encoding.UTF8.GetBytes(text), cancellation);

    /// <summary>Sends a file's bytes in pieces, and says that they are all there.</summary>
    public async Task SendFileAsync(Guid session, Stream from, CancellationToken cancellation)
    {
        byte[] piece = new byte[Piece];
        int read;

        while ((read = await from.ReadAtLeastAsync(piece, piece.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false)) > 0)
        {
            await SendAsync(NotebookFrame.Data, session, piece.AsMemory(0, read), cancellation).ConfigureAwait(false);
        }

        await SendAsync(NotebookFrame.End, session, ReadOnlyMemory<byte>.Empty, cancellation).ConfigureAwait(false);
    }

    /// <summary>The next message, or null when the connection is closed.</summary>
    /// <exception cref="InvalidDataException">It is not one of these messages.</exception>
    public async Task<(NotebookFrame Kind, Guid Session, byte[] Payload)?> ReceiveAsync()
    {
        byte[] buffer = new byte[64 * 1024];
        using MemoryStream message = new();
        ValueWebSocketReceiveResult got;

        do
        {
            got = await socket.ReceiveAsync(buffer.AsMemory(), closing).ConfigureAwait(false);

            if (got.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, got.Count);

            if (message.Length > Longest)
            {
                throw new InvalidDataException("A message on a notebook machine's connection is longer than any that is sent on one.");
            }
        }
        while (!got.EndOfMessage);

        if (got.MessageType != WebSocketMessageType.Binary || message.Length < Head)
        {
            throw new InvalidDataException("A message on a notebook machine's connection is not one of ADR-397's.");
        }

        ReadOnlySpan<byte> whole = message.GetBuffer().AsSpan(0, (int)message.Length);
        return ((NotebookFrame)whole[0], new Guid(whole.Slice(1, 16)), whole[Head..].ToArray());
    }

    /// <summary>A payload that is a JSON object, or null.</summary>
    public static JsonObject? Json(byte[] payload)
    {
        try
        {
            return JsonNode.Parse(payload) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether a failure is the connection's: closed, broken, or being closed.</summary>
    public static bool IsGone(Exception failure) =>
        failure is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException;

    public void Dispose() => _sending.Dispose();
}
