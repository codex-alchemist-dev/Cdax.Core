namespace Cdax.Core;

/// <summary>
/// Components that start together: one component, or the members of a cycle of mutual hard dependencies.
/// Returned by <see cref="ComponentGraph.Plan"/>.
/// </summary>
/// <param name="Manifests">The members' manifests, ordered by id. Never empty.</param>
public sealed record StartGroup(IReadOnlyList<ComponentManifest> Manifests)
{
    /// <summary>True when the group is a cycle: two or more components that hard-depend on each other, directly or through others.</summary>
    public bool IsCycle => Manifests.Count > 1;

    /// <summary>The member ids, ordered.</summary>
    public IEnumerable<string> Ids => Manifests.Select(m => m.Id);
}
