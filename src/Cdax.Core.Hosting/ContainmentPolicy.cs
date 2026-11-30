namespace Cdax.Core.Hosting;

/// <summary>
/// How a failed module is restarted. The delay before restart attempt <c>n</c> is <c>BaseDelay * 2^(n-1)</c>, capped at
/// <see cref="MaxDelay"/>. After <see cref="MaxRestarts"/> attempts the module stays failed.
/// </summary>
public sealed record ContainmentPolicy
{
    /// <summary>The number of restart attempts before the module is abandoned. Zero means never restart.</summary>
    public int MaxRestarts { get; init; } = 3;

    /// <summary>The delay before the first restart attempt.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest delay any single restart attempt waits.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many successful recoveries a module gets over the supervisor's lifetime. Once a module has recovered this many times,
    /// its next failure is final: no restart is scheduled and it stays failed. Zero means no automatic restart at all.
    /// </summary>
    public int MaxRecoveries { get; init; } = 5;

    /// <summary>
    /// How long each member of a cycle of mutual hard dependencies has to become ready when the cycle starts together. A member
    /// that has not returned by then is failed and restarted under the normal policy; its partners keep running, degraded.
    /// </summary>
    public TimeSpan CycleStartTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Checks the values. Called by the supervisor before it runs anything.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxRestarts);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxRecoveries);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(BaseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxDelay, BaseDelay);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(CycleStartTimeout, TimeSpan.Zero);
    }

    /// <summary>The delay to wait before restart attempt <paramref name="attempt"/> (1-based).</summary>
    public TimeSpan DelayBefore(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        var ticks = BaseDelay.Ticks * Math.Pow(2, attempt - 1);
        return ticks >= MaxDelay.Ticks ? MaxDelay : TimeSpan.FromTicks((long)ticks);
    }
}
