using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host.Notebooks;

/// <summary>A package a notebook may import.</summary>
internal sealed record NotebookPackage(string Name, string Version);

/// <summary>
/// The packages an administrator adds to the ones the server comes with — ADR-396 §5.3: installed by a command into a folder beside the
/// image, as a Python environment that reads the server's own packages and never replaces one.
/// </summary>
/// <remarks>
/// <b>An environment is made whole before anything uses it.</b> Each install makes a new one, and the file <c>current</c> names it last;
/// a notebook that is open keeps the one it started with.
/// </remarks>
internal static class NotebookPackages
{
    private const string Pointer = "current";

    // What Python says of itself: its version, and every package it finds, each once and the first found as an import finds it.
    private const string Ask = """
        import importlib.metadata as m, json, platform, re, sysconfig
        seen = {}
        for d in m.distributions():
            n = d.metadata["Name"]
            if n: seen.setdefault(re.sub(r"[-_.]+", "-", n).lower(), [n, d.version])
        print(json.dumps({"python": platform.python_version(), "site": sysconfig.get_path("purelib"), "packages": sorted(seen.values(), key=lambda p: p[0].lower())}))
        """;

    /// <summary>What a Python has.</summary>
    internal sealed record Found(string Python, string Site, IReadOnlyList<NotebookPackage> Packages)
    {
        /// <summary>A name for exactly this set, by which an added environment knows the one it was made over.</summary>
        public string Print => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n', Packages.Select(p => $"{p.Name}=={p.Version}").Prepend(Python)))), 0, 8);
    }

