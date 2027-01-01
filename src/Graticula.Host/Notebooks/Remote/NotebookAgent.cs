using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>
/// A machine for notebooks that is given the server's address and nothing else — ADR-397: <c>Graticula:Server</c>. It has no store, no key of
/// the site's and no port; it opens one connection to the server, holds the processes it is asked for, and asks nobody who may run them.
/// </summary>
internal sealed partial class NotebookAgent(
    Uri server, string? code, string? pinned, string state, ToolSettings tools, NotebookSettings settings, NotebookOwn own, IHostApplicationLifetime lifetime,
    ILogger<NotebookAgent> log) : BackgroundService
{
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private string? _trusts;
    private string? _presented;
    private string? _said;

    /// <summary>What the machine keeps: who it is to which server.</summary>
    internal sealed record Joined(string Server, Guid Id, string Name, string Key, string? Certificate);

    [LoggerMessage(EventId = 2626, Level = LogLevel.Information, Message = "This machine joined {Server} as '{Name}' and runs its notebooks.")]
    private partial void Member(string server, string name);

    [LoggerMessage(EventId = 2627, Level = LogLevel.Information, Message = "Connected to {Server}: up to {Sessions} notebooks at once, {Memory} MB each.")]
    private partial void Connected(string server, int sessions, long memory);

    [LoggerMessage(EventId = 2628, Level = LogLevel.Error, Message = "{Why}")]
    private partial void Cannot(string why);

    /// <summary>Whether this process is such a machine: <c>Graticula:Server</c> is set.</summary>
    public static bool IsOne(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Graticula:Server"]);

    /// <summary>Runs it until it is stopped.</summary>
    /// <returns>The process's exit code.</returns>
    public static async Task<int> RunAsync(string[] args, TextWriter says)
    {
        HostApplicationBuilder builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
        ConfigurationManager configuration = builder.Configuration;

        if (MachineRoles.Read(configuration) == MachineRole.Server)
        {
            await says.WriteLineAsync("Graticula:Server is for a machine that runs notebooks for another server; Graticula:Role=server is for a server. Set one of them.").ConfigureAwait(false);
            return 1;
        }

        if (AddressOf(configuration["Graticula:Server"]!) is not { } server)
        {
            await says.WriteLineAsync($"Graticula:Server is '{configuration["Graticula:Server"]}'. It is the address people open Studio at, as https://maps.example.org.").ConfigureAwait(false);
            return 1;
        }

        string state = StateOf(configuration);
        ToolSettings tools = ToolSettings.From(configuration);
        NotebookSettings settings = NotebookSettings.From(configuration);

        try
        {
            Directory.CreateDirectory(state);
            await File.WriteAllTextAsync(Path.Combine(state, ".written"), string.Empty).ConfigureAwait(false);
            File.Delete(Path.Combine(state, ".written"));
        }
        catch (Exception closed) when (closed is IOException or UnauthorizedAccessException)
        {
            await says.WriteLineAsync($"This machine keeps its key in '{state}' and cannot write there: {closed.Message}").ConfigureAwait(false);
            return 1;
        }

        builder.Services.AddSingleton(services => new NotebookOwn(tools, settings, services.GetRequiredService<ILogger<NotebookOwn>>()));
        builder.Services.AddHostedService(services => new NotebookAgent(
            server, configuration["Graticula:JoinCode"]?.Trim(), PinOf(configuration["Graticula:ServerCertificate"]), state, tools, settings,
            services.GetRequiredService<NotebookOwn>(), services.GetRequiredService<IHostApplicationLifetime>(), services.GetRequiredService<ILogger<NotebookAgent>>()));
        using IHost host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
        return 0;
    }

    private static string StateOf(IConfiguration configuration) =>
        configuration["Graticula:StatePath"] is { Length: > 0 } given ? given : Path.Combine(AppContext.BaseDirectory, "state");

    /// <summary>The folder added packages are in where none is named: a machine like this has a place of its own for them.</summary>
    public static string PackagesOf(IConfiguration configuration) => Path.Combine(StateOf(configuration), "packages");

    /// <summary>The server's address, ending where a path may be added to it; null when it is not one, or what is sent there could be read on the way.</summary>
    internal static Uri? AddressOf(string given) =>
        Uri.TryCreate(given.Trim().TrimEnd('/') + "/", UriKind.Absolute, out Uri? address) && address.Query.Length == 0 && address.Fragment.Length == 0
            && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            ? address : null;

    /// <summary>A fingerprint as people write one, with or without colons; null when it is none.</summary>
    internal static string? PinOf(string? given) =>
        given?.Replace(":", string.Empty, StringComparison.Ordinal).Trim().ToLowerInvariant() is { Length: 64 } plain && plain.All(char.IsAsciiHexDigit) ? plain : null;

    private string Kept => Path.Combine(state, "notebook-machine.json");

    private string Alive => Path.Combine(state, "connected");

    private string Sessions => Path.Combine(state, "notebook-sessions");

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // What a process of an earlier run left.
        ToolboxEndpoints.TryDelete(Sessions);
        TryForget(Alive);
        TimeSpan wait = TimeSpan.FromSeconds(1);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await own.RefreshAsync(stoppingToken).ConfigureAwait(false);
                DateTimeOffset began = DateTimeOffset.UtcNow;

                if (await MemberAsync(stoppingToken).ConfigureAwait(false) is { } me)
                {
                    await ServeAsync(me, stoppingToken).ConfigureAwait(false);
                }

                wait = DateTimeOffset.UtcNow - began > TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(1) : wait;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception failed) when (NotebookWire.IsGone(failed) || failed is HttpRequestException or InvalidDataException or JsonException)
            {
                Say(WhyNot(failed));
            }

            TryForget(Alive);

            try
            {
                await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            wait = wait * 2 < TimeSpan.FromSeconds(30) ? wait * 2 : TimeSpan.FromSeconds(30);
        }

        TryForget(Alive);
    }

    /// <summary>Said once, until something else is true: a server that is away for an hour is one line.</summary>
    private void Say(string why)
    {
        if (why != _said && !lifetime.ApplicationStopping.IsCancellationRequested)
        {
            _said = why;
            Cannot(why);
        }
    }

    private string WhyNot(Exception failed) => _presented is { } other
        ? $"{server} presents a certificate that this machine has no reason to trust. Its SHA-256 fingerprint is {other}. If that is your server's, set "
            + "Graticula__ServerCertificate to it and start this machine again."
        : $"{server} could not be reached; this machine goes on trying. {(failed.InnerException ?? failed).Message.TrimEnd('.')}.";

    private static void TryForget(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
        {
            // Its age says the same.
        }
    }

    private SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, presented, _, errors) => Trusted(presented, errors) },
    };

    /// <summary>A server whose certificate the machine can check, or the one whose fingerprint it was given.</summary>
    private bool Trusted(X509Certificate? presented, SslPolicyErrors errors)
    {
        string? print = presented is null ? null : NotebookLinkEndpoints.Fingerprint(presented as X509Certificate2 ?? new X509Certificate2(presented));
        bool good = errors == SslPolicyErrors.None || (print is not null && (print == pinned || print == _trusts));
        _presented = good ? null : print;
        return good;
    }

    /// <summary>Who this machine is to the server: what it kept, or what its code is changed for. Null, and said, when it is nobody there.</summary>
    private async Task<Joined?> MemberAsync(CancellationToken cancellation)
    {
        _presented = null;
        Joined? kept = null;

        try
        {
            kept = JsonSerializer.Deserialize<Joined>(await File.ReadAllTextAsync(Kept, cancellation).ConfigureAwait(false), Web);
        }
        catch (Exception none) when (none is IOException or UnauthorizedAccessException or JsonException)
        {
            // It has not joined.
        }

        if (kept is { Key.Length: > 0 } && kept.Server == server.AbsoluteUri)
        {
            _trusts = kept.Certificate;
            return kept;
        }

        return await JoinAsync(cancellation).ConfigureAwait(false);
    }

    private async Task<Joined?> JoinAsync(CancellationToken cancellation)
    {
        if (string.IsNullOrEmpty(code))
        {
            Say($"This machine has not joined {server}. An administrator makes a code there under System › Machines; set Graticula__JoinCode to it and start this machine again.");
            return null;
        }

        string[] parts = code.Split('.', 2);
        _trusts = parts.Length == 2 ? PinOf(parts[1]) : null;
        using HttpClient client = new(Handler()) { Timeout = TimeSpan.FromSeconds(30) };
        using HttpResponseMessage answer = await client.PostAsJsonAsync(new Uri(server, NotebookLinkEndpoints.Join[1..]), new { code }, cancellation).ConfigureAwait(false);

        if (!answer.IsSuccessStatusCode)
        {
            Say(await SaidAsync(answer, cancellation).ConfigureAwait(false) ?? $"{server} answered {(int)answer.StatusCode} to this machine's code. Is that the address people open Studio at?");
            return null;
        }

        JsonObject? given = await answer.Content.ReadFromJsonAsync<JsonObject>(cancellation).ConfigureAwait(false);

        if (!Guid.TryParse(given?["id"]?.GetValue<string>(), out Guid id) || given?["key"]?.GetValue<string>() is not { Length: > 0 } key)
        {
            Say($"{server} did not answer as a Graticula server does.");
            return null;
        }

        Joined me = new(server.AbsoluteUri, id, given["name"]?.GetValue<string>() ?? "notebooks", key, _trusts);
        await KeepAsync(me, cancellation).ConfigureAwait(false);
        Member(me.Server, me.Name);
        return me;
    }

    /// <summary>Writes the key where nobody but this account reads it.</summary>
    private async Task KeepAsync(Joined me, CancellationToken cancellation)
    {
        string fresh = Kept + ".new";
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (FileStream to = new(fresh, options))
        {
            await JsonSerializer.SerializeAsync(to, me, Web, cancellation).ConfigureAwait(false);
        }

        File.Move(fresh, Kept, overwrite: true);
    }

    private static async Task<string?> SaidAsync(HttpResponseMessage answer, CancellationToken cancellation)
    {
        try
        {
            return (await answer.Content.ReadFromJsonAsync<JsonObject>(cancellation).ConfigureAwait(false))?["error"] is JsonObject error
                ? error["message"]?.GetValue<string>() : null;
        }
        catch (Exception unread) when (unread is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private async Task ServeAsync(Joined me, CancellationToken stopping)
    {
        using CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using HttpMessageInvoker through = new(Handler());
        using ClientWebSocket socket = new();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(45);
        socket.Options.SetRequestHeader(NotebookLinkEndpoints.KeyHeader, $"{me.Id:N}.{me.Key}");
        socket.Options.SetRequestHeader(NotebookLinkEndpoints.SpeaksHeader, NotebookWire.Speaks.ToString(CultureInfo.InvariantCulture));
        socket.Options.SetRequestHeader(NotebookLinkEndpoints.VersionHeader, Backups.ProductVersion());
        UriBuilder address = new(new Uri(server, NotebookLinkEndpoints.Link[1..]));
        address.Scheme = address.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";

        try
        {
            await socket.ConnectAsync(address.Uri, through, stopping).ConfigureAwait(false);
        }
        catch (WebSocketException) when (socket.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Conflict)
        {
            if (socket.HttpStatusCode == HttpStatusCode.Conflict)
            {
                Say($"{server} runs another version than this machine and the two do not understand each other. Start this machine with the server's version.");
                return;
            }

            // Removed there. A code that was made since is tried; the one it joined with is spent, which the server says.
            Say($"{server} no longer knows this machine: an administrator removed it. Make a new code there under System › Machines, and set Graticula__JoinCode to it.");
            TryForget(Kept);
            return;
        }

        using NotebookWire wire = new(socket, closing.Token);
        NotebookWorker worker = new(wire, Sessions, async (directory, cancellation) =>
            await NotebookKernel.StartAsync(directory, settings.For(tools, own.Python), settings, cancellation).ConfigureAwait(false));
        await wire.SendAsync(NotebookFrame.Offer, Guid.Empty, own.Offer!.Json(), stopping).ConfigureAwait(false);
        Connected(me.Server, settings.Sessions, own.Offer.MemoryMegabytes);
        _said = null;
        Task beating = BeatAsync(wire, closing.Token);

        try
        {
            await worker.ServeAsync(closing.Token).ConfigureAwait(false);
        }
        finally
        {
            await closing.CancelAsync().ConfigureAwait(false);
            await beating.ConfigureAwait(false);
        }
    }

    /// <summary>Every ten seconds: what this machine offers, which packages added meanwhile change, and a file whose age says it is connected.</summary>
    private async Task BeatAsync(NotebookWire wire, CancellationToken closing)
    {
        try
        {
            while (true)
            {
                await File.WriteAllTextAsync(Alive, string.Empty, closing).ConfigureAwait(false);
                await Task.Delay(Beat, closing).ConfigureAwait(false);
                await own.RefreshAsync(closing).ConfigureAwait(false);
                await wire.SendAsync(NotebookFrame.Offer, Guid.Empty, own.Offer!.Json(), closing).ConfigureAwait(false);
            }
        }
        catch (Exception gone) when (NotebookWire.IsGone(gone) || gone is UnauthorizedAccessException)
        {
            // The connection is being closed, which whoever reads it is told.
        }
    }
}
