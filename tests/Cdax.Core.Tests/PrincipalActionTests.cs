namespace Cdax.Core.Tests;

public sealed class PrincipalActionTests
{
    [Fact]
    public void Text_form_names_the_person_acted_for()
    {
        var action = new PrincipalAction(Principal.Service("device-1"), Principal.User("dom"));

        Assert.Equal("service:device-1 on behalf of user:dom", action.ToString());
        Assert.Equal(action, PrincipalAction.Parse(action.ToString()));
    }

    [Fact]
    public void Without_an_on_behalf_of_the_text_is_the_actor_alone()
    {
        var action = new PrincipalAction(Principal.User("dom"));

        Assert.Equal("user:dom", action.ToString());
        Assert.Null(PrincipalAction.Parse("user:dom").OnBehalfOf);
    }

    [Fact]
    public void Invalid_text_is_rejected()
    {
        Assert.False(PrincipalAction.TryParse("user:a on behalf of nobody", out _));
        Assert.False(PrincipalAction.TryParse("user:a on behalf of ", out _));
        Assert.False(PrincipalAction.TryParse(null, out _));
    }
}
