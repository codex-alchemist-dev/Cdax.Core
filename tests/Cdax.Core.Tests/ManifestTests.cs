namespace Cdax.Core.Tests;

public sealed class ManifestTests
{
    [Fact]
    public void Family_and_data_authority_default_to_none_and_do_not_change_ordering()
    {
        var plain = new ComponentManifest("a", "1.0.0", ComponentKind.Feature, [], []);
        var described = new ComponentManifest("a", "1.0.0", ComponentKind.Feature, [], [], null, true, "storage", ["install"]);

        Assert.Null(plain.Family);
        Assert.Null(plain.DataAuthority);
        Assert.Equal("storage", described.Family);
        Assert.Equal(["install"], described.DataAuthority);
        Assert.Equal(["a"], ComponentGraph.Order([described]).Select(m => m.Id));
    }

    [Fact]
    public void Migration_namespace_replaces_hyphens_with_underscores()
    {
        Assert.Equal("sleep_wake", new ComponentManifest("sleep-wake", "1.0.0", ComponentKind.Feature, [], []).MigrationNamespace);
    }

    [Fact]
    public void Description_tags_and_seams_default_to_none_and_do_not_change_ordering()
    {
        var plain = new ComponentManifest("a", "1.0.0", ComponentKind.Feature, [], []);
        var described = new ComponentManifest(
            "a", "1.0.0", ComponentKind.Feature, [], [],
            Description: "Signs people in.", Tags: ["auth", "optional"], SingleOwnerSeams: ["IPasskeyAssertionVerifier"]);

        Assert.Null(plain.Description);
        Assert.Empty(plain.TagList);
        Assert.Empty(plain.OwnedSeams);
        Assert.Equal("Signs people in.", described.Description);
        Assert.Equal(["auth", "optional"], described.TagList);
        Assert.Equal(["IPasskeyAssertionVerifier"], described.OwnedSeams);
        Assert.Equal(["a"], ComponentGraph.Order([described]).Select(m => m.Id));
    }
}
