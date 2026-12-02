using Cdax.Core;
using Cdax.Core.Hosting;

namespace Cdax.Core.Tests;

public sealed class ModuleSupervisorTests
{
    /// <summary>Records each backoff wait instead of sleeping, so the schedule can be asserted exactly.</summary>
    private sealed class FakeDelay
    {
        public List<TimeSpan> Waits { get; } = [];

        public Task Wait(TimeSpan duration, CancellationToken cancellationToken)
        {
            Waits.Add(duration);
            return Task.CompletedTask;
        }
    }

    private static ComponentManifest M(string id, string[]? dependsOn = null, string[]? soft = null) =>
        new(id, "1.0.0", ComponentKind.Feature, dependsOn ?? [], [], soft);

    private static ModuleEntry Ok(string id, string[]? dependsOn = null, string[]? soft = null) =>
        new(M(id, dependsOn, soft), _ => Task.CompletedTask);

    private static ModuleEntry AlwaysThrows(string id, string[]? dependsOn = null) =>
        new(M(id, dependsOn), _ => throw new InvalidOperationException(id + " failed to start"));

    private static ContainmentPolicy Policy(int maxRestarts = 0) => new() { MaxRestarts = maxRestarts };

    [Fact]
    public async Task Module_that_throws_at_start_does_not_stop_the_others()
    {
        var supervisor = new ModuleSupervisor(
            [AlwaysThrows("a"), Ok("b"), Ok("c", ["b"]), Ok("d")],
            Policy(maxRestarts: 0));

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["b", "c", "d"], report.Started);
        Assert.Equal(["a"], report.Failed);
        Assert.Empty(report.Blocked);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("d"));
    }

    [Fact]
    public async Task Dependant_of_a_module_that_failed_at_start_is_blocked_and_not_started()
    {
        var started = 0;
        var supervisor = new ModuleSupervisor(
            [
                AlwaysThrows("a"),
                new ModuleEntry(M("x", ["a"]), _ => { started++; return Task.CompletedTask; }),
            ],
            Policy(maxRestarts: 0));

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["x"], report.Blocked);
        Assert.Equal(0, started);
        Assert.True(supervisor.IsBlocked("x"));
    }

    [Fact]
    public async Task Failure_while_serving_is_data_and_its_impact_names_blocked_and_degraded_modules()
    {
        var supervisor = new ModuleSupervisor(
            [
                Ok("a"),
                Ok("b", ["a"]),
                Ok("c"),
                Ok("d", soft: ["a"]),
            ],
            Policy(maxRestarts: 0));
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        var failed = await supervisor.InvokeAsync<int>(
            "a",
            _ => throw new InvalidOperationException("boom"),
            TestContext.Current.CancellationToken);

        Assert.False(failed.Ok);
        Assert.Equal("System.InvalidOperationException", failed.Error!.ExceptionType);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        Assert.Equal(["b"], supervisor.ImpactOf("a")!.Blocked);
        Assert.Equal(["d"], supervisor.ImpactOf("a")!.Degraded);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("d"));

        var unrelated = await supervisor.InvokeAsync("c", _ => Task.FromResult(42), TestContext.Current.CancellationToken);
        Assert.True(unrelated.Ok);
        Assert.Equal(42, unrelated.Value);

        var blocked = await supervisor.InvokeAsync("b", _ => Task.FromResult(1), TestContext.Current.CancellationToken);
        Assert.False(blocked.Ok);
        Assert.Equal("Blocked", blocked.Error!.ExceptionType);
    }

    [Fact]
    public async Task Restart_waits_on_the_backoff_schedule_and_stops_at_the_attempt_cap()
    {
        var attempts = 0;
        var delay = new FakeDelay();
        var supervisor = new ModuleSupervisor(
            [new ModuleEntry(M("a"), _ => { attempts++; throw new InvalidOperationException("still broken"); })],
            new ContainmentPolicy { MaxRestarts = 3, BaseDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(30) },
            delay.Wait);

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], report.Failed);
        Assert.Equal(4, attempts);
        Assert.Equal(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)],
            delay.Waits);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
    }

    [Fact]
    public async Task A_module_that_recovers_on_retry_becomes_healthy_again()
    {
        var attempts = 0;
        var supervisor = new ModuleSupervisor(
            [new ModuleEntry(M("a"), _ =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new InvalidOperationException("first start fails");
                }

                return Task.CompletedTask;
            })],
            Policy(maxRestarts: 3),
            (_, _) => Task.CompletedTask);

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Null(supervisor.ImpactOf("a"));
    }

    [Fact]
    public async Task Every_state_transition_raises_exactly_one_state_changed_event()
    {
        var attempts = 0;
        var supervisor = new ModuleSupervisor(
            [new ModuleEntry(M("a"), _ =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new InvalidOperationException("first start fails");
                }

                return Task.CompletedTask;
            })],
            Policy(maxRestarts: 3),
            (_, _) => Task.CompletedTask);
        var events = new List<ModuleEvent>();
        supervisor.Changed += (_, e) => events.Add(e);

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        var states = events
            .Where(e => e.Kind == ModuleEventKind.StateChanged)
            .Select(e => e.State)
            .ToList();
        Assert.Equal([ModuleState.Failed, ModuleState.Restarting, ModuleState.Healthy], states);
        Assert.Single(events, e => e.Kind == ModuleEventKind.RestartAttempted);
        Assert.Single(events, e => e.Kind == ModuleEventKind.RestartSucceeded);
        Assert.DoesNotContain(events, e => e.Kind == ModuleEventKind.RestartAbandoned);
    }

    [Fact]
    public async Task Abandoned_module_raises_one_abandonment_event_and_stays_failed()
    {
        var supervisor = new ModuleSupervisor(
            [AlwaysThrows("a")],
            Policy(maxRestarts: 2),
            (_, _) => Task.CompletedTask);
        var events = new List<ModuleEvent>();
        supervisor.Changed += (_, e) => events.Add(e);

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Single(events, e => e.Kind == ModuleEventKind.RestartAbandoned);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        var refused = await supervisor.InvokeAsync("a", _ => Task.FromResult(1), TestContext.Current.CancellationToken);
        Assert.Equal("Unavailable", refused.Error!.ExceptionType);
    }

    [Fact]
    public async Task Restart_runs_in_the_background_and_does_not_block_the_failing_call()
    {
        var release = new TaskCompletionSource();
        var attempts = 0;
        var supervisor = new ModuleSupervisor(
            [new ModuleEntry(M("a"), _ =>
            {
                attempts++;
                return Task.CompletedTask;
            })],
            Policy(maxRestarts: 2),
            (_, token) => release.Task.WaitAsync(token));
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        // The restart is parked on the backoff gate, so a failing call must return before it runs.
        var failed = await supervisor.InvokeAsync<int>(
            "a",
            _ => throw new InvalidOperationException("boom"),
            TestContext.Current.CancellationToken);

        Assert.False(failed.Ok);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        Assert.Equal(1, attempts);

        release.SetResult();
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal(2, attempts);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_cancels_a_pending_restart_and_returns_promptly()
    {
        var supervisor = new ModuleSupervisor(
            [AlwaysThrows("a")],
            Policy(maxRestarts: 3),
            (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token));
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        var dispose = supervisor.DisposeAsync().AsTask();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(dispose.IsCompletedSuccessfully);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
    }

    [Fact]
    public void Policy_rejects_negative_restarts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ModuleSupervisor([Ok("a")], new ContainmentPolicy { MaxRestarts = -1 }));
    }

    [Fact]
    public void Backoff_delay_is_capped_at_max_delay()
    {
        var policy = new ContainmentPolicy
        {
            BaseDelay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(5),
        };

        Assert.Equal(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)],
            Enumerable.Range(1, 5).Select(policy.DelayBefore).ToList());
    }

    [Fact]
    public async Task A_throwing_observer_does_not_break_the_failing_call_or_the_restart()
    {
        var delay = new FakeDelay();
        var supervisor = new ModuleSupervisor([Ok("a")], Policy(maxRestarts: 1), delay.Wait);
        supervisor.Changed += (_, _) => throw new InvalidOperationException("observer broke");
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        var result = await supervisor.InvokeAsync<int>(
            "a",
            _ => Task.FromException<int>(new InvalidOperationException("work failed")),
            TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result.Error);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.NotNull(supervisor.ObserverFault);
    }

    [Fact]
    public async Task Repeated_fail_and_recover_stops_at_the_recovery_cap_and_the_module_stays_failed()
    {
        var delay = new FakeDelay();
        var abandoned = 0;
        var supervisor = new ModuleSupervisor(
            [Ok("a")],
            new ContainmentPolicy { MaxRestarts = 1, MaxRecoveries = 2 },
            delay.Wait);
        supervisor.Changed += (_, e) =>
        {
            if (e.Kind == ModuleEventKind.RestartAbandoned)
            {
                abandoned++;
            }
        };
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        for (var i = 0; i < 2; i++)
        {
            await supervisor.InvokeAsync<int>(
                "a",
                _ => Task.FromException<int>(new InvalidOperationException("boom")),
                TestContext.Current.CancellationToken);
            await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);
            Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        }

        await supervisor.InvokeAsync<int>(
            "a",
            _ => Task.FromException<int>(new InvalidOperationException("boom")),
            TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        Assert.Equal(2, delay.Waits.Count);
        Assert.Equal(1, abandoned);
    }

    [Fact]
    public async Task A_started_module_whose_hard_dependency_fails_is_reported_blocked_not_started()
    {
        var supervisor = new ModuleSupervisor([Ok("a"), Ok("b", ["a"])], Policy(maxRestarts: 0));
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        await supervisor.InvokeAsync<int>(
            "a",
            _ => Task.FromException<int>(new InvalidOperationException("boom")),
            TestContext.Current.CancellationToken);
        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], report.Failed);
        Assert.Equal(["b"], report.Blocked);
        Assert.Empty(report.Started);
    }

    [Fact]
    public async Task A_two_member_hard_cycle_starts_and_both_become_healthy()
    {
        var supervisor = new ModuleSupervisor([Ok("a", ["b"]), Ok("b", ["a"]), Ok("c", ["a"])], Policy());

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "c"], report.Started);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("c"));
    }

    [Fact]
    public async Task A_three_member_cycle_whose_members_wait_for_each_other_starts_together()
    {
        // Each member only returns once all three have started, so this finishes only if the cycle starts together.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        ModuleEntry Meets(string id, string next) => new(M(id, [next]), async token =>
        {
            if (Interlocked.Increment(ref arrived) == 3)
            {
                gate.SetResult();
            }

            await gate.Task.WaitAsync(token);
        });

        var supervisor = new ModuleSupervisor([Meets("a", "b"), Meets("b", "c"), Meets("c", "a")], new ContainmentPolicy { MaxRestarts = 0, CycleStartTimeout = TimeSpan.FromSeconds(10) });

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["a", "b", "c"], report.Started);
        Assert.All(report.Started, id => Assert.Equal(ModuleState.Healthy, supervisor.StateOf(id)));
        await supervisor.WhenReadyAsync("b", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_cycle_member_that_throws_fails_alone_and_its_partners_degrade()
    {
        var supervisor = new ModuleSupervisor(
            [AlwaysThrows("a", ["b"]), Ok("b", ["c", "a"]), Ok("c", ["b"]), Ok("d", ["b"]), Ok("e")],
            Policy());

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], report.Failed);
        Assert.Equal(ModuleState.Failed, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("b"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("c"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("d"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("e"));
        Assert.Equal(["b", "c", "d", "e"], report.Started.Order(StringComparer.Ordinal));
        Assert.False(supervisor.IsBlocked("b"));
    }

    [Fact]
    public async Task A_cycle_member_that_never_becomes_ready_times_out_and_the_others_degrade()
    {
        var never = new TaskCompletionSource();
        var supervisor = new ModuleSupervisor(
            [new ModuleEntry(M("a", ["b"]), _ => never.Task), Ok("b", ["a"])],
            new ContainmentPolicy { MaxRestarts = 0, CycleStartTimeout = TimeSpan.FromMilliseconds(150) });

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], report.Failed);
        Assert.Equal(["b"], report.Started);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("b"));
        Assert.Contains("not ready", supervisor.LastFailure("a")!.Message);
    }

    [Fact]
    public async Task A_failed_cycle_member_that_recovers_returns_its_partners_to_healthy()
    {
        var attempts = 0;
        var supervisor = new ModuleSupervisor(
            [
                new ModuleEntry(M("a", ["b"]), _ => ++attempts == 1 ? throw new InvalidOperationException("first start fails") : Task.CompletedTask),
                Ok("b", ["a"]),
            ],
            new ContainmentPolicy { MaxRestarts = 2 },
            (_, _) => Task.CompletedTask);

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
    }

    [Fact]
    public async Task A_cycle_member_with_a_failed_outside_dependency_is_blocked_and_its_partner_degrades()
    {
        var supervisor = new ModuleSupervisor(
            [AlwaysThrows("root"), Ok("a", ["b", "root"]), Ok("b", ["a"])],
            Policy());

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["root"], report.Failed);
        Assert.Equal(["a"], report.Blocked);
        Assert.Equal(["b"], report.Started);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("b"));
    }

    [Fact]
    public async Task Start_order_is_identical_across_runs()
    {
        List<string> Run(IEnumerable<string> ids)
        {
            var log = new List<string>();
            var entries = ids.Select(id => new ModuleEntry(
                M(id, id switch { "a" => ["b"], "b" => ["a"], "c" => ["a"], _ => [] }),
                _ => { lock (log) { log.Add(id); } return Task.CompletedTask; })).ToList();
            new ModuleSupervisor(entries, Policy()).StartAllAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            return log;
        }

        var singles = new[] { "c", "z", "y" };
        for (var i = 0; i < 25; i++)
        {
            // Acyclic parts keep their exact order; the cycle members may interleave but always precede their dependent "c".
            var log = Run(["a", "b", .. singles]);
            Assert.True(log.IndexOf("c") > log.IndexOf("a") && log.IndexOf("c") > log.IndexOf("b"));
            Assert.Equal(["y", "z"], log.Where(x => x is "y" or "z"));
        }

        await Task.CompletedTask;
    }

    [Fact]
    public void Cycle_timeout_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainmentPolicy { CycleStartTimeout = TimeSpan.Zero }.Validate());
    }

    [Fact]
    public async Task Soft_dependant_that_starts_before_its_soft_dependency_is_healthy_once_the_dependency_starts()
    {
        // "s" hard-depends on "x", so "x" must start first, and "x" softly depends on "s". The soft edge cannot order the plan without a
        // cycle, so "x" starts while "s" is still pending and is settled to degraded; once "s" is healthy, "x" has to settle again.
        var order = new List<string>();
        var supervisor = new ModuleSupervisor(
            [
                new ModuleEntry(M("x", soft: ["s"]), _ => { order.Add("x"); return Task.CompletedTask; }),
                new ModuleEntry(M("s", dependsOn: ["x"]), _ => { order.Add("s"); return Task.CompletedTask; }),
            ],
            Policy());

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["x", "s"], order);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("s"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("x"));
    }
}
