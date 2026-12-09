using Cdax.Core;

namespace Cdax.Core.Tests;

public sealed class ComponentGraphTests
{
    private static ComponentManifest M(
        string id,
        ComponentKind kind = ComponentKind.Feature,
        string[]? dependsOn = null,
        string[]? soft = null,
        bool enabled = true) =>
        new(id, "1.0.0", kind, dependsOn ?? [], [], soft, enabled);

    [Fact]
    public void Order_puts_dependencies_first_and_breaks_ties_by_id()
    {
        var ordered = ComponentGraph.Order([M("b"), M("a", dependsOn: ["b"]), M("c")]);

        Assert.Equal(["b", "a", "c"], ordered.Select(m => m.Id));
    }

    [Fact]
    public void Order_is_the_same_however_the_input_is_arranged()
    {
        var first = ComponentGraph.Order([M("x"), M("y", dependsOn: ["x"]), M("z")]);
        var second = ComponentGraph.Order([M("z"), M("y", dependsOn: ["x"]), M("x")]);

        Assert.Equal(first.Select(m => m.Id), second.Select(m => m.Id));
    }

    [Fact]
    public void Duplicate_ids_are_rejected()
    {
        var error = Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M("a"), M("a")]));

        Assert.Contains("Duplicate component id 'a'", error.Message);
    }

    [Fact]
    public void Unknown_dependency_is_rejected_by_name()
    {
        var error = Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M("a", dependsOn: ["ghost"])]));

        Assert.Contains("unknown component 'ghost'", error.Message);
    }

    [Fact]
    public void Self_dependency_is_rejected()
    {
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M("a", dependsOn: ["a"])]));
    }

    [Fact]
    public void A_two_member_hard_cycle_is_one_start_group_ordered_by_id()
    {
        var plan = ComponentGraph.Plan([M("b", dependsOn: ["a"]), M("a", dependsOn: ["b"]), M("c")]);

        Assert.Equal(2, plan.Count);
        Assert.True(plan[0].IsCycle);
        Assert.Equal(["a", "b"], plan[0].Ids);
        Assert.False(plan[1].IsCycle);
        Assert.Equal(["a", "b", "c"], ComponentGraph.Order([M("b", dependsOn: ["a"]), M("a", dependsOn: ["b"]), M("c")]).Select(m => m.Id));
    }

    [Fact]
    public void A_three_member_hard_cycle_is_one_group_and_its_dependents_come_after_it()
    {
        var manifests = new[]
        {
            M("d", dependsOn: ["b"]),
            M("a", dependsOn: ["c"]),
            M("b", dependsOn: ["a"]),
            M("c", dependsOn: ["b", "root"]),
            M("root"),
        };

        var plan = ComponentGraph.Plan(manifests);

        Assert.Equal([["root"], ["a", "b", "c"], ["d"]], plan.Select(g => g.Ids.ToArray()));
    }

    [Fact]
    public void Plan_is_the_same_however_the_input_is_arranged()
    {
        var manifests = new[]
        {
            M("x", dependsOn: ["y"]), M("y", dependsOn: ["x"]), M("m"), M("n", dependsOn: ["x"]), M("k", dependsOn: ["n", "m"]),
        };
        var expected = ComponentGraph.Plan(manifests).Select(g => string.Join(",", g.Ids)).ToList();

        for (var seed = 0; seed < 20; seed++)
        {
            var shuffled = manifests.OrderBy(_ => new Random(seed).Next()).OrderBy(m => (m.Id.GetHashCode() ^ seed) & 7).ToArray();
            Assert.Equal(expected, ComponentGraph.Plan(shuffled).Select(g => string.Join(",", g.Ids)).ToList());
        }
    }

    [Fact]
    public void A_long_dependency_chain_does_not_overflow_the_stack()
    {
        var manifests = Enumerable.Range(0, 20_000)
            .Select(i => M("n" + i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), dependsOn: i == 0 ? [] : ["n" + (i - 1).ToString("D6", System.Globalization.CultureInfo.InvariantCulture)]))
            .ToList();

        Assert.Equal(20_000, ComponentGraph.Order(manifests).Count);
    }

    [Fact]
    public void Impact_inside_a_cycle_degrades_the_partners_and_still_blocks_outside_dependents()
    {
        var manifests = new[]
        {
            M("a", dependsOn: ["b"]),
            M("b", dependsOn: ["a"]),
            M("c", dependsOn: ["a"]),
            M("d", dependsOn: ["c"]),
        };

        var impact = ComponentGraph.Impact(manifests, "a");

        Assert.Equal(["c", "d"], impact.Blocked);
        Assert.Equal(["b"], impact.Degraded);
    }

    [Fact]
    public void Soft_edge_cycles_do_not_fail_and_fall_back_to_id_order()
    {
        var ordered = ComponentGraph.Order([M("a", soft: ["b"]), M("b", soft: ["a"])]);

        Assert.Equal(["a", "b"], ordered.Select(m => m.Id));
    }

    [Fact]
    public void Soft_edges_never_set_start_order()
    {
        // a softly wants b, but a soft edge is not an order: hard edges decide (b waits for c), then id order breaks ties.
        var ordered = ComponentGraph.Order([M("a", soft: ["b"]), M("b", dependsOn: ["c"]), M("c")]);

        Assert.Equal(["a", "c", "b"], ordered.Select(m => m.Id));
    }

    [Fact]
    public void A_soft_edge_does_not_move_a_component_after_its_target()
    {
        var ordered = ComponentGraph.Order([M("aaa", soft: ["zzz"]), M("zzz")]);

        Assert.Equal(["aaa", "zzz"], ordered.Select(m => m.Id));
    }

    [Fact]
    public void Soft_edges_to_absent_components_are_ignored_for_order()
    {
        var ordered = ComponentGraph.Order([M("a", soft: ["ghost"]), M("b")]);

        Assert.Equal(["a", "b"], ordered.Select(m => m.Id));
    }

    [Fact]
    public void A_kernel_component_cannot_be_optional()
    {
        var error = Assert.Throws<ComponentGraphException>(() =>
            ComponentGraph.Order([M("core", ComponentKind.Kernel, enabled: false)]));

        Assert.Contains("Kernel component 'core'", error.Message);
    }

    [Fact]
    public void A_default_on_component_cannot_hard_depend_on_an_optional_one()
    {
        var error = Assert.Throws<ComponentGraphException>(() =>
            ComponentGraph.Order([M("opt", enabled: false), M("main", dependsOn: ["opt"])]));

        Assert.Contains("'main' is enabled by default but depends on optional component(s): opt", error.Message);
    }

    [Fact]
    public void Impact_blocks_hard_dependents_transitively_and_degrades_soft_ones()
    {
        var manifests = new[]
        {
            M("core", ComponentKind.Kernel),
            M("a", dependsOn: ["core"]),
            M("b", dependsOn: ["a"]),
            M("c", soft: ["a"]),
            M("d", dependsOn: ["core"]),
        };

        var impact = ComponentGraph.Impact(manifests, "a");

        Assert.Equal("a", impact.Failed);
        Assert.Equal(["b"], impact.Blocked);
        Assert.Equal(["c"], impact.Degraded);
    }

    [Fact]
    public void Impact_of_an_unknown_component_is_rejected()
    {
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Impact([M("a")], "missing"));
    }

    [Theory]
    [InlineData("Upper")]
    [InlineData("a_b")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a--b")]
    [InlineData("1a")]
    [InlineData("")]
    [InlineData("kanban\n")]
    [InlineData("a.")]
    [InlineData(".a")]
    [InlineData("a..b")]
    [InlineData("a.1b")]
    [InlineData("a.-b")]
    [InlineData("a.b\n")]
    public void Ids_that_are_not_lowercase_kebab_case_are_rejected(string id)
    {
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M(id)]));
    }

    [Theory]
    [InlineData("git.libgit2.history")]
    [InlineData("search.pgfts")]
    [InlineData("constellation.graph-retrieval.cpu")]
    public void Dotted_ids_of_kebab_segments_are_accepted(string id)
    {
        Assert.Single(ComponentGraph.Order([M(id)]));
    }

    [Fact]
    public void Dotted_and_dashed_ids_never_share_a_migration_namespace()
    {
        static string Ns(string id) => new ComponentManifest(id, "1.0.0", ComponentKind.Feature, [], []).MigrationNamespace;
        Assert.Equal("git__libgit2__history", Ns("git.libgit2.history"));
        Assert.NotEqual(Ns("a.b"), Ns("a-b"));
        Assert.NotEqual(Ns("a.b-c"), Ns("a-b.c"));
    }

    [Fact]
    public void A_null_id_or_over_long_id_is_a_graph_error()
    {
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M(null!)]));
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M(new string('a', 65))]));
        Assert.Single(ComponentGraph.Order([M(new string('a', 64))]));
    }

    [Fact]
    public void Null_dependency_lists_and_entries_are_graph_errors()
    {
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order(
            [new ComponentManifest("a", "1.0.0", ComponentKind.Feature, null!, [])]));
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M("a", dependsOn: [null!])]));
        Assert.Throws<ComponentGraphException>(() => ComponentGraph.Order([M("a", soft: [null!])]));
    }
}
