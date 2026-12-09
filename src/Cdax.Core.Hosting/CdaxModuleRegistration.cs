using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cdax.Core.Hosting;

/// <summary>Registers modules with the host's service collection in dependency order.</summary>
public static class CdaxModuleRegistration
{
    /// <summary>Key in <see cref="Exception.Data"/> that holds the id of the module whose registration threw.</summary>
    public const string FailedComponentIdKey = "Cdax.FailedComponentId";

    /// <summary>
    /// The registration step. Validates and orders every module, then registers the enabled ones in dependency order.
    /// A disabled module is validated but not registered. An enabled module that depends on a disabled one fails the start.
    /// Enablement is <c>Cdax:Modules:&lt;id&gt;:Enabled</c>; with no setting it is the manifest's <c>EnabledByDefault</c> (true unless the manifest says otherwise).
    /// </summary>
    /// <exception cref="ComponentGraphException">The graph cannot start.</exception>
    /// <remarks>Registration is atomic: if a module throws, the collection is restored and the exception is rethrown unchanged.</remarks>
    public static IServiceCollection AddCdaxModules(
        this IServiceCollection services,
        IConfiguration configuration,
        IEnumerable<ICdaxModule> modules,
        CdaxModuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(modules);
        options ??= CdaxModuleOptions.Default;

        var all = modules.ToList();
        var ordered = ComponentGraph.Order(all.Select(c => c.Manifest));
        var enabled = new HashSet<string>(
            all.Where(c => IsEnabled(configuration, c.Manifest, options)).Select(c => c.Manifest.Id),
            StringComparer.Ordinal);

        foreach (var manifest in ordered.Where(m => enabled.Contains(m.Id)))
        {
            var missing = manifest.DependsOn.Where(d => !enabled.Contains(d)).ToList();
            if (missing.Count > 0)
            {
                throw new ComponentGraphException(
                    $"Enabled component '{manifest.Id}' needs disabled component(s): {string.Join(", ", missing)}.");
            }
        }

        var byId = all.ToDictionary(c => c.Manifest.Id, StringComparer.Ordinal);

        // All or nothing: a module that throws part way through its registrations must not leave half of them behind
        // (or half of its predecessors'), so the collection is put back as it was before the failure is rethrown.
        var snapshot = services.ToList();
        foreach (var manifest in ordered.Where(m => enabled.Contains(m.Id)))
        {
            try
            {
                byId[manifest.Id].AddServices(services, configuration);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                services.Clear();
                foreach (var descriptor in snapshot)
                {
                    services.Add(descriptor);
                }

                // Rethrown as is: callers rely on the module's own exception type. The failing module is named in the
                // exception's data, so the host can say which one refused to register.
                error.Data[FailedComponentIdKey] = manifest.Id;
                throw;
            }
        }

        return services;
    }

    /// <summary>Whether a module is enabled by configuration. A missing setting means enabled; use the manifest overload for optional modules.</summary>
    public static bool IsEnabled(IConfiguration configuration, string moduleId) =>
        IsEnabled(configuration, moduleId, enabledByDefault: true, CdaxModuleOptions.Default);

    /// <summary>
    /// Whether a module is enabled: an explicit setting wins, otherwise the manifest's <see cref="ComponentManifest.EnabledByDefault"/>.
    /// </summary>
    public static bool IsEnabled(IConfiguration configuration, ComponentManifest manifest, CdaxModuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return IsEnabled(configuration, manifest.Id, manifest.EnabledByDefault, options ?? CdaxModuleOptions.Default);
    }

    private static bool IsEnabled(IConfiguration configuration, string moduleId, bool enabledByDefault, CdaxModuleOptions options)
    {
        var value = Read(configuration, moduleId, options);
        if (value is null && options.LegacyIds.TryGetValue(moduleId, out var legacy))
        {
            value = Read(configuration, legacy, options);
        }

        return value is null || !bool.TryParse(value, out var enabled) ? enabledByDefault : enabled;
    }

    private static string? Read(IConfiguration configuration, string moduleId, CdaxModuleOptions options)
    {
        var value = configuration["Cdax:Modules:" + moduleId + ":Enabled"];
        foreach (var prefix in options.LegacyKeyPrefixes)
        {
            value ??= configuration[prefix + moduleId + ":Enabled"];
        }

        return value;
    }
}
