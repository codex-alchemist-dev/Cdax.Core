namespace Cdax.Core;

/// <summary>
/// Declares one component: its identity, what it needs and what it provides.
/// The kernel reads manifests before any component code runs, so a bad graph fails at start with the ids named.
/// </summary>
/// <param name="Id">Lowercase kebab-case, unique per install, stable across versions.</param>
/// <param name="Version">SemVer of the component.</param>
/// <param name="Kind">What the component is for.</param>
/// <param name="DependsOn">Component ids this one needs. Each must be present and enabled.</param>
/// <param name="Provides">Contract names this component implements, for example <c>storage:provider:sqlite</c>.</param>
/// <param name="SoftDependsOn">
/// Component ids this one uses when present. A missing soft dependency is not an error: the component runs without that
/// feature. Soft edges only prefer start order (hard edges decide it), never block, may form cycles, and are re-checked when the target changes state (BAZAAR-COMPONENTS section 4.1). Null means none. Default is hard (<see cref="DependsOn"/>).
/// </param>
/// <param name="Family">
/// An optional grouping label for related components (for example <c>storage</c>). It has no behaviour: a component may never
/// name another family's ids in <paramref name="DependsOn"/> by convention, which a host's architecture tests can enforce.
/// </param>
/// <param name="DataAuthority">
/// Optional declarative list of the data classes this component is the authoritative copy for, when more than one copy exists
/// (install, tenant or sub-unit). A sync engine or installer may read it; the kernel does not act on it.
/// </param>
/// <param name="EnabledByDefault">
/// The state when the operator set no <c>Cdax:Modules:&lt;id&gt;:Enabled</c> value. False makes the component
/// optional: shipped, but not registered until switched on. An explicit setting wins either way. <see cref="ComponentGraph.Order"/>
/// rejects false on a kernel component and on one that a default-on component hard-depends on.
/// </param>
/// <param name="Description">Optional one-line, human-readable summary of what the component is for. No behaviour.</param>
/// <param name="Tags">Optional free-form labels for finding and grouping components (for example <c>optional</c>, <c>windows-only</c>). No behaviour. Null means none.</param>
/// <param name="SingleOwnerSeams">
/// Optional names of extension points (usually interface names) for which this component is the one owning implementation.
/// A host's architecture tests can enforce that no second component claims the same seam. The kernel does not act on it. Null means none.
/// </param>
public sealed record ComponentManifest(
    string Id,
    string Version,
    ComponentKind Kind,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> Provides,
    IReadOnlyList<string>? SoftDependsOn = null,
    bool EnabledByDefault = true,
    string? Family = null,
    IReadOnlyList<string>? DataAuthority = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<string>? SingleOwnerSeams = null)
{
    /// <summary>The tags, never null.</summary>
    public IReadOnlyList<string> TagList => Tags ?? [];

    /// <summary>The single-owner seams this component owns, never null.</summary>
    public IReadOnlyList<string> OwnedSeams => SingleOwnerSeams ?? [];

    /// <summary>The soft dependencies, never null.</summary>
    public IReadOnlyList<string> Soft => SoftDependsOn ?? [];

    /// <summary>
    /// Migration namespace folder name: the id with <c>.</c> replaced by <c>__</c> and <c>-</c> by <c>_</c>, so each component owns its own SQL
    /// under a name that survives the embedded-resource naming. Ids are kebab-case segments joined by dots, cannot contain <c>_</c> and no
    /// segment starts or ends with <c>-</c>, so this is one-to-one.
    /// </summary>
    public string MigrationNamespace => Id.Replace(".", "__", StringComparison.Ordinal).Replace('-', '_');
}
