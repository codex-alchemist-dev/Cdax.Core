using System.Text.RegularExpressions;

namespace Cdax.Core;

/// <summary>Validates and orders component manifests: checks ids and edges, then sorts them into start order.</summary>
public static partial class ComponentGraph
{
    private const int _maxIdLength = 64;

    /// <summary>
    /// Checks ids and self and unknown dependencies. Returns the manifests in dependency order, ties broken by id, so the order
    /// is the same on every start. Hard edges may form cycles: the members of a cycle are listed together, ordered by id. Use
    /// <see cref="Plan"/> to see which components start together.
    /// </summary>
    /// <exception cref="ComponentGraphException">The graph cannot start. The message names the components involved.</exception>
    public static IReadOnlyList<ComponentManifest> Order(IEnumerable<ComponentManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(manifests);

        var byId = new Dictionary<string, ComponentManifest>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            CheckShape(manifest);
            if (!byId.TryAdd(manifest.Id, manifest))
            {
                throw new ComponentGraphException($"Duplicate component id '{manifest.Id}'.");
            }
        }

        foreach (var manifest in byId.Values)
        {
            foreach (var dependency in manifest.DependsOn)
            {
                if (dependency == manifest.Id)
                {
                    throw new ComponentGraphException($"Component '{manifest.Id}' depends on itself.");
                }

                if (!byId.ContainsKey(dependency))
                {
                    throw new ComponentGraphException($"Component '{manifest.Id}' depends on unknown component '{dependency}'.");
                }
            }

            foreach (var soft in manifest.Soft)
            {
                if (soft == manifest.Id)
                {
                    throw new ComponentGraphException($"Component '{manifest.Id}' softly depends on itself.");
                }
            }
        }

        foreach (var manifest in byId.Values)
        {
            if (!manifest.EnabledByDefault && manifest.Kind == ComponentKind.Kernel)
            {
                throw new ComponentGraphException($"Kernel component '{manifest.Id}' cannot set enabledByDefault to false.");
            }

            // A default-on component that hard-depends on an optional one would fail the start with the shipped defaults.
            if (manifest.EnabledByDefault)
            {
                var optional = manifest.DependsOn.Where(d => !byId[d].EnabledByDefault).Order(StringComparer.Ordinal).ToList();
                if (optional.Count > 0)
                {
                    throw new ComponentGraphException(
                        $"Component '{manifest.Id}' is enabled by default but depends on optional component(s): {string.Join(", ", optional)}. " +
                        "Make the dependency default-on or the dependent optional too.");
                }
            }
        }

