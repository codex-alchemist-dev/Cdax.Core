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
    public void Cycles_are_rejected_and_named()
    {
        var error = Assert.Throws<ComponentGraphException>(() =>
            ComponentGraph.Order([M("a", dependsOn: ["b"]), M("b", dependsOn: ["a"]), M("c")]));

        Assert.Contains("cycle among: a, b", error.Message);
    }

    [Fact]
    public void Soft_edges_may_form_cycles_and_never_reorder()
    {
        var ordered = ComponentGraph.Order([M("a", soft: ["b"]), M("b", soft: ["a"])]);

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
}
