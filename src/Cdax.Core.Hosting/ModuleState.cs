namespace Cdax.Core.Hosting;

/// <summary>The containment state of one module, as the host's supervisor sees it.</summary>
public enum ModuleState
{
    /// <summary>Known to the graph but not yet started, or not started because a hard dependency is down.</summary>
    Pending,

    /// <summary>Running with all its hard and soft dependencies up.</summary>
    Healthy,

    /// <summary>Running, but a soft dependency failed, so a feature is off.</summary>
    Degraded,

    /// <summary>Stopped by a managed failure, and not currently being restarted.</summary>
    Failed,

    /// <summary>A restart attempt is in progress.</summary>
    Restarting,
}
