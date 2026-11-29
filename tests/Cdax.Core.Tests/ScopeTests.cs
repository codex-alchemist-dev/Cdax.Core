namespace Cdax.Core.Tests;

public sealed class ScopeTests
{
    [Fact]
    public void Parse_round_trips_each_kind()
    {
        Assert.Equal("install:acme", Scope.Install("acme").ToString());
        Assert.Equal("user:dom", Scope.User("dom").ToString());
        Assert.Equal(Scope.Tenant("acme", "branch", "7"), Scope.Parse(Scope.Tenant("acme", "branch", "7").ToString()));
    }

    [Fact]
    public void A_sub_path_is_allowed_only_for_a_tenant()
    {
        Assert.Throws<ArgumentException>(() => Scope.Create(ScopeKind.User, "dom", "x"));
        Assert.Throws<ArgumentException>(() => Scope.Create(ScopeKind.Install, "acme", "x"));
        Assert.False(Scope.TryParse("user:dom/x", out _));
        Assert.False(Scope.TryParse("install:acme/x", out _));
    }

    [Theory]
    [InlineData("acme:acme")]
    [InlineData("tenant:")]
    [InlineData("tenant:a//b")]
    [InlineData("Tenant:acme")]
    public void TryParse_rejects_invalid_text(string text)
    {
        Assert.False(Scope.TryParse(text, out _));
    }

    [Fact]
    public void A_tenant_contains_its_sub_units_but_not_the_reverse()
    {
        var tenant = Scope.Tenant("acme");
        var unit = Scope.Tenant("acme", "branch", "7");

        Assert.True(tenant.Contains(unit));
        Assert.False(unit.Contains(tenant));
        Assert.True(unit.IsWithin(tenant));
        Assert.True(tenant.Contains(tenant));
    }

    [Fact]
    public void Sub_units_with_different_paths_do_not_contain_each_other()
    {
        Assert.False(Scope.Tenant("acme", "branch").Contains(Scope.Tenant("acme", "other", "7")));
    }

    [Fact]
    public void Different_kinds_or_ids_never_contain_each_other()
    {
        Assert.False(Scope.Install("acme").Contains(Scope.Tenant("acme")));
        Assert.False(Scope.Tenant("acme").Contains(Scope.Tenant("globex")));
    }
}
