using System;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host.Notebooks;

/// <summary>How notebooks are run on this machine — ADR-385 §5.3 and ADR-396, read from <c>Graticula:Notebooks:*</c>.</summary>
/// <param name="Sessions">How many notebooks a server runs at once, each a Python process of its own.</param>
/// <param name="Idle">How long an open notebook that runs nothing keeps its process.</param>
/// <param name="Longest">How long a notebook run whole may take.</param>
/// <param name="CpuSeconds">The CPU time one process may use, open or run whole.</param>
/// <param name="MemoryBytes">The memory one process is given, or null for what a tool's is.</param>
/// <param name="Packages">The folder the packages an administrator added are in, or null when there is none.</param>
internal sealed record NotebookSettings(int Sessions, TimeSpan Idle, TimeSpan Longest, int CpuSeconds, long? MemoryBytes = null, string? Packages = null)
{
    /// <summary>How many notebooks one member may have open or running at once.</summary>
    public const int PerMember = 4;

    /// <summary>The settings as configured.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The settings.</returns>
    public static NotebookSettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        IConfigurationSection section = configuration.GetSection("Graticula:Notebooks");
        int Read(string name, int otherwise) => int.TryParse(section[name], out int given) && given > 0 ? given : otherwise;

        return new NotebookSettings(
            Read("Sessions", 3), TimeSpan.FromMinutes(Read("IdleMinutes", 30)), TimeSpan.FromMinutes(Read("RunMinutes", 120)), Read("CpuSeconds", 7200),
            Read("MemoryMegabytes", 0) is > 0 and int megabytes ? megabytes * 1024L * 1024 : null,
            string.IsNullOrWhiteSpace(section["Packages"])
                ? Remote.NotebookAgent.IsOne(configuration) ? Remote.NotebookAgent.PackagesOf(configuration) : null
                : section["Packages"]!.Trim());
    }

    /// <summary>A tool's settings as a notebook's process is given them: its own memory, and the Python of the added packages.</summary>
    public ToolSettings For(ToolSettings tools, string? python)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return tools with { MemoryBytes = MemoryBytes ?? tools.MemoryBytes, Python = python ?? tools.Python };
    }
}
