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
}
