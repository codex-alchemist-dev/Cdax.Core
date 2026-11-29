using Cdax.Core;

namespace Cdax.Core.Hosting;

/// <summary>
/// A module as the supervisor sees it: its manifest and its start entry point. <see cref="Start"/> runs once per start or
/// restart attempt and must return once the module is ready. Long-running work goes through
/// <see cref="ModuleSupervisor.InvokeAsync{T}"/>, so its failures are contained the same way.
/// </summary>
public sealed record ModuleEntry
{
    /// <summary>Creates the entry.</summary>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    public ModuleEntry(ComponentManifest manifest, Func<CancellationToken, Task> start)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        Start = start ?? throw new ArgumentNullException(nameof(start));
    }

    /// <summary>The manifest that declares this module's identity and edges.</summary>
    public ComponentManifest Manifest { get; }

    /// <summary>The start entry point.</summary>
    public Func<CancellationToken, Task> Start { get; }
}

/// <summary>What a <see cref="ModuleSupervisor.StartAllAsync"/> call did, in start order.</summary>
/// <param name="Started">Modules that started and are healthy or degraded.</param>
/// <param name="Failed">Modules whose start failed and whose restarts were all used up.</param>
/// <param name="Blocked">Modules not started because a hard dependency failed or was not started.</param>
public sealed record StartReport(IReadOnlyList<string> Started, IReadOnlyList<string> Failed, IReadOnlyList<string> Blocked);
