using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Notebooks;

/// <summary>A notebook's Python process as its runner sees it: on this machine, or on one that joined by address (ADR-397).</summary>
internal interface INotebookKernel : IAsyncDisposable
{
    /// <summary>The memory the process is given.</summary>
    long MemoryBytes { get; }

    /// <summary>The processor time it is given.</summary>
    int CpuSeconds { get; }

    /// <summary>The last of what the process wrote to its error stream.</summary>
    string Errors { get; }

    /// <summary>Why the process is out of reach though it may still run, or null.</summary>
    string? Lost { get; }

    /// <summary>Waits until the process has said something; false when it has ended.</summary>
    ValueTask<bool> WaitAsync(CancellationToken cancellation);

    /// <summary>What it said next, when it has.</summary>
    bool TryRead(out JsonObject? said);

    /// <summary>Sends the process a line.</summary>
    Task SendAsync(JsonObject message, CancellationToken cancellation);

    /// <summary>A file the process wrote in its own folder: its bytes, or null and its length, which is negative when there is none.</summary>
    Task<(byte[]? Bytes, long Length)> TakeAsync(string name, long most, CancellationToken cancellation);

    /// <summary>Writes a file into the process's folder, under a name that is not there.</summary>
    Task PutAsync(string name, ReadOnlyMemory<byte> bytes, CancellationToken cancellation);
}

/// <summary>A process on this machine, whose folder is at hand.</summary>
internal interface ILocalKernel : INotebookKernel
{
    /// <summary>Opens what the process wrote, or null when it is no plain file of its folder.</summary>
    Stream? Open(string name);

    /// <summary>Makes a file in the process's folder; the name must be new.</summary>
    Stream Create(string name);
}
