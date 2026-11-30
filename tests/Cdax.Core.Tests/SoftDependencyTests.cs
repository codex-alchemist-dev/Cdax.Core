using Cdax.Core;
using Cdax.Core.Hosting;

namespace Cdax.Core.Tests;

public sealed class SoftDependencyTests
{
    private static ComponentManifest M(string id, string[]? dependsOn = null, string[]? soft = null) =>
        new(id, "1.0.0", ComponentKind.Feature, dependsOn ?? [], [], soft);

    private static ModuleEntry Ok(string id, string[]? dependsOn = null, string[]? soft = null) =>
        new(M(id, dependsOn, soft), _ => Task.CompletedTask);

    private static ContainmentPolicy Policy(int maxRestarts = 0) => new() { MaxRestarts = maxRestarts };

    private static Task NoWait(TimeSpan duration, CancellationToken cancellationToken) => Task.CompletedTask;

    [Fact]
    public async Task Dependent_starts_after_its_soft_target_when_the_order_allows_it()
    {
        var supervisor = new ModuleSupervisor([Ok("a", soft: ["b"]), Ok("b")], Policy(), NoWait);

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["b", "a"], report.Started);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
    }

    [Fact]
    public async Task Soft_cycle_starts_and_ends_healthy_without_failing_the_start()
    {
        var supervisor = new ModuleSupervisor([Ok("a", soft: ["b"]), Ok("b", soft: ["a"])], Policy(), NoWait);

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Empty(report.Failed);
        Assert.Empty(report.Blocked);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
    }

    [Fact]
    public async Task Dependent_degrades_while_its_soft_target_is_down_and_recovers_when_it_returns()
    {
        var attempts = 0;
        var supervisor = new ModuleSupervisor(
            [
                Ok("a", soft: ["b"]),
                new ModuleEntry(M("b"), _ =>
                {
                    if (Interlocked.Increment(ref attempts) == 1)
                    {
                        throw new InvalidOperationException("first start fails");
                    }

                    return Task.CompletedTask;
                }),
            ],
            Policy(maxRestarts: 1),
            NoWait);

        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("a"));
        Assert.Contains("soft dependency 'b' is Failed", supervisor.HealthReasonOf("a"));

        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal("Healthy.", supervisor.HealthReasonOf("a"));
    }

    [Fact]
    public async Task Absent_soft_target_degrades_the_dependent_without_throwing()
    {
        var supervisor = new ModuleSupervisor([Ok("a", soft: ["ghost"])], Policy(), NoWait);

        var report = await supervisor.StartAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], report.Started);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("a"));
        Assert.Equal("Degraded: soft dependency 'ghost' is not installed.", supervisor.HealthReasonOf("a"));
    }

    [Fact]
    public async Task Degraded_dependent_tracks_a_soft_target_that_flaps_on_every_cycle()
    {
        var supervisor = new ModuleSupervisor(
            [Ok("a", soft: ["b"]), Ok("b")],
            new ContainmentPolicy { MaxRestarts = 1, MaxRecoveries = 5 },
            NoWait);
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));

        for (var cycle = 0; cycle < 3; cycle++)
        {
            var failed = await supervisor.InvokeAsync<int>(
                "b",
                _ => throw new InvalidOperationException("boom " + cycle),
                TestContext.Current.CancellationToken);
            Assert.False(failed.Ok);
            Assert.Equal(ModuleState.Degraded, supervisor.StateOf("a"));

            await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);
            Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
            Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        }
    }

    [Fact]
    public async Task Hard_partners_in_one_cycle_degrade_each_other_and_recover()
    {
        var supervisor = new ModuleSupervisor(
            [Ok("a", dependsOn: ["b"]), Ok("b", dependsOn: ["a"])],
            new ContainmentPolicy { MaxRestarts = 1, MaxRecoveries = 5 },
            NoWait);
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));

        await supervisor.InvokeAsync<int>("b", _ => throw new InvalidOperationException("boom"), TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("a"));

        await supervisor.WaitForRestartsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("a"));
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("b"));
    }

    [Fact]
    public async Task Dependent_of_a_blocked_module_degrades_through_its_soft_edge()
    {
        // b hard-depends on a, so when a fails b is blocked (state unchanged), and c, which softly depends on b, degrades.
        var supervisor = new ModuleSupervisor(
            [Ok("a"), Ok("b", dependsOn: ["a"]), Ok("c", soft: ["b"])],
            new ContainmentPolicy { MaxRestarts = 0 },
            NoWait);
        await supervisor.StartAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModuleState.Healthy, supervisor.StateOf("c"));

        await supervisor.InvokeAsync<int>("a", _ => throw new InvalidOperationException("boom"), TestContext.Current.CancellationToken);

        Assert.Equal(ModuleState.Degraded, supervisor.StateOf("c"));
        Assert.Contains("soft dependency 'b' is blocked", supervisor.HealthReasonOf("c"));
    }
}
