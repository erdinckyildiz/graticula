using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Graticula.Host.Notebooks;

/// <summary>What a machine offers the notebooks of its site — ADR-396 §5.4, as its row in <c>site_node</c> keeps it.</summary>
/// <param name="Sessions">How many it runs at once.</param>
/// <param name="IdleMinutes">How long it keeps one that runs nothing.</param>
/// <param name="RunMinutes">The longest whole run.</param>
/// <param name="MemoryMegabytes">The memory each is given.</param>
/// <param name="Python">Its Python's version, or null when that did not answer.</param>
/// <param name="Packages">What a notebook may import there.</param>
/// <param name="Note">What an administrator should do about it, or null.</param>
/// <param name="Refusal">Why it can run none, or null.</param>
/// <param name="CpuSeconds">The processor time each is given.</param>
internal sealed record NotebookOffer(
    int Sessions, double IdleMinutes, double RunMinutes, long MemoryMegabytes, string? Python, IReadOnlyList<NotebookPackage> Packages, string? Note, string? Refusal,
    int CpuSeconds = 7200)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public string Json() => JsonSerializer.Serialize(this, Web);

    public static NotebookOffer? From(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<NotebookOffer>(json, Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What this machine's own Python offers notebooks, asked again when packages are added.</summary>
internal sealed partial class NotebookOwn(ToolSettings tools, NotebookSettings settings, ILogger<NotebookOwn> log)
{
    private volatile NotebookOffer? _offer;
    private volatile string? _python;
    private (string Python, string Over)? _seen;
    private bool _asked;

    [LoggerMessage(EventId = 2543, Level = LogLevel.Warning, Message = "{Note}")]
    private partial void Noted(string note);

    /// <summary>What this machine offers, or null while it runs none or has not asked its Python yet.</summary>
    public NotebookOffer? Offer => _offer;

    /// <summary>The Python a notebook is started with here when packages were added, or null for the tools'.</summary>
    public string? Python => _python;

    /// <summary>Asks this machine's Python what it has, when that was never asked or packages were installed since.</summary>
    /// <returns>Whether what it offers was made anew.</returns>
    public async Task<bool> RefreshAsync(CancellationToken cancellation)
    {
        (string Python, string Over)? now = NotebookPackages.Current(settings.Packages);

        if (_asked && now == _seen)
        {
            return false;
        }

        NotebookPackages.Found? own = tools.Refusal is null ? await NotebookPackages.AskAsync(tools.Python, cancellation).ConfigureAwait(false) : null;
        NotebookPackages.Found? has = own;
        string? note = null, refusal = tools.Refusal ?? (own is null ? $"The server's Python, '{tools.Python}', does not answer." : null);

        if (own is not null && now is { } added)
        {
            has = await NotebookPackages.AskAsync(added.Python, cancellation).ConfigureAwait(false);
            static string Minor(string version) => string.Join('.', version.Split('.').Take(2));

            // An environment belongs to one version of Python: under another its packages are not found, and a notebook that needs one
            // would fail at its import with no reason given.
            if (has is null || !own.Packages.Take(1).All(p => has.Packages.Any(h => string.Equals(h.Name, p.Name, StringComparison.OrdinalIgnoreCase))) || Minor(has.Python) != Minor(own.Python)
                || !System.IO.File.Exists(added.Python))
            {
                refusal = "The packages added for notebooks were installed for another version of this server. An administrator installs them again with "
                    + "“graticula notebook-packages install”.";
                has = own;
            }
            else if (added.Over != own.Print)
            {
                note = "The server's own packages have changed since packages were added for notebooks; install them again with “graticula notebook-packages install”.";
            }
        }

        _python = refusal is null ? now?.Python : null;
        _offer = new NotebookOffer(
            settings.Sessions, settings.Idle.TotalMinutes, settings.Longest.TotalMinutes, settings.For(tools, null).MemoryBytes / (1024 * 1024),
            has?.Python, has?.Packages ?? [], note, refusal, settings.CpuSeconds);
        (_seen, _asked) = (now, true);

        if ((refusal ?? note) is { } say && tools.Refusal is null)
        {
            Noted(say);
        }

        return true;
    }
}

/// <summary>
/// Where the notebooks of a site run: what this machine offers them, which it writes with its heartbeat, and what the others said.
/// </summary>
internal sealed class NotebookMachines(MachineRole role, NotebookOwn own, ToolSettings tools, NpgsqlDataSource store, Remote.NotebookLinks links)
{
    /// <summary>What this machine offers, or null while it runs none or has not asked its Python yet.</summary>
    public NotebookOffer? Offer => own.Offer;

    /// <summary>The Python a notebook is started with here when packages were added, or null for the tools'.</summary>
    public string? Python => own.Python;

    /// <summary>Asks this machine's Python what it has, unless the role says that it runs no notebooks.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellation) =>
        role != MachineRole.Server && await own.RefreshAsync(cancellation).ConfigureAwait(false);

    /// <summary>
    /// Whether this machine runs notebooks itself: one for notebooks always, and one that does everything until a machine for notebooks has
    /// joined — ADR-397 §5.4. What that one is for is to keep them away from here, so they do not come back when it is down.
    /// </summary>
    public async Task<bool> HereAsync(CancellationToken cancellation) =>
        role == MachineRole.Notebooks || (role == MachineRole.Everything && !await links.JoinedAsync(cancellation).ConfigureAwait(false));

    /// <summary>What the site offers notebooks now, over every machine of it that runs them; or why none can be run.</summary>
    public async Task<(NotebookOffer? Offer, string? Why)> SiteAsync(CancellationToken cancellation)
    {
        List<NotebookOffer> offers = [];

        bool joined = await links.JoinedAsync(cancellation).ConfigureAwait(false);

        await using (NpgsqlCommand read = store.CreateCommand(
            """
            select notebooks from (
                select 0 as at, name, notebooks from site_node
                 where notebooks is not null and configured_state = 'started' and last_seen > now() - @silence and (role is not null or not @joined)
                union all
                select 1, name, offer from notebook_machine
                 where key_hash is not null and offer is not null and configured_state = 'started' and last_seen > now() - @silence) machines
             order by at, name
            """))
        {
            read.Parameters.AddWithValue("silence", SiteNode.Silence);
            read.Parameters.AddWithValue("joined", joined);
            await using NpgsqlDataReader row = await read.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await row.ReadAsync(cancellation).ConfigureAwait(false))
            {
                if (NotebookOffer.From(row.GetString(0)) is { } one)
                {
                    offers.Add(one);
                }
            }
        }

        // This machine's own is newer than its row.
        if (offers.Count == 0 && role != MachineRole.Server && !joined)
        {
            return tools.Refusal is { } cannot ? (null, cannot) : (Offer, Offer?.Refusal);
        }

        List<NotebookOffer> able = [.. offers.Where(o => o.Refusal is null)];

        if (able.Count == 0)
        {
            return (null, offers.FirstOrDefault()?.Refusal
                ?? "No machine that runs notebooks is up. An administrator sees the site's machines under Machines.");
        }

        // A notebook may land on any of them, so what is promised is what each of them has.
        HashSet<NotebookPackage> everywhere = [.. able[0].Packages];

        foreach (NotebookOffer other in able.Skip(1))
        {
            everywhere.IntersectWith(other.Packages);
        }

        return (able[0] with
        {
            Sessions = able.Sum(o => o.Sessions),
            IdleMinutes = able.Min(o => o.IdleMinutes),
            RunMinutes = able.Min(o => o.RunMinutes),
            MemoryMegabytes = able.Min(o => o.MemoryMegabytes),
            Packages = [.. able[0].Packages.Where(everywhere.Contains)],
        }, null);
    }
}
