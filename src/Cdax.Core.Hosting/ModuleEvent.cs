namespace Cdax.Core.Hosting;

/// <summary>What a <see cref="ModuleEvent"/> reports.</summary>
public enum ModuleEventKind
{
    /// <summary>The module moved to a different <see cref="ModuleState"/>. Raised exactly once per transition.</summary>
    StateChanged,

    /// <summary>A managed failure was recorded for the module.</summary>
    FailureRecorded,

    /// <summary>A restart attempt is about to run.</summary>
    RestartAttempted,

    /// <summary>A restart attempt succeeded and the module is healthy again.</summary>
    RestartSucceeded,

    /// <summary>The restart cap was reached and the module stays failed until an operator acts.</summary>
    RestartAbandoned,
}

/// <summary>One notification from the supervisor, for hosts to subscribe to.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="ModuleId">The module it is about.</param>
/// <param name="State">The module's state when the event was raised.</param>
/// <param name="Attempt">The restart attempt number, or 0 when the event is not about a restart.</param>
/// <param name="Failure">The failure that prompted the event, when there is one.</param>
public sealed record ModuleEvent(
    ModuleEventKind Kind,
    string ModuleId,
    ModuleState State,
    int Attempt,
    ModuleFailure? Failure);
