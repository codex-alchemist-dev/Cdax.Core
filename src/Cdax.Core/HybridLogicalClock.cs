namespace Cdax.Core;

/// <summary>
/// A hybrid logical clock (Kulkarni et al.). It issues timestamps that respect causality across machines whose wall clocks
/// may disagree. Physical time is supplied by the caller, so the clock holds no hidden time source and tests stay deterministic.
/// </summary>
/// <remarks>
/// Use <see cref="Now"/> for a local event and <see cref="TryReceive"/> when a timestamp arrives from another node. A remote
/// timestamp further ahead of local physical time than the configured maximum drift is refused, so one machine with a wrong
/// clock cannot push every other node's time forward. The clock is thread-safe.
/// </remarks>
public sealed class HybridLogicalClock
{
    private readonly object _gate = new();
    private readonly long _maxDriftMilliseconds;
    private long _wall;
    private int _counter;

    /// <summary>Creates a clock for one node.</summary>
    /// <param name="nodeId">The node identifier stamped on every timestamp. A valid identifier (see <see cref="Principal"/> rules).</param>
    /// <param name="maxDrift">The largest amount a remote timestamp may lead local physical time before it is refused.</param>
    /// <exception cref="ArgumentException">The node id is not a valid identifier.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDrift"/> is negative.</exception>
    public HybridLogicalClock(string nodeId, TimeSpan maxDrift)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        if (!TextForm.IsValidSegment(nodeId))
        {
            throw new ArgumentException("A node id is 1 to 128 characters with no control characters, whitespace, ':' or '/'.", nameof(nodeId));
        }

        if (maxDrift < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDrift), "The maximum drift cannot be negative.");
        }

        NodeId = nodeId;
        _maxDriftMilliseconds = (long)maxDrift.TotalMilliseconds;
    }

    /// <summary>The node identifier stamped on every timestamp this clock issues.</summary>
    public string NodeId { get; }

    /// <summary>Issues a timestamp for a local event.</summary>
    /// <param name="physicalMilliseconds">The current local wall-clock reading, in milliseconds since the Unix epoch.</param>
    public HybridTimestamp Now(long physicalMilliseconds)
    {
        lock (_gate)
        {
            if (physicalMilliseconds > _wall)
            {
                _wall = physicalMilliseconds;
                _counter = 0;
            }
            else
            {
                _counter++;
            }

            return new HybridTimestamp(_wall, _counter, NodeId);
        }
    }

    /// <summary>
    /// Merges a timestamp received from another node and returns a timestamp for the receipt, which orders after both.
    /// Returns <see langword="false"/> and leaves the clock unchanged when the remote timestamp leads
    /// <paramref name="physicalMilliseconds"/> by more than the maximum drift.
    /// </summary>
    /// <param name="remote">The timestamp received.</param>
    /// <param name="physicalMilliseconds">The current local wall-clock reading, in milliseconds since the Unix epoch.</param>
    /// <param name="stamped">The receipt timestamp when the method returns <see langword="true"/>; otherwise the default value.</param>
    public bool TryReceive(HybridTimestamp remote, long physicalMilliseconds, out HybridTimestamp stamped)
    {
        lock (_gate)
        {
            if (remote.WallMilliseconds - physicalMilliseconds > _maxDriftMilliseconds)
            {
                stamped = default;
                return false;
            }

            var previousWall = _wall;
            var newWall = Math.Max(previousWall, Math.Max(remote.WallMilliseconds, physicalMilliseconds));

            if (newWall == previousWall && newWall == remote.WallMilliseconds)
            {
                _counter = Math.Max(_counter, remote.Counter) + 1;
            }
            else if (newWall == previousWall)
            {
                _counter++;
            }
            else if (newWall == remote.WallMilliseconds)
            {
                _counter = remote.Counter + 1;
            }
            else
            {
                _counter = 0;
            }

            _wall = newWall;
            stamped = new HybridTimestamp(_wall, _counter, NodeId);
            return true;
        }
    }
}
