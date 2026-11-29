namespace Cdax.Core.Hosting;

/// <summary>
/// Host-supplied compatibility settings for module enablement. The library reads only the <c>Cdax:Modules:&lt;id&gt;:Enabled</c>
/// key by default. A host that renamed its keys or module ids lists the old values here, so an operator's existing settings keep
/// working. Nothing in the library names a host.
/// </summary>
public sealed record CdaxModuleOptions
{
    /// <summary>The options with no compatibility settings.</summary>
    public static CdaxModuleOptions Default { get; } = new();

    /// <summary>
    /// Extra key prefixes to read, in order, when the <c>Cdax:Modules:</c> key is absent. Each is followed by
    /// <c>&lt;id&gt;:Enabled</c>. Empty by default.
    /// </summary>
    public IReadOnlyList<string> LegacyKeyPrefixes { get; init; } = [];

    /// <summary>
    /// Module ids renamed after a release, mapped to the id they had before. When the current id has no setting, the old id's
    /// setting is read. Empty by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> LegacyIds { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
