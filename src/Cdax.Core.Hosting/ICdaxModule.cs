using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cdax.Core.Hosting;

/// <summary>
/// The entry point of a module. The host calls <see cref="AddServices"/> in dependency order, and only for enabled
/// modules. A module registers its own services and nothing else.
/// </summary>
public interface ICdaxModule
{
    /// <summary>The manifest that declares this module's identity and edges.</summary>
    ComponentManifest Manifest { get; }

    /// <summary>Registers this module's services. Called only when the module is enabled, after its hard dependencies.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host's configuration.</param>
    void AddServices(IServiceCollection services, IConfiguration configuration);
}
