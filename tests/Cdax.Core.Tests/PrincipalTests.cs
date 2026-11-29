namespace Cdax.Core.Tests;

public sealed class PrincipalTests
{
    [Fact]
    public void Text_form_uses_lowercase_kind_and_id()
    {
        Assert.Equal("user:dom", Principal.User("dom").ToString());
        Assert.Equal("service:kek", Principal.Service("kek").ToString());
        Assert.Equal("system:setup", Principal.System("setup").ToString());
        Assert.Equal("agent:ada", Principal.Agent("ada").ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("a\tb")]
    public void Create_rejects_ids_with_separators_or_whitespace(string id)
    {
        Assert.Throws<ArgumentException>(() => Principal.User(id));
    }

    [Fact]
    public void Create_accepts_ids_up_to_128_characters()
    {
        var max = new string('x', 128);
        Assert.Equal(max, Principal.User(max).Id);
        Assert.Throws<ArgumentException>(() => Principal.User(new string('x', 129)));
    }

    [Fact]
    public void Parse_round_trips_the_text_form()
    {
        var parsed = Principal.Parse("service:device-7");
        Assert.Equal(PrincipalKind.Service, parsed.Kind);
        Assert.Equal("device-7", parsed.Id);
        Assert.Equal("service:device-7", parsed.ToString());
    }

    [Theory]
    [InlineData("User:dom")]
    [InlineData("agent:")]
    [InlineData(":dom")]
    [InlineData("dom")]
    [InlineData("robot:dom")]
    public void TryParse_rejects_invalid_text(string text)
    {
        Assert.False(Principal.TryParse(text, out _));
    }

    [Fact]
    public void TryParse_rejects_null()
    {
        Assert.False(Principal.TryParse(null, out _));
    }

    [Fact]
    public void Same_id_under_different_kinds_is_not_equal()
    {
        Assert.NotEqual(Principal.Agent("x"), Principal.User("x"));
        Assert.Equal(Principal.User("x"), Principal.Parse("user:x"));
    }

    [Fact]
    public void Ordering_is_by_kind_then_id()
    {
        Assert.True(Principal.Agent("z").CompareTo(Principal.User("a")) < 0);
        Assert.True(Principal.User("a").CompareTo(Principal.User("b")) < 0);
        Assert.True(Principal.System("a") > Principal.User("z"));
    }
}
