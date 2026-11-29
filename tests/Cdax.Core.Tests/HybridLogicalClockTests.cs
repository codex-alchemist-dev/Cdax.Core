namespace Cdax.Core.Tests;

public sealed class HybridLogicalClockTests
{
    private static HybridLogicalClock Clock(string node = "node-a", long maxDriftMs = 1000) =>
        new(node, TimeSpan.FromMilliseconds(maxDriftMs));

    [Fact]
    public void Now_uses_the_physical_time_when_it_moves_forward()
    {
        var clock = Clock();

        var first = clock.Now(1_000);
        var second = clock.Now(1_005);

        Assert.Equal(new HybridTimestamp(1_000, 0, "node-a"), first);
        Assert.Equal(new HybridTimestamp(1_005, 0, "node-a"), second);
    }

    [Fact]
    public void Now_increments_the_counter_when_the_physical_time_stands_still_or_goes_back()
    {
        var clock = Clock();

        var first = clock.Now(2_000);
        var second = clock.Now(2_000);
        var third = clock.Now(1_500);

        Assert.Equal(0, first.Counter);
        Assert.Equal(1, second.Counter);
        Assert.Equal(2, third.Counter);
        Assert.True(first < second && second < third);
    }

    [Fact]
    public void Receive_orders_after_both_the_remote_timestamp_and_local_history()
    {
        var clock = Clock();
        clock.Now(1_000);
        var remote = new HybridTimestamp(1_200, 4, "node-b");

        var accepted = clock.TryReceive(remote, 1_100, out var stamped);

        Assert.True(accepted);
        Assert.True(stamped > remote);
        Assert.Equal(new HybridTimestamp(1_200, 5, "node-a"), stamped);
    }

    [Fact]
    public void Receive_with_a_remote_timestamp_behind_local_time_keeps_local_order()
    {
        var clock = Clock();
        var before = clock.Now(3_000);

        var accepted = clock.TryReceive(new HybridTimestamp(2_000, 9, "node-b"), 3_000, out var stamped);

        Assert.True(accepted);
        Assert.True(stamped > before);
        Assert.Equal(1, stamped.Counter);
    }

    [Fact]
    public void Receive_refuses_a_remote_clock_further_ahead_than_the_allowed_drift()
    {
        var clock = Clock(maxDriftMs: 1000);
        var before = clock.Now(5_000);

        var accepted = clock.TryReceive(new HybridTimestamp(6_001, 0, "node-b"), 5_000, out var stamped);

        Assert.False(accepted);
        Assert.Equal(default, stamped);
        Assert.Equal(new HybridTimestamp(5_000, 1, "node-a"), clock.Now(5_000));
        Assert.True(clock.Now(5_000) > before);
    }

    [Fact]
    public void Receive_accepts_a_remote_clock_exactly_at_the_drift_limit()
    {
        var clock = Clock(maxDriftMs: 1000);

        Assert.True(clock.TryReceive(new HybridTimestamp(6_000, 0, "node-b"), 5_000, out _));
    }

    [Fact]
    public void Clock_rejects_an_invalid_node_id_and_a_negative_drift()
    {
        Assert.Throws<ArgumentException>(() => new HybridLogicalClock("bad:id", TimeSpan.Zero));
        Assert.Throws<ArgumentException>(() => new HybridLogicalClock("", TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HybridLogicalClock("node-a", TimeSpan.FromMilliseconds(-1)));
    }

    [Fact]
    public void Timestamps_from_different_nodes_with_equal_time_order_by_node()
    {
        var a = new HybridTimestamp(10, 0, "alpha");
        var b = new HybridTimestamp(10, 0, "beta");

        Assert.True(a < b);
        Assert.Equal("10.0@alpha", a.ToString());
    }
}
