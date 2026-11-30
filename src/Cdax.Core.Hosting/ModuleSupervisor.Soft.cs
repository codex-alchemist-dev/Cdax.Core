using Cdax.Core;

namespace Cdax.Core.Hosting;

/// <summary>
/// Soft-dependency bookkeeping: a running module degrades while a soft target (or a hard partner in its own cycle) is down, and
/// returns to healthy when that target recovers. Every state change re-checks every running module, so a dependent that started
/// before its soft target, or whose target flapped, always ends in the state its targets justify.
/// </summary>
public sealed partial class ModuleSupervisor
{
    /// <summary>
    /// Re-evaluates every running module against the current states until nothing changes. Each pass is O(modules + edges), and a
    /// fixed point always exists: a Degraded module is not "down", so a soft cycle settles instead of oscillating.
    /// </summary>
    private void Reconcile()
    {
        for (var pass = 0; pass <= _ordered.Count; pass++)
        {
            var changedAny = false;
            foreach (var manifest in _ordered)
            {
                changedAny |= ReevaluateRunning(manifest.Id);
            }

            if (!changedAny)
            {
                return;
            }
        }
    }

    /// <summary>Sets a running module to healthy or degraded from what is down now. Returns true when its state changed.</summary>
    private bool ReevaluateRunning(string id)
    {
        bool changed;
        lock (_gate)
        {
            var current = _states[id];
            if (current is not (ModuleState.Healthy or ModuleState.Degraded))
            {
                return false;
            }

            var desired = SoftDependencyDownLocked(id) ? ModuleState.Degraded : ModuleState.Healthy;
            changed = current != desired;
            _states[id] = desired;
        }

        if (changed)
        {
            Raise(ModuleEventKind.StateChanged, id, 0, null);
        }

        return changed;
    }

    /// <summary>
    /// True when the module should be degraded: a soft target is down (absent, not running, or blocked), or a hard partner in its
    /// own cycle is down. A hard edge from outside the cycle never degrades here; it blocks, which <see cref="IsBlocked"/> reports.
    /// Caller holds <see cref="_gate"/>.
    /// </summary>
    private bool SoftDependencyDownLocked(string id)
    {
        var manifest = _manifests[id];
        foreach (var target in manifest.Soft)
        {
            if (TargetDownLocked(target))
            {
                return true;
            }
        }

        foreach (var dependency in manifest.DependsOn)
        {
            if (_groupOf[dependency] == _groupOf[id] && IsDown(_states[dependency]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A soft target is down when it is not installed, not running, or blocked by a hard dependency that is down. Absent targets
    /// degrade the dependent instead of throwing, because the manifest contract allows soft edges to name uninstalled components.
    /// Caller holds <see cref="_gate"/>.
    /// </summary>
    private bool TargetDownLocked(string target) =>
        !_states.ContainsKey(target) || IsDown(_states[target]) || BlockedLocked(target);

    /// <summary>
    /// Whether a module is blocked by a hard dependency outside its cycle that is down or itself blocked, transitively. Mirrors the
    /// impact rules in <see cref="ComponentGraph.Impact"/>. Caller holds <see cref="_gate"/>.
    /// </summary>
    private bool BlockedLocked(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(id);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var dependency in _manifests[current].DependsOn)
            {
                if (_groupOf[dependency] == _groupOf[current])
                {
                    continue;
                }

                if (IsDown(_states[dependency]))
                {
                    return true;
                }

                if (seen.Add(dependency))
                {
                    pending.Push(dependency);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A short, human-readable reason for the module's current state, for health views. A degraded module names each soft
    /// dependency that is down and why; a failed or restarting one repeats its last failure message.
    /// </summary>
    /// <exception cref="ArgumentException">The id is not a module this supervisor runs.</exception>
    public string HealthReasonOf(string moduleId)
    {
        var id = Known(moduleId);
        lock (_gate)
        {
            switch (_states[id])
            {
                case ModuleState.Healthy:
                    return "Healthy.";
                case ModuleState.Pending:
                    return BlockedLocked(id) ? "Not started: a hard dependency is down." : "Not started yet.";
                case ModuleState.Failed:
                case ModuleState.Restarting:
                    var failure = _failures.GetValueOrDefault(id);
                    return failure is null
                        ? $"{_states[id]}."
                        : $"{_states[id]}: {failure.Message}";
                default:
                    return "Degraded: " + string.Join(", ", DescribeDownLocked(id)) + ".";
            }
        }
    }

    /// <summary>Lists each soft target or cycle partner that is down, with its state or the reason it is absent. Caller holds the gate.</summary>
    private IEnumerable<string> DescribeDownLocked(string id)
    {
        var manifest = _manifests[id];
        foreach (var target in manifest.Soft.Order(StringComparer.Ordinal))
        {
            if (!_states.TryGetValue(target, out var state))
            {
                yield return $"soft dependency '{target}' is not installed";
            }
            else if (IsDown(state))
            {
                yield return $"soft dependency '{target}' is {state}";
            }
            else if (BlockedLocked(target))
            {
                yield return $"soft dependency '{target}' is blocked by a hard dependency";
            }
        }

        foreach (var dependency in manifest.DependsOn.Order(StringComparer.Ordinal))
        {
            if (_groupOf[dependency] == _groupOf[id] && IsDown(_states[dependency]))
            {
                yield return $"cycle partner '{dependency}' is {_states[dependency]}";
            }
        }
    }
}