    /// <summary>The environment in use: its Python, and what it was made over; null when none was made.</summary>
    internal static (string Python, string Over)? Current(string? folder)
    {
        if (folder is null)
        {
            return null;
        }

        try
        {
            string[] lines = File.ReadAllLines(Path.Combine(folder, Pointer));
            // The name is one this class wrote, and is read as one: a folder beside the file and nothing above it.
            return lines.Length >= 2 && lines[0].StartsWith("env-", StringComparison.Ordinal) && lines[0] == Path.GetFileName(lines[0])
                ? (PythonOf(Path.Combine(folder, lines[0])), lines[1])
                : null;
        }
        catch (Exception none) when (none is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string PythonOf(string environment) =>
        OperatingSystem.IsWindows() ? Path.Combine(environment, "Scripts", "python.exe") : Path.Combine(environment, "bin", "python");

    /// <summary>Asks a Python what it has; null when it does not answer.</summary>
    internal static async Task<Found?> AskAsync(string python, CancellationToken cancellation)
    {
        ProcessStartInfo start = new(python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(Ask);
        using CancellationTokenSource slow = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        slow.CancelAfter(TimeSpan.FromMinutes(1));

        try
        {
            using Process process = Process.Start(start)!;

            try
            {
                Task<string> errors = process.StandardError.ReadToEndAsync(slow.Token);
                string said = await process.StandardOutput.ReadToEndAsync(slow.Token).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                await process.WaitForExitAsync(slow.Token).ConfigureAwait(false);
                using JsonDocument answer = JsonDocument.Parse(said);
                return new Found(
                    answer.RootElement.GetProperty("python").GetString()!, answer.RootElement.GetProperty("site").GetString()!,
                    [.. answer.RootElement.GetProperty("packages").EnumerateArray().Select(p => new NotebookPackage(p[0].GetString()!, p[1].GetString()!))]);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception silent) when (!cancellation.IsCancellationRequested
            && silent is System.ComponentModel.Win32Exception or JsonException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ the command

    /// <summary><c>graticula notebook-packages install &lt;requirements&gt;</c> and <c>… list</c>.</summary>
    /// <returns>The process's exit code: 0 when done, 1 when the packages could not be installed, 2 for a command it does not know.</returns>
    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter says, CancellationToken cancellation)
    {
        NotebookSettings settings = NotebookSettings.From(configuration);
        string server = ToolSettings.From(configuration).Python;

        if (settings.Packages is not { } folder)
        {
            await says.WriteLineAsync("Set Graticula__Notebooks__Packages to the folder the packages are kept in — docs/deployment.md §1.7.").ConfigureAwait(false);
            return 2;
        }

        if (args is [_, "list"])
        {
            string python = Current(folder)?.Python ?? server;

            if (await AskAsync(python, cancellation).ConfigureAwait(false) is not { } has)
            {
                await says.WriteLineAsync($"'{python}' did not answer.").ConfigureAwait(false);
                return 1;
            }

            await says.WriteLineAsync($"Python {has.Python}").ConfigureAwait(false);
            await says.WriteLineAsync(string.Join(Environment.NewLine, has.Packages.Select(p => $"{p.Name}=={p.Version}"))).ConfigureAwait(false);
            return 0;
        }

        if (args is not [_, "install", var requirements] || !File.Exists(requirements))
        {
            await says.WriteLineAsync("graticula notebook-packages install <requirements file> | list").ConfigureAwait(false);
            return 2;
        }

        return await InstallAsync(server, folder, Path.GetFullPath(requirements), says, cancellation).ConfigureAwait(false) ? 0 : 1;
    }

    private static async Task<bool> InstallAsync(string server, string folder, string requirements, TextWriter says, CancellationToken cancellation)
    {
        if (await AskAsync(server, cancellation).ConfigureAwait(false) is not { } over)
        {
            await says.WriteLineAsync($"The server's Python, '{server}', did not answer.").ConfigureAwait(false);
            return false;
        }

        Directory.CreateDirectory(folder);
        string name = "env-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string environment = Path.Combine(folder, name), python = PythonOf(environment), held = Path.Combine(environment, "the-servers-own.txt");
        bool whole = false;

        try
        {
            // Without pip of its own: the server's is found through the line below, as every other package of the server is.
            if (!await DoAsync(server, ["-I", "-m", "venv", "--without-pip", environment], cancellation).ConfigureAwait(false)
                || await AskAsync(python, cancellation).ConfigureAwait(false) is not { } bare)
            {
                await says.WriteLineAsync("The environment could not be made.").ConfigureAwait(false);
                return false;
            }

            await File.WriteAllTextAsync(Path.Combine(bare.Site, "the-servers-own.pth"), over.Site + "\n", cancellation).ConfigureAwait(false);

            // Every package of the server's at its version: what is asked for fits them or is refused, and none is replaced.
            await File.WriteAllLinesAsync(held, over.Packages.Select(p => $"{p.Name}=={p.Version}"), cancellation).ConfigureAwait(false);

            // Wheels alone: building a package runs its author's code here, outside the fence notebooks are behind.
            if (!await DoAsync(python, ["-I", "-m", "pip", "install", "--no-input", "--disable-pip-version-check", "--no-cache-dir", "--only-binary", ":all:",
                "--constraint", held, "--requirement", requirements], cancellation).ConfigureAwait(false))
            {
                await says.WriteLineAsync("Nothing was changed: notebooks go on with the packages they had.").ConfigureAwait(false);
                return false;
            }

            if (await AskAsync(python, cancellation).ConfigureAwait(false) is not { } now)
            {
                await says.WriteLineAsync("The environment was made and its Python did not answer.").ConfigureAwait(false);
                return false;
            }

            string before = Current(folder)?.Python ?? string.Empty, written = Path.Combine(folder, Pointer + ".new");
            await File.WriteAllLinesAsync(written, [name, over.Print], cancellation).ConfigureAwait(false);
            File.Move(written, Path.Combine(folder, Pointer), overwrite: true);
            whole = true;

            foreach (string old in Directory.EnumerateDirectories(folder, "env-*").Where(d => Path.GetFileName(d) != name && PythonOf(d) != before))
            {
                // The one before this stays, for the notebooks that are open on it.
                ToolboxEndpoints.TryDelete(old);
            }

            HashSet<NotebookPackage> own = [.. over.Packages];
            string[] added = [.. now.Packages.Where(p => !own.Contains(p)).Select(p => $"{p.Name} {p.Version}")];
            await says.WriteLineAsync(added.Length == 0
                ? "The server had everything that was asked for."
                : $"Added: {string.Join(", ", added)}. A notebook started from now on has them.").ConfigureAwait(false);
            return true;
        }
        finally
        {
            if (!whole)
            {
                ToolboxEndpoints.TryDelete(environment);
            }
        }
    }

    /// <summary>Runs Python with its words going where this process's go.</summary>
    private static async Task<bool> DoAsync(string python, string[] arguments, CancellationToken cancellation)
    {
        ProcessStartInfo start = new(python) { UseShellExecute = false };

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;

        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
