using Cdax.Core;

namespace Cdax.Core.Hosting;

/// <summary>
/// Runs modules behind managed-failure boundaries. A managed exception thrown by a module's start or by work run through
/// <see cref="InvokeAsync{T}"/> is caught here and recorded as a <see cref="ModuleFailure"/>. The failed module is restarted with
/// bounded backoff on a background task the supervisor owns, so the call that triggered the failure never waits for it. Other
/// modules keep running. Native crashes are not caught here: they kill the process.
/// </summary>
/// <remarks>
/// The contract is written up in Bazaar doc 85, section 4a (per-module containment). Restarts are capped per failure by
/// <see cref="ContainmentPolicy.MaxRestarts"/> and across recoveries by <see cref="ContainmentPolicy.MaxRecoveries"/>.
/// The supervisor does not stop blocked components itself. It reports them through <see cref="ImpactOf"/>, and <see cref="IsBlocked"/>
/// refuses calls to them, so the host decides what to tear down. Disposing the supervisor cancels pending restarts and waits for them
/// to stop; a module caught mid-restart stays in <see cref="ModuleState.Restarting"/>.
/// </remarks>
public sealed class ModuleSupervisor : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly IReadOnlyList<ComponentManifest> _ordered;
    private readonly IReadOnlyList<StartGroup> _plan;
    private readonly Dictionary<string, int> _groupOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource> _ready = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComponentManifest> _manifests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<CancellationToken, Task>> _starts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleFailure> _failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComponentImpact> _impacts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _restarts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _recoveries = new(StringComparer.Ordinal);
    private Exception? _observerFault;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ContainmentPolicy _policy;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private bool _stopping;

    /// <summary>Creates the supervisor and checks the graph.</summary>
    /// <param name="modules">The enabled modules. Each id must be unique.</param>
    /// <param name="policy">The restart policy. Defaults to <see cref="ContainmentPolicy"/>'s defaults.</param>
    /// <param name="delay">The wait used for backoff. Tests inject a fake one; the default is <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <exception cref="ComponentGraphException">The graph cannot start.</exception>
    public ModuleSupervisor(
        IEnumerable<ModuleEntry> modules,
        ContainmentPolicy? policy = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _policy = policy ?? new ContainmentPolicy();
        _policy.Validate();
        _delay = delay ?? ((duration, token) => Task.Delay(duration, token));

        var entries = modules.ToList();
        _plan = ComponentGraph.Plan(entries.Select(e => e.Manifest));
        _ordered = _plan.SelectMany(g => g.Manifests).ToList();
        for (var i = 0; i < _plan.Count; i++)
        {
            foreach (var member in _plan[i].Manifests)
            {
                _groupOf[member.Id] = i;
            }
        }

        foreach (var entry in entries)
        {
            _starts[entry.Manifest.Id] = entry.Start;
        }

        foreach (var manifest in _ordered)
        {
            _manifests[manifest.Id] = manifest;
            _states[manifest.Id] = ModuleState.Pending;
            _ready[manifest.Id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Raised for every state transition and every failure, restart and abandonment, on the thread that caused it.</summary>
    public event EventHandler<ModuleEvent>? Changed;

    /// <summary>
    /// The last exception a <see cref="Changed"/> subscriber threw. It is contained: it never reaches the failing call or the restart
    /// task. Null when no subscriber has thrown.
    /// </summary>
    public Exception? ObserverFault
    {
        get
        {
            lock (_gate)
            {
                return _observerFault;
            }
        }
    }

    /// <summary>The module's current state.</summary>
    /// <exception cref="ArgumentException">The id is not a module this supervisor runs.</exception>
    public ModuleState StateOf(string moduleId)
    {
        lock (_gate)
        {
            return _states[Known(moduleId)];
        }
    }

    /// <summary>The most recent failure recorded for the module, or null when it has never failed.</summary>
    public ModuleFailure? LastFailure(string moduleId)
    {
        lock (_gate)
        {
            return _failures.GetValueOrDefault(Known(moduleId));
        }
    }

    /// <summary>
    /// The impact of the module's current failure: what it blocks and degrades. Null while the module is not failed, so a host
    /// can read it from a failure event and again later.
    /// </summary>
    public ComponentImpact? ImpactOf(string moduleId)
    {
        lock (_gate)
        {
            return _impacts.GetValueOrDefault(Known(moduleId));
        }
    }

    /// <summary>
    /// Whether the module must not run: a hard dependency outside its cycle is pending, failed or restarting. Transitive, because a
    /// module that is not running is itself pending. A hard dependency on a member of the module's own cycle never blocks; the
    /// module runs degraded without it.
    /// </summary>
    public bool IsBlocked(string moduleId)
    {
        var manifest = _manifests[Known(moduleId)];
        lock (_gate)
        {
            return manifest.DependsOn.Any(dependency => _groupOf[dependency] != _groupOf[moduleId] && IsDown(_states[dependency]));
        }
    }

    /// <summary>
    /// Completes when the module has started successfully, at the first start or after a restart. A module in a cycle of mutual
    /// dependencies can use it to wait for a partner that starts at the same time. It never completes for a module that never
    /// becomes ready, so callers pass a token or rely on <see cref="ContainmentPolicy.CycleStartTimeout"/>.
    /// </summary>
    /// <param name="moduleId">The module to wait for.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <exception cref="ArgumentException">The id is not a module this supervisor runs.</exception>
    public Task WhenReadyAsync(string moduleId, CancellationToken cancellationToken = default) =>
        _ready[Known(moduleId)].Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Starts every pending module in dependency order. A module whose start fails is restarted in the background within the policy;
    /// this call does not wait for that. A pending module blocked by a down dependency is not started, and a later call starts it
    /// once the dependency is healthy again.
    /// </summary>
    /// <param name="cancellationToken">Stops the start. Cancellation is not a module failure and is rethrown.</param>
    /// <returns>The state of every module when the call returns.</returns>
    public async Task<StartReport> StartAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var group in _plan)
        {
            if (!group.IsCycle)
            {
                var id = group.Manifests[0].Id;
                if (StateOf(id) == ModuleState.Pending && !IsBlocked(id))
                {
                    await StartOneAsync(id, cancellationToken);
                }

                continue;
            }

            var members = group.Ids.Where(id => StateOf(id) == ModuleState.Pending && !IsBlocked(id)).ToList();
            await StartCycleAsync(members, cancellationToken);
        }

        var started = new List<string>();
        var failed = new List<string>();
        var blocked = new List<string>();
        foreach (var manifest in _ordered)
        {
            var state = StateOf(manifest.Id);
            if (state is ModuleState.Failed or ModuleState.Restarting)
            {
                failed.Add(manifest.Id);
            }
            else if (IsBlocked(manifest.Id))
            {
                // A hard dependency is down, so this module is not started, whatever its own state says.
                blocked.Add(manifest.Id);
            }
            else if (state is ModuleState.Healthy or ModuleState.Degraded)
            {
                started.Add(manifest.Id);
            }
        }

        return new StartReport(started, failed, blocked);
    }

    /// <summary>
    /// Runs work owned by a module behind its boundary. A managed exception becomes the result's <see cref="ContainedResult{T}.Error"/>
    /// and is never rethrown. The module is restarted in the background, so this returns without waiting for the restart.
    /// A module that is blocked, failed, restarting or pending is refused without running the work.
    /// </summary>
    /// <param name="moduleId">The module whose boundary this is.</param>
    /// <param name="work">The work to run.</param>
    /// <param name="cancellationToken">Stops the work. Cancellation is rethrown, not recorded.</param>
    /// <exception cref="ArgumentException">The id is not a module this supervisor runs.</exception>
    public async Task<ContainedResult<T>> InvokeAsync<T>(
        string moduleId,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var id = Known(moduleId);

        var state = StateOf(id);
        if (IsBlocked(id))
        {
            return Refused<T>(id, "Blocked", "A hard dependency of this module is down.");
        }

        if (state is ModuleState.Failed or ModuleState.Restarting or ModuleState.Pending)
        {
            return Refused<T>(id, "Unavailable", $"The module is {state}.");
        }

        try
        {
            var value = await work(cancellationToken);
            return new ContainedResult<T>(value, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A module boundary must contain any managed exception, by design.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var failure = HandleFailure(id, ex);
            return new ContainedResult<T>(default, failure);
        }
    }

    /// <summary>Waits until no restart is in flight. Hosts and tests use it to observe the outcome of background restarts.</summary>
    /// <param name="cancellationToken">Stops the wait. The restarts keep running.</param>
    public async Task WaitForRestartsAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task[] pending;
            lock (_gate)
            {
                pending = _restarts.Values.ToArray();
            }

            if (pending.Length == 0)
            {
                return;
            }

            await Task.WhenAll(pending).WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Stops the supervisor: cancels every pending restart and waits for the restart tasks to finish. Calls made after this
    /// still run, but no new restart is scheduled.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (_gate)
        {
            _stopping = true;
            pending = _restarts.Values.ToArray();
        }

        await _shutdown.CancelAsync();
        await Task.WhenAll(pending).ContinueWith(static _ => { }, TaskScheduler.Default);
        _shutdown.Dispose();
    }

    private static ContainedResult<T> Refused<T>(string id, string kind, string message) =>
        new(default, new ModuleFailure(id, kind, message));

    private async Task StartOneAsync(string id, CancellationToken cancellationToken)
    {
#pragma warning disable CA1031 // A module boundary must contain any managed exception, by design.
        try
        {
            await _starts[id](cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            HandleFailure(id, ex);
            return;
        }
#pragma warning restore CA1031

        Settle(id);
        _ready[id].TrySetResult();
    }

    /// <summary>
    /// Starts the members of one cycle together. Each member gets <see cref="ContainmentPolicy.CycleStartTimeout"/> to return.
    /// A member that throws or times out fails alone; the others that returned are then marked healthy or degraded once every
    /// member has finished, so no member is reported degraded just because a partner was still starting.
    /// </summary>
    private async Task StartCycleAsync(List<string> members, CancellationToken cancellationToken)
    {
        if (members.Count == 0)
        {
            return;
        }

        var results = await Task.WhenAll(members.Select(id => Task.Run(() => StartCycleMemberAsync(id, cancellationToken), CancellationToken.None)));
        var succeeded = members.Where((_, i) => results[i]).ToList();
        foreach (var id in succeeded)
        {
            SetState(id, ModuleState.Healthy);
        }

        foreach (var id in succeeded)
        {
            Settle(id);
        }
    }

    private async Task<bool> StartCycleMemberAsync(string id, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
#pragma warning disable CA1031 // A module boundary must contain any managed exception, by design.
        try
        {
            await _starts[id](linked.Token).WaitAsync(_policy.CycleStartTimeout, cancellationToken);
            _ready[id].TrySetResult();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            await linked.CancelAsync();
            HandleFailure(id, new TimeoutException($"Module '{id}' was not ready within {_policy.CycleStartTimeout} while starting with its cycle."));
            return false;
        }
        catch (Exception ex)
        {
            HandleFailure(id, ex);
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>Records the failure, applies its impact, and schedules the restart. Returns without waiting for the restart.</summary>
    private ModuleFailure HandleFailure(string id, Exception ex)
    {
        var failure = new ModuleFailure(id, ex.GetType().FullName ?? ex.GetType().Name, ex.Message);
        RecordFailure(id, failure, attempt: 0);
        SetState(id, ModuleState.Failed);

        var impact = ComponentGraph.Impact(_ordered, id);
        int recoveries;
        lock (_gate)
        {
            _impacts[id] = impact;
            recoveries = _recoveries.GetValueOrDefault(id);
        }

        foreach (var degraded in impact.Degraded)
        {
            if (StateOf(degraded) == ModuleState.Healthy)
            {
                SetState(degraded, ModuleState.Degraded);
            }
        }

        if (recoveries >= _policy.MaxRecoveries)
        {
            // The flap cap is spent: this failure is final and the module stays failed.
            Raise(ModuleEventKind.RestartAbandoned, id, recoveries, failure);
        }
        else
        {
            ScheduleRestart(id);
        }

        return failure;
    }

    private void ScheduleRestart(string id)
    {
        lock (_gate)
        {
            if (_stopping || _restarts.ContainsKey(id))
            {
                return;
            }

            // The finally in RestartInBackgroundAsync takes this same lock, so the entry is in place before it can remove itself.
            _restarts[id] = Task.Run(() => RestartInBackgroundAsync(id));
        }
    }

    private async Task RestartInBackgroundAsync(string id)
    {
        try
        {
            await RecoverAsync(id, _shutdown.Token);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Disposed mid-restart: the module keeps its Restarting state and the task ends quietly.
        }
        finally
        {
            lock (_gate)
            {
                _restarts.Remove(id);
            }
        }
    }

    private async Task RecoverAsync(string id, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= _policy.MaxRestarts; attempt++)
        {
            await _delay(_policy.DelayBefore(attempt), cancellationToken);
            SetState(id, ModuleState.Restarting);
            Raise(ModuleEventKind.RestartAttempted, id, attempt, LastFailure(id));

            if (await TryStartAsync(id, attempt, cancellationToken))
            {
                lock (_gate)
                {
                    _recoveries[id] = _recoveries.GetValueOrDefault(id) + 1;
                }

                Settle(id);
                _ready[id].TrySetResult();
                ClearImpact(id);
                Raise(ModuleEventKind.RestartSucceeded, id, attempt, null);
                return;
            }
        }

        Raise(ModuleEventKind.RestartAbandoned, id, _policy.MaxRestarts, LastFailure(id));
    }

    private async Task<bool> TryStartAsync(string id, int attempt, CancellationToken cancellationToken)
    {
#pragma warning disable CA1031 // A module boundary must contain any managed exception, by design.
        try
        {
            await _starts[id](cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordFailure(id, new ModuleFailure(id, ex.GetType().FullName ?? ex.GetType().Name, ex.Message), attempt);
            SetState(id, ModuleState.Failed);
            return false;
        }
#pragma warning restore CA1031
    }

    private void RecordFailure(string id, ModuleFailure failure, int attempt)
    {
        lock (_gate)
        {
            _failures[id] = failure;
        }

        Raise(ModuleEventKind.FailureRecorded, id, attempt, failure);
    }

    private void ClearImpact(string id)
    {
        ComponentImpact? impact;
        lock (_gate)
        {
            _impacts.Remove(id, out impact);
        }

        if (impact is null)
        {
            return;
        }

        foreach (var degraded in impact.Degraded)
        {
            Settle(degraded, onlyFrom: ModuleState.Degraded);
        }
    }

    /// <summary>
    /// Sets a started module to healthy or degraded from what is down right now. The check and the write are one step under the
    /// lock, so a partner that recovers at the same moment cannot leave this module degraded for good.
    /// </summary>
    private void Settle(string id, ModuleState? onlyFrom = null)
    {
        bool changed;
        lock (_gate)
        {
            if (onlyFrom is not null && _states[id] != onlyFrom)
            {
                return;
            }

            var desired = SoftDependencyDown(id) ? ModuleState.Degraded : ModuleState.Healthy;
            changed = _states[id] != desired;
            _states[id] = desired;
        }

        if (!changed)
        {
            return;
        }

        Raise(ModuleEventKind.StateChanged, id, 0, null);

        // A soft dependant may have settled while this module was still pending (the start plan orders by hard dependencies only),
        // so it is settled again now that this module has its state. Only degraded dependants are re-checked, and only on a change,
        // so a soft cycle cannot recurse forever.
        List<string> dependants;
        lock (_gate)
        {
            dependants = _manifests.Values
                .Where(m => m.Soft.Contains(id, StringComparer.Ordinal) && _states[m.Id] == ModuleState.Degraded)
                .Select(m => m.Id)
                .ToList();
        }

        foreach (var dependant in dependants)
        {
            Settle(dependant, onlyFrom: ModuleState.Degraded);
        }
    }

    private bool SoftDependencyDown(string id)
    {
        var manifest = _manifests[id];
        lock (_gate)
        {
            // A hard dependency on a member of the module's own cycle degrades it instead of blocking it.
            return manifest.Soft.Any(dependency => IsDown(_states[dependency])) ||
                manifest.DependsOn.Any(dependency => _groupOf[dependency] == _groupOf[id] && IsDown(_states[dependency]));
        }
    }

    private void SetState(string id, ModuleState state)
    {
        bool changed;
        lock (_gate)
        {
            changed = _states[id] != state;
            _states[id] = state;
        }

        if (changed)
        {
            Raise(ModuleEventKind.StateChanged, id, 0, null);
        }
    }

    private void Raise(ModuleEventKind kind, string id, int attempt, ModuleFailure? failure)
    {
        var handler = Changed;
        if (handler is null)
        {
            return;
        }

        var evt = new ModuleEvent(kind, id, StateOf(id), attempt, failure);
        foreach (var subscriber in handler.GetInvocationList().Cast<EventHandler<ModuleEvent>>())
        {
            // A subscriber's exception is contained here: it must not reach the failing call or the restart task.
#pragma warning disable CA1031 // An observer must not break the module boundary, by design.
            try
            {
                subscriber(this, evt);
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _observerFault = ex;
                }
            }
#pragma warning restore CA1031
        }
    }

    private static bool IsDown(ModuleState state) =>
        state is ModuleState.Pending or ModuleState.Failed or ModuleState.Restarting;

    private string Known(string moduleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleId);
        if (!_manifests.ContainsKey(moduleId))
        {
            throw new ArgumentException($"Unknown module '{moduleId}'.", nameof(moduleId));
        }

        return moduleId;
    }
}
