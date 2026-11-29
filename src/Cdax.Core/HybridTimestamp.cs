namespace Cdax.Core;

/// <summary>
/// A hybrid logical timestamp: a physical wall-clock reading in milliseconds since the Unix epoch, a logical counter that
/// orders events inside one millisecond, and the node that issued it. Ordering is by wall time, then counter, then node id,
/// so two timestamps from different machines never compare equal unless they name the same node.
/// </summary>
/// <param name="WallMilliseconds">The physical time the timestamp is anchored to, in milliseconds since the Unix epoch.</param>
/// <param name="Counter">The logical counter inside that millisecond.</param>
/// <param name="NodeId">The node that issued the timestamp. A valid identifier (see <see cref="Principal"/> rules).</param>
public readonly record struct HybridTimestamp(long WallMilliseconds, int Counter, string NodeId) : IComparable<HybridTimestamp>
{
    /// <summary>Orders by wall time, then counter, then node id (ordinal).</summary>
    public int CompareTo(HybridTimestamp other)
    {
        var byWall = WallMilliseconds.CompareTo(other.WallMilliseconds);
        if (byWall != 0)
        {
            return byWall;
        }

        var byCounter = Counter.CompareTo(other.Counter);
        return byCounter != 0 ? byCounter : string.CompareOrdinal(NodeId, other.NodeId);
    }

    /// <summary>The canonical text form: <c>wall.counter@node</c>, with the wall time as an unpadded decimal.</summary>
    public override string ToString() => WallMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "." + Counter.ToString(System.Globalization.CultureInfo.InvariantCulture) + "@" + NodeId;

    /// <summary>Less-than by <see cref="CompareTo"/>.</summary>
    public static bool operator <(HybridTimestamp left, HybridTimestamp right) => left.CompareTo(right) < 0;

    /// <summary>Greater-than by <see cref="CompareTo"/>.</summary>
    public static bool operator >(HybridTimestamp left, HybridTimestamp right) => left.CompareTo(right) > 0;

    /// <summary>Less-than-or-equal by <see cref="CompareTo"/>.</summary>
    public static bool operator <=(HybridTimestamp left, HybridTimestamp right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than-or-equal by <see cref="CompareTo"/>.</summary>
    public static bool operator >=(HybridTimestamp left, HybridTimestamp right) => left.CompareTo(right) >= 0;
}