        return Flatten(Components(byId));
    }

    /// <summary>
    /// Groups the components into start groups: the strongly connected components of the hard graph, ordered so every group
    /// comes after the groups it depends on. A group of one is an ordinary component. A group of several is a cycle of mutual
    /// hard dependencies, which start together. Members are ordered by id, and groups with no order between them are ordered by
    /// their smallest member id, so the plan is the same on every start.
    /// </summary>
    /// <exception cref="ComponentGraphException">The graph is invalid (duplicate, self or unknown dependency, or an optional default-on target).</exception>
    public static IReadOnlyList<StartGroup> Plan(IEnumerable<ComponentManifest> manifests)
    {
        var ordered = Order(manifests);
        return Components(ordered.ToDictionary(m => m.Id, StringComparer.Ordinal));
    }

    // Ids are lowercase kebab-case segments joined by dots (ComponentManifest.MigrationNamespace relies on it) and the lists are never null:
    // a bad manifest is a graph error that names the component, not a NullReferenceException or a path-shaped id.
    private static void CheckShape(ComponentManifest manifest)
    {
        if (manifest.Id is null || manifest.Id.Length > _maxIdLength || !IdPattern().IsMatch(manifest.Id))
        {
            throw new ComponentGraphException($"Component id '{manifest.Id}' is not lowercase kebab-case segments joined by dots, of up to {_maxIdLength} characters.");
        }

        if (manifest.DependsOn is null || manifest.DependsOn.Any(d => d is null) || manifest.Provides is null
            || (manifest.SoftDependsOn?.Any(d => d is null) ?? false))
        {
            throw new ComponentGraphException($"Component '{manifest.Id}' has a null dependency list or entry.");
        }
    }

    // \z, not $: in .NET '$' also matches before a trailing newline.
    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*(\\.[a-z][a-z0-9]*(-[a-z0-9]+)*)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private static List<ComponentManifest> Flatten(IReadOnlyList<StartGroup> groups)
    {
        var ordered = new List<ComponentManifest>();
        foreach (var group in groups)
        {
            ordered.AddRange(group.Manifests);
        }

        return ordered;
    }

    /// <summary>
    /// Tarjan's algorithm, run without recursion so a long dependency chain cannot overflow the stack, then a Kahn pass over the
    /// condensed graph. Hard edges decide what may start first; soft edges only break ties among groups that may start (see the Kahn pass).
    /// </summary>
    private static List<StartGroup> Components(Dictionary<string, ComponentManifest> byId)
    {
        var ids = byId.Keys.Order(StringComparer.Ordinal).ToList();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var componentOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var members = new List<List<string>>();
        var counter = 0;

        foreach (var root in ids)
        {
            if (index.ContainsKey(root))
            {
                continue;
            }

            var work = new Stack<(string Id, int Next)>();
            work.Push((root, 0));
            index[root] = low[root] = counter++;
            stack.Push(root);
            onStack.Add(root);

            while (work.Count > 0)
            {
                var (id, next) = work.Pop();
                var dependsOn = byId[id].DependsOn;
                if (next < dependsOn.Count)
                {
                    work.Push((id, next + 1));
                    var target = dependsOn[next];
                    if (!index.TryGetValue(target, out var targetIndex))
                    {
                        index[target] = low[target] = counter++;
                        stack.Push(target);
                        onStack.Add(target);
                        work.Push((target, 0));
                    }
                    else if (onStack.Contains(target))
                    {
                        low[id] = Math.Min(low[id], targetIndex);
                    }

                    continue;
                }

                if (low[id] == index[id])
                {
                    var component = new List<string>();
                    string member;
                    do
                    {
                        member = stack.Pop();
                        onStack.Remove(member);
                        componentOf[member] = members.Count;
                        component.Add(member);
                    }
                    while (member != id);

                    component.Sort(StringComparer.Ordinal);
                    members.Add(component);
                }

                if (work.Count > 0)
                {
                    var parent = work.Peek().Id;
                    low[parent] = Math.Min(low[parent], low[id]);
                }
            }
        }

        // Kahn over the condensed graph. A group waits for every other group it hard-depends on. Soft edges are a preference only:
        // among the groups whose hard waits are met, one whose soft targets are already placed goes first, and otherwise the
        // smallest member id goes. A soft cycle therefore never blocks, and an absent soft target is ignored here.
        var waitingOn = members.Select(_ => new HashSet<int>()).ToList();
        var preferAfter = members.Select(_ => new HashSet<int>()).ToList();
        foreach (var (id, manifest) in byId)
        {
            foreach (var dependency in manifest.DependsOn)
            {
                if (componentOf[dependency] != componentOf[id])
                {
                    waitingOn[componentOf[id]].Add(componentOf[dependency]);
                }
            }

            foreach (var soft in manifest.Soft)
            {
                if (byId.ContainsKey(soft) && componentOf[soft] != componentOf[id])
                {
                    preferAfter[componentOf[id]].Add(componentOf[soft]);
                }
            }
        }

        var remaining = Enumerable.Range(0, members.Count).OrderBy(i => members[i][0], StringComparer.Ordinal).ToList();
        var placed = new HashSet<int>();
        var groups = new List<StartGroup>(members.Count);
        while (remaining.Count > 0)
        {
            var ready = remaining.Where(i => waitingOn[i].All(placed.Contains)).ToList();
            var next = ready.FirstOrDefault(i => preferAfter[i].All(placed.Contains), ready[0]);
            remaining.Remove(next);
            placed.Add(next);
            groups.Add(new StartGroup(members[next].Select(id => byId[id]).ToList()));
        }

        return groups;
    }

    /// <summary>
    /// Works out what a failed component blocks and degrades. A hard edge from outside a cycle blocks, and blocking is transitive.
    /// A hard edge between two members of the same cycle degrades instead: the module can still run without its partner. A soft
    /// edge never blocks: a component that only softly depends on the failed one, or on anything it blocked, is degraded.
    /// </summary>
    /// <exception cref="ComponentGraphException">The graph is invalid or <paramref name="failedId"/> is not in it.</exception>
    public static ComponentImpact Impact(IEnumerable<ComponentManifest> manifests, string failedId)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentException.ThrowIfNullOrEmpty(failedId);

        var groups = Plan(manifests);
        var all = Flatten(groups);
        if (all.All(m => m.Id != failedId))
        {
            throw new ComponentGraphException($"Unknown component '{failedId}'.");
        }

        var groupOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < groups.Count; i++)
        {
            foreach (var member in groups[i].Manifests)
            {
                groupOf[member.Id] = i;
            }
        }

        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var manifest in all)
        {
            foreach (var dependency in manifest.DependsOn)
            {
                if (!dependents.TryGetValue(dependency, out var list))
                {
                    dependents[dependency] = list = [];
                }

                list.Add(manifest.Id);
            }
        }

        var blocked = new HashSet<string>(StringComparer.Ordinal);
        var down = new HashSet<string>(StringComparer.Ordinal) { failedId };
        var mutual = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(failedId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var dependent in dependents.GetValueOrDefault(current) ?? [])
            {
                if (groupOf[dependent] == groupOf[current])
                {
                    mutual.Add(dependent);
                }
                else if (down.Add(dependent))
                {
                    blocked.Add(dependent);
                    queue.Enqueue(dependent);
                }
            }
        }

        var degraded = all
            .Where(m => !down.Contains(m.Id) && (mutual.Contains(m.Id) || m.Soft.Any(down.Contains)))
            .Select(m => m.Id)
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ComponentImpact(failedId, blocked.Order(StringComparer.Ordinal).ToList(), degraded);
    }
}
